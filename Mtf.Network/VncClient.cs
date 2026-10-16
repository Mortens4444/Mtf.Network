using Mtf.Network.Enums;
using Mtf.Network.EventArg;
using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading;

namespace Mtf.Network
{
    public class VncClient : IDisposable
    {
        private readonly Client client;
        private readonly string serverHost;
        
        private VideoCaptureClient videoCaptureClient;
        private int disposed;

        public event EventHandler<FrameArrivedEventArgs> FrameArrived;
        public event EventHandler<ExceptionEventArgs> ErrorOccurred;

        /// <summary>
        /// The server's primary screen size from its last screensize reply, or Size.Empty before that.
        /// </summary>
        public Size ScreenSize { get; private set; }

        public VncClient(string serverHost, ushort listenerPort)
        {
            this.serverHost = serverHost;

            client = new Client(serverHost, listenerPort);
            client.DataArrived += Client_DataArrived;
            client.ErrorOccurred += Client_ErrorOccurred;
        }

        private void VideoCaptureClient_FrameArrived(object sender, FrameArrivedEventArgs e)
        {
            Console.WriteLine("Frame arrived to VNC client.");
            FrameArrived?.Invoke(this, e);
        }

        private void Client_DataArrived(object sender, DataArrivedEventArgs e)
        {
            var message = client.Encoding.GetString(e.Data);
            Console.WriteLine($"Message arrived to VNC client: {message}");

            if (message.StartsWith(VncCommand.ScreenRecorderPortResponse))
            {
                var messageParts = message.Split(VncCommand.Separator);
                if (UInt16.TryParse(messageParts[1], out var port))
                {
                    videoCaptureClient = new VideoCaptureClient(serverHost, port);
                    videoCaptureClient.FrameArrived += VideoCaptureClient_FrameArrived;
                    videoCaptureClient.Start();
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
            videoCaptureClient?.Stop();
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
                videoCaptureClient?.Dispose();
                client.Dispose();
            }
        }
    }
}
