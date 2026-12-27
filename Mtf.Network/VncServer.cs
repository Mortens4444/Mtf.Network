using Mtf.Network.Enums;
using Mtf.Network.EventArg;
using Mtf.Extensions;
using Mtf.Network.Interfaces;
using Mtf.Network.Services;
using System;
using System.Diagnostics;
using System.Linq;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;

namespace Mtf.Network
{
    public class VncServer : IDisposable
    {
        public event EventHandler<ExceptionEventArgs> ErrorOccurred;

        private readonly IScreenInfoProvider screenInfoProvider;
        private readonly ImageCaptureServer imageCaptureServer;
        private readonly Server commandServer;

        private readonly object commandQueueLock = new object();

        /// <summary>
        /// The last command queued; see <see cref="CommandServer_DataArrived"/>.
        /// </summary>
        private Task commandQueue = Task.CompletedTask;

        private CancellationTokenSource cancellationTokenSource;
        private int disposed;

        /// <param name="screenInfoProvider">The screen to share.</param>
        /// <param name="password">
        /// The password a <see cref="VncClient"/> must know, both for the commands and for the image stream: whoever has
        /// it controls this computer. A client that does not know it gets no image and its commands are not run. Use a
        /// long one, and TLS (<see cref="TlsCertificate"/>) where others can see the network traffic.
        /// </param>
        /// <param name="listenerPort">The port of the commands; zero: a free one.</param>
        public VncServer(IScreenInfoProvider screenInfoProvider, string password, ushort listenerPort = 0)
        {
            this.screenInfoProvider = screenInfoProvider ?? throw new ArgumentNullException(nameof(screenInfoProvider));
            if (String.IsNullOrEmpty(password))
            {
                throw new ArgumentException("A password is needed: without one anybody on the network could control this computer.", nameof(password));
            }

            imageCaptureServer = new ImageCaptureServer(new ScreenRecorderImageSource(screenInfoProvider.GetBounds()), screenInfoProvider.Id)
            {
                Password = password
            };
            imageCaptureServer.ErrorOccurred += ImageCaptureServer_ErrorOccurred;

            commandServer = new Server(listenerPort: listenerPort)
            {
                Password = password
            };
            commandServer.DataArrived += CommandServer_DataArrived;
            commandServer.ErrorOccurred += CommandServer_ErrorOccurred;
        }

        /// <summary>
        /// Whether a client may start programs and open files (any text that is not another command) and end processes
        /// (killapp). Off by default: such commands are reported through <see cref="ErrorOccurred"/> and not run.
        /// </summary>
        public bool AllowProgramControl { get; set; }

        /// <summary>
        /// The certificate (with its private key) that wraps the commands and the image stream in TLS; the clients must
        /// set <see cref="VncClient.UseTls"/>. Null: no TLS. Set it before <see cref="Start"/>.
        /// </summary>
        public X509Certificate2 TlsCertificate
        {
            get => commandServer.TlsCertificate;
            set
            {
                commandServer.TlsCertificate = value;
                imageCaptureServer.TlsCertificate = value;
            }
        }

        /// <summary>
        /// The SHA-256 hash of <see cref="TlsCertificate"/>: give it to the clients as
        /// <see cref="VncClient.TlsServerCertificateHash"/> when the certificate is self-signed.
        /// </summary>
        public string TlsCertificateHash => commandServer.TlsCertificateHash;

        public ImageCaptureServer ImageCaptureServer => imageCaptureServer;

        public Server CommandServer => commandServer;

        public string CommandServerIpAddress => CommandServer?.Socket?.GetLocalIPAddresses(NetUtils.GetLocalIPAddresses).FirstOrDefault(ip => ip.StartsWith("192.")) ?? CommandServer?.Socket?.GetLocalIPAddresses(NetUtils.GetLocalIPAddresses).FirstOrDefault();
        
        public string ImageCaptureServerIpAddress => imageCaptureServer?.Server?.Socket?.GetLocalIPAddresses(NetUtils.GetLocalIPAddresses).FirstOrDefault();

        public string ImageCaptureServerInfo => ImageCaptureServer?.Server?.Socket?.GetLocalIPAddressesInfo(NetUtils.GetLocalIPAddresses);

        public string CommandServerInfo => CommandServer?.Socket?.GetLocalIPAddressesInfo(NetUtils.GetLocalIPAddresses);

        public void Start()
        {
            cancellationTokenSource = new CancellationTokenSource();
            imageCaptureServer.StartVideoCaptureServer(cancellationTokenSource);
            commandServer.Start();
        }

        public void Stop()
        {
            cancellationTokenSource?.Cancel();
            imageCaptureServer.Stop();
            commandServer.Stop();
        }

        public override string ToString()
        {
            return $"Commands: {CommandServerInfo}   -   Images: {ImageCaptureServerInfo}";
        }

        protected virtual void OnErrorOccurred(Exception exception)
        {
            ErrorOccurred?.Invoke(this, new ExceptionEventArgs(exception));
        }

        private void ImageCaptureServer_ErrorOccurred(object sender, ExceptionEventArgs e)
        {
            ErrorOccurred?.Invoke(this, new ExceptionEventArgs(e.Exception));
        }

        private void CommandServer_ErrorOccurred(object sender, ExceptionEventArgs e)
        {
            ErrorOccurred?.Invoke(this, new ExceptionEventArgs(e.Exception));
        }

        /// <summary>
        /// Queues the command: the commands run one after the other, in the order they arrived, on the thread pool. The
        /// read loop of the connection does not wait for them (a click takes 200 ms, starting a program may take seconds).
        /// </summary>
        private void CommandServer_DataArrived(object sender, DataArrivedEventArgs e)
        {
            var clientSocket = e.Socket;
            var message = commandServer.Encoding.GetString(e.Data);
            lock (commandQueueLock)
            {
                commandQueue = commandQueue.ContinueWith(_ => ExecuteCommandsAsync(clientSocket, message),
                    CancellationToken.None, TaskContinuationOptions.DenyChildAttach, TaskScheduler.Default).Unwrap();
            }
        }

        /// <summary>
        /// Sends the answer to the client that asked, without waiting for it: a client slow to receive must not hold up
        /// the commands. A broken connection is closed by its read loop.
        /// </summary>
        private void Reply(Socket clientSocket, string message)
        {
            _ = commandServer.SendNonBlockingAsync(clientSocket, commandServer.Encoding.GetBytes(message))
                .ContinueWith(t => OnErrorOccurred(t.Exception.GetBaseException()), CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        }

        /// <summary>
        /// Whether starting or ending programs is allowed (<see cref="AllowProgramControl"/>); reports it if not.
        /// </summary>
        private bool CheckProgramControl(string message)
        {
            if (AllowProgramControl)
            {
                return true;
            }

            OnErrorOccurred(new UnauthorizedAccessException($"Program control is off ({nameof(AllowProgramControl)}): '{message}' was not run."));
            return false;
        }

        private async Task ExecuteCommandsAsync(Socket clientSocket, string message)
        {
            foreach (var command in VncInputParser.Split(message))
            {
                await ExecuteCommandAsync(clientSocket, command).ConfigureAwait(false);
            }
        }

        private async Task ExecuteCommandAsync(Socket clientSocket, string message)
        {
            try
            {
                Debug.WriteLine($"Message arrived to VNC server: {message}");

                if (message == VncCommand.GetScreenRecorderPort)
                {
                    Reply(clientSocket, $"{VncCommand.ScreenRecorderPortResponse}{VncCommand.Separator}{imageCaptureServer.Server.ListenerPortOfServer}");
                }
                else if (message == VncCommand.GetScreenSize)
                {
                    var size = screenInfoProvider.GetPrimaryScreenSize();
                    Reply(clientSocket, $"{VncCommand.ScreenSize}{VncCommand.Separator}{size.Width}x{size.Height}");
                }
                else if (message.StartsWith($"{VncCommand.KillApp} ", StringComparison.Ordinal))
                {
                    if (CheckProgramControl(message))
                    {
                        ProcessUtils.KillProcesses(message.Substring(VncCommand.KillApp.Length + 1));
                    }
                }
                else if (message.IndexOf(VncCommand.Mouse, StringComparison.Ordinal) > Constants.NotFound)
                {
                    await MouseHandler.ProcessMessageAsync(message).ConfigureAwait(false);
                }
                else if (message.StartsWith($"{VncCommand.KeyPressed} ", StringComparison.Ordinal))
                {
                    // The key may be the space itself.
                    KeyboardSimulator.SendChar(message.Substring(VncCommand.KeyPressed.Length + 1));
                }
                else if (message.StartsWith(VncCommand.Scroll, StringComparison.Ordinal))
                {
                    var values = message.Split(new string[] { $"{VncCommand.Scroll} " }, StringSplitOptions.RemoveEmptyEntries);
                    foreach (var value in values)
                    {
                        if (Int32.TryParse(value, out var scrollValue))
                        {
                            // scrollValue < 0 => scrolls down
                            WinAPI.MouseEvent(WinAPI.MOUSEEVENTF_WHEEL, 0, 0, scrollValue, 0);
                        }
                    }
                }
                else
                {
                    if (!String.IsNullOrEmpty(message) && CheckProgramControl(message))
                    {
                        var command = message.GetProgramAndParameters();
                        var parameters = String.Join(" ", command.Skip(1).Select(param => param.Contains(' ') && !param.StartsWith("\"", StringComparison.Ordinal) ? $"\"{param}\"" : param));
                        ProcessUtils.RunProgramOrFile(command[0], parameters)?.Dispose();
                    }
                }
            }
            catch (Exception ex)
            {
                OnErrorOccurred(ex);
            }
        }

        ~VncServer()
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
                cancellationTokenSource?.Cancel();
                imageCaptureServer.Stop();
                imageCaptureServer.Dispose();
                commandServer.Stop();
                commandServer.Dispose();
                cancellationTokenSource?.Dispose();
            }
        }
    }
}
