using Mtf.Cryptography.Interfaces;
using Mtf.Network.EventArg;
using Mtf.Network.Interfaces;
using Mtf.Network.Services;
using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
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

        public event EventHandler<ExceptionEventArgs> ErrorOccurred;

        public int BufferSize { get; set; } = Constants.ImageBufferSize;

        public Server Server { get; set; }

        public int MaxRetryCount { get; set; } = 3;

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

            Server = new Server(addressFamily, socketType, protocolType, ipAddress, listenerPort, ciphers);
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
                        Server.SendMessageToAllClients($"ImageSourceCreationFailure|{identifier}|{ex}", true);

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
                            Server.SendMessageToAllClients($"ImageSourceCreationFailure|{identifier}|Max retry attempts reached", true);
                        }
                    }
                }
            }, token);

            return Server;
        }

        public void Stop()
        {
            CancelCapture();
            Server?.Stop();
            Server?.Dispose();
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
                    Server.SendBytesInChunksToAllClients(PrepareFrame(imageBytes));
                }
                else
                {
                    Server.SendMessageToAllClients($"ImageSourceFailure|{identifier}", true);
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
