using Mtf.Cryptography.Interfaces;
using Mtf.Network.EventArg;
using Mtf.Network.Interfaces;
using Mtf.Network.Services;
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;

namespace Mtf.Network
{
    public class ImageCaptureServer : IDisposable
    {
        private CancellationTokenSource cancellationTokenSource;
        private bool disposed;
        private bool compress = true;

        private readonly IImageSource imageSource;
        private readonly string identifier;
        private readonly IPAddress ipAddress;
        private readonly AddressFamily addressFamily;
        private readonly SocketType socketType;
        private readonly ProtocolType protocolType;
        private readonly ushort listenerPort;
        private readonly ICipher[] ciphers;

        /// <summary>
        /// One sender per connected client: see <see cref="FrameFeed"/>.
        /// </summary>
        private readonly ConcurrentDictionary<Socket, FrameFeed> feeds = new ConcurrentDictionary<Socket, FrameFeed>();

        public event EventHandler<ExceptionEventArgs> ErrorOccurred;

        public int BufferSize { get; set; } = Constants.ImageBufferSize;

        public Server Server { get; set; }

        public int MaxRetryCount { get; set; } = 3;

        /// <summary>
        /// The password a client must know to get the frames (see <see cref="Server.Password"/>,
        /// <see cref="VideoCaptureClient.Password"/>). Null or empty: anybody who connects gets them. Set it before
        /// <see cref="StartVideoCaptureServer"/>.
        /// </summary>
        public string Password { get; set; }

        /// <summary>
        /// The certificate that wraps the connections in TLS (see <see cref="Server.TlsCertificate"/>). Null: no TLS.
        /// Set it before <see cref="StartVideoCaptureServer"/>.
        /// </summary>
        public X509Certificate2 TlsCertificate { get; set; }

        /// <summary>
        /// Frames sent per second. The time of capturing, encoding and sending a frame is part of the frame interval, so
        /// a slow source still reaches this rate as long as one frame takes less than 1 / FPS seconds. Zero or less
        /// sends frames as fast as the source produces them. Can be changed while the server runs.
        /// </summary>
        public int FPS { get; set; } = 25;

        /// <summary>
        /// When true (default) every frame leaves the server as WebP. Sources implementing
        /// <see cref="ICompressibleImageSource"/> are asked to encode WebP directly; frames from other sources are
        /// re-encoded before sending. When false frames are sent exactly as the source produced them.
        /// </summary>
        public bool Compress
        {
            get => compress;
            set
            {
                compress = value;
                if (imageSource is ICompressibleImageSource compressibleImageSource)
                {
                    compressibleImageSource.Compress = value;
                }
            }
        }

        public ImageCaptureServer(IImageSource imageSource, string identifier,
            IPAddress ipAddress = null, AddressFamily addressFamily = AddressFamily.InterNetwork,
            SocketType socketType = SocketType.Stream, ProtocolType protocolType = ProtocolType.Tcp,
            ushort listenerPort = 0, params ICipher[] ciphers)
        {
            this.imageSource = imageSource;
            this.identifier = identifier;
            this.ipAddress = ipAddress ?? IPAddress.Any;
            this.addressFamily = addressFamily;
            this.socketType = socketType;
            this.protocolType = protocolType;
            this.listenerPort = listenerPort;
            this.ciphers = ciphers;

            if (imageSource is ICompressibleImageSource compressibleImageSource)
            {
                compress = compressibleImageSource.Compress;
            }
        }

        public Server StartVideoCaptureServer(CancellationTokenSource cancellationTokenSource)
        {
            this.cancellationTokenSource = cancellationTokenSource ?? new CancellationTokenSource();
            var token = this.cancellationTokenSource.Token;
            int retryCount = 0;

            Server = new Server(addressFamily, socketType, protocolType, ipAddress, listenerPort, ciphers)
            {
                Password = Password,
                TlsCertificate = TlsCertificate
            };
            Server.Start();
            SocketConfigurator.SetBufferSize(Server.Socket, BufferSize);

            _ = Task.Run(async () =>
            {
                while (retryCount < MaxRetryCount)
                {
                    try
                    {
                        await CaptureAndSendLoop(token).ConfigureAwait(false);
                        break;
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        // Stopped: not a failure of the image source.
                        break;
                    }
                    catch (Exception ex)
                    {
                        retryCount++;
                        BroadcastMessage($"ImageSourceCreationFailure|{identifier}|{ex}");

                        if (retryCount < MaxRetryCount)
                        {
                            try
                            {
                                await Task.Delay(2000, token).ConfigureAwait(false);
                            }
                            catch (OperationCanceledException)
                            {
                                break;
                            }
                        }
                        else
                        {
                            BroadcastMessage($"ImageSourceCreationFailure|{identifier}|Max retry attempts reached");
                        }
                    }
                }
            }, token);

            return Server;
        }

        public void Stop()
        {
            CancelCapture();
            StopFeeds();
            Server?.Stop();
            Server?.Dispose();
        }

        /// <summary>
        /// Frames that a client did not get because a newer frame replaced them while it was still receiving an older one:
        /// a growing number means the connection (or the client) is slower than <see cref="FPS"/>.
        /// </summary>
        public long GetSkippedFrames(Socket clientSocket)
        {
            return clientSocket != null && feeds.TryGetValue(clientSocket, out var feed) ? feed.SkippedFrames : 0;
        }

        /// <summary>
        /// Cancels the capture loop. The token source may belong to the caller and may already be disposed.
        /// </summary>
        private void CancelCapture()
        {
            try
            {
                cancellationTokenSource?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        private async Task CaptureAndSendLoop(CancellationToken token)
        {
            // Frames are due at fixed points of time. Waiting a whole interval after every frame would add the capture,
            // encoding and sending time to each interval: with 25 FPS and 60 ms of work only 10 frames per second.
            var clock = Stopwatch.StartNew();
            var nextFrameAt = TimeSpan.Zero;
            while (!token.IsCancellationRequested)
            {
                var imageBytes = await imageSource.CaptureAsync(token).ConfigureAwait(false);
                if (imageBytes != null)
                {
                    BroadcastFrame(PrepareFrame(imageBytes));
                }
                else
                {
                    BroadcastMessage($"ImageSourceFailure|{identifier}");
                }

                var fps = FPS;
                if (fps <= 0)
                {
                    nextFrameAt = clock.Elapsed;
                    continue;
                }

                var interval = TimeSpan.FromTicks(TimeSpan.TicksPerSecond / fps);
                nextFrameAt += interval;
                var wait = nextFrameAt - clock.Elapsed;
                if (wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, token).ConfigureAwait(false);
                }
                else if (-wait > interval)
                {
                    // The source is slower than the frame rate: go on from now instead of sending a burst to catch up.
                    nextFrameAt = clock.Elapsed;
                }
            }
        }

        /// <summary>
        /// Hands the frame to the sender of every connected client. Each frame goes out in one piece: nothing is put
        /// between its bytes, and the frames of slow clients are skipped instead of holding up the capture.
        /// </summary>
        private void BroadcastFrame(byte[] frame)
        {
            foreach (var feed in GetFeeds())
            {
                feed.PostFrame(frame);
            }
        }

        private void BroadcastMessage(string message)
        {
            var server = Server;
            if (server == null)
            {
                return;
            }

            var data = server.Encoding.GetBytes(message + Environment.NewLine);
            foreach (var feed in GetFeeds())
            {
                feed.PostMessage(data);
            }
        }

        /// <summary>
        /// Returns the senders of the connected clients: creates one for each new client and stops those of the clients
        /// that are gone.
        /// </summary>
        private FrameFeed[] GetFeeds()
        {
            var server = Server;
            if (server == null)
            {
                return Array.Empty<FrameFeed>();
            }

            var clients = server.ConnectedClients;
            foreach (var feed in feeds.Values)
            {
                if (!clients.ContainsKey(feed.Socket) && feeds.TryRemove(feed.Socket, out _))
                {
                    feed.Stop();
                }
            }

            // Only the capture loop adds senders, so a client never gets two.
            foreach (var clientSocket in clients.Keys)
            {
                if (!feeds.ContainsKey(clientSocket))
                {
                    var feed = new FrameFeed(clientSocket, (socket, data) => server.SendNonBlockingAsync(socket, data), (f, ex) => FeedFailed(server, f, ex));
                    ConfigureClientSocket(clientSocket);
                    feeds[clientSocket] = feed;
                }
            }

            return feeds.Values.ToArray();
        }

        /// <summary>
        /// Frames are large writes, so Nagle's algorithm only holds back the last, partial packet of each one until the
        /// client acknowledges the previous ones, which (with delayed acknowledgements) can take up to 200 ms.
        /// </summary>
        private static void ConfigureClientSocket(Socket clientSocket)
        {
            try
            {
                clientSocket.NoDelay = true;
            }
            catch (Exception ex) when (ex is SocketException || ex is ObjectDisposedException)
            {
                // The client is gone already; its sender finds that out on its first send.
            }
        }

        private void FeedFailed(Server server, FrameFeed feed, Exception exception)
        {
            // Disconnect first: the capture loop creates a new sender for a client that is still connected and has none.
            server.DisconnectClient(feed.Socket);
            _ = feeds.TryRemove(feed.Socket, out _);

            // A client that disconnected is not an error; anything else (e.g. a cipher that failed) is.
            if (exception != null && !(exception is SocketException || exception is ObjectDisposedException || exception is System.IO.IOException))
            {
                OnErrorOccurred(exception);
            }
        }

        private void StopFeeds()
        {
            foreach (var socket in feeds.Keys.ToList())
            {
                if (feeds.TryRemove(socket, out var feed))
                {
                    feed.Stop();
                }
            }
        }

        /// <summary>
        /// Re-encodes the frame as WebP when <see cref="Compress"/> is on and the source did not already produce WebP.
        /// A frame that cannot be re-encoded is sent untouched and the failure is reported through <see cref="ErrorOccurred"/>.
        /// </summary>
        private byte[] PrepareFrame(byte[] imageBytes)
        {
            if (!compress || FrameDecoder.IsWebP(imageBytes))
            {
                return imageBytes;
            }

            try
            {
                return ImageUtils.ToWebP(imageBytes);
            }
            catch (Exception ex)
            {
                OnErrorOccurred(ex);
                return imageBytes;
            }
        }

        protected void OnErrorOccurred(Exception exception)
        {
            ErrorOccurred?.Invoke(this, new ExceptionEventArgs(exception));
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (!disposed)
            {
                if (disposing)
                {
                    CancelCapture();
                    StopFeeds();
                    cancellationTokenSource?.Dispose();
                    Server?.Dispose();
                }
                disposed = true;
            }
        }

        ~ImageCaptureServer()
        {
            Dispose(false);
        }
    }
}
