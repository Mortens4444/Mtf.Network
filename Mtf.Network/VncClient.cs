using Mtf.Network.Enums;
using Mtf.Network.EventArg;
using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Mtf.Network
{
    public class VncClient : IDisposable
    {
        private readonly Client client;
        private readonly string serverHost;
        private readonly string password;

        private readonly object videoLock = new object();
        private VideoCaptureClient videoCaptureClient;

        /// <summary>
        /// Increased by Stop(): an image stream connected for an earlier start is not kept.
        /// </summary>
        private int videoGeneration;
        private int disposed;

        public event EventHandler<FrameArrivedEventArgs> FrameArrived;
        public event EventHandler<ExceptionEventArgs> ErrorOccurred;

        /// <summary>
        /// The server's primary screen size from its last screensize reply, or Size.Empty before that.
        /// </summary>
        public Size ScreenSize { get; private set; }

        /// <param name="serverHost">The host of the <see cref="VncServer"/>.</param>
        /// <param name="listenerPort">The port of its commands.</param>
        /// <param name="password">The password of the server; it is used for the commands and for the image stream.</param>
        public VncClient(string serverHost, ushort listenerPort, string password)
        {
            if (String.IsNullOrEmpty(password))
            {
                throw new ArgumentException("The password of the server is needed.", nameof(password));
            }

            this.serverHost = serverHost;
            this.password = password;

            client = new Client(serverHost, listenerPort)
            {
                Password = password
            };
            client.DataArrived += Client_DataArrived;
            client.ErrorOccurred += Client_ErrorOccurred;
        }

        /// <summary>
        /// Whether the commands and the image stream are wrapped in TLS (the server must have a
        /// <see cref="VncServer.TlsCertificate"/>). Set it before <see cref="Start"/>.
        /// </summary>
        public bool UseTls
        {
            get => client.UseTls;
            set => client.UseTls = value;
        }

        /// <summary>
        /// The SHA-256 hash of the server's certificate (<see cref="VncServer.TlsCertificateHash"/>): only that certificate
        /// is accepted, as needed for a self-signed one. Null: the operating system checks the certificate.
        /// </summary>
        public string TlsServerCertificateHash
        {
            get => client.TlsServerCertificateHash;
            set => client.TlsServerCertificateHash = value;
        }

        private void VideoCaptureClient_FrameArrived(object sender, FrameArrivedEventArgs e)
        {
            FrameArrived?.Invoke(this, e);
        }

        private void Client_DataArrived(object sender, DataArrivedEventArgs e)
        {
            var message = client.Encoding.GetString(e.Data);
            Debug.WriteLine($"Message arrived to VNC client: {message}");

            if (message.StartsWith(VncCommand.ScreenRecorderPortResponse))
            {
                var messageParts = message.Split(VncCommand.Separator);
                if (UInt16.TryParse(messageParts[1], out var port))
                {
                    StartVideoCaptureClient(port);
                }
            }
            else if (TryParseScreenSize(message, out var screenSize))
            {
                ScreenSize = screenSize;
            }
            else
            {
                var msg = message == "Unknown command" ?
                    $"Server could not recognize the sent command: {message}" :
                    $"Server sent an unexpected message: {message}";
                OnErrorOccurred(new InvalidDataException(msg));
            }
        }

        // VncServer answers getscreensize with "screensize:<width>x<height>".
        private static bool TryParseScreenSize(string message, out Size screenSize)
        {
            screenSize = Size.Empty;
            var prefix = $"{VncCommand.ScreenSize}{VncCommand.Separator}";
            if (!message.StartsWith(prefix, StringComparison.Ordinal))
            {
                return false;
            }

            var dimensions = message.Substring(prefix.Length).Split('x');
            if (dimensions.Length != 2 ||
                !Int32.TryParse(dimensions[0], NumberStyles.None, CultureInfo.InvariantCulture, out var width) ||
                !Int32.TryParse(dimensions[1], NumberStyles.None, CultureInfo.InvariantCulture, out var height))
            {
                return false;
            }

            screenSize = new Size(width, height);
            return true;
        }

        /// <summary>
        /// Connects to the image stream on a thread pool thread: connecting blocks, and on the receiving thread of the
        /// commands it would hold up their answers. A newer stream replaces the one connected before, which is closed.
        /// </summary>
        private void StartVideoCaptureClient(ushort port)
        {
            int generation;
            lock (videoLock)
            {
                generation = videoGeneration;
            }

            _ = Task.Run(() =>
            {
                var video = new VideoCaptureClient(serverHost, port)
                {
                    Password = password,
                    UseTls = UseTls,
                    TlsServerCertificateHash = TlsServerCertificateHash
                };
                video.FrameArrived += VideoCaptureClient_FrameArrived;
                try
                {
                    video.Start();
                }
                catch (Exception ex)
                {
                    video.Dispose();
                    OnErrorOccurred(ex);
                    return;
                }

                VideoCaptureClient closed;
                lock (videoLock)
                {
                    if (generation == videoGeneration)
                    {
                        closed = videoCaptureClient;
                        videoCaptureClient = video;
                    }
                    else
                    {
                        // Stopped meanwhile.
                        closed = video;
                    }
                }
                closed?.Dispose();
            });
        }

        private void Client_ErrorOccurred(object sender, ExceptionEventArgs e)
        {
            ErrorOccurred?.Invoke(this, new ExceptionEventArgs(e.Exception));
        }

        public void Start()
        {
            client.Connect();
            client.Send(VncCommand.GetScreenRecorderPort);
        }

        public void Stop()
        {
            VideoCaptureClient video;
            lock (videoLock)
            {
                videoGeneration++;
                video = videoCaptureClient;
                videoCaptureClient = null;
            }
            video?.Dispose();
            client.Disconnect();
        }

        public void Send(string message)
        {
            client.Send(message);
        }

        protected virtual void OnErrorOccurred(Exception exception)
        {
            ErrorOccurred?.Invoke(this, new ExceptionEventArgs(exception));
        }

        ~VncClient()
        {
            Dispose(false);
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0)
            {
                return;
            }

            if (disposing)
            {
                Stop();
                client.Dispose();
            }
        }
    }
}
