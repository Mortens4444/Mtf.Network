using System;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Mtf.Network.UnitTest.TestHelpers
{
    // Minimal scripted TCP listener used to test line-protocol clients without a real remote server.
    internal sealed class FakeTcpServer : IDisposable
    {
        private readonly TcpListener listener;
        private Socket acceptedSocket;

        public FakeTcpServer()
        {
            listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
        }

        public ushort Port => (ushort)((IPEndPoint)listener.LocalEndpoint).Port;

        public void AcceptOne(int timeoutMs = 5000)
        {
            var result = listener.BeginAcceptSocket(null, null);
            if (!result.AsyncWaitHandle.WaitOne(timeoutMs))
            {
                throw new TimeoutException("No client connected within the timeout.");
            }
            acceptedSocket = listener.EndAcceptSocket(result);
        }

        public string ReceiveText(int timeoutMs = 5000)
        {
            acceptedSocket.ReceiveTimeout = timeoutMs;
            var buffer = new byte[8192];
            var read = acceptedSocket.Receive(buffer);
            return Encoding.UTF8.GetString(buffer, 0, read);
        }

        public void Send(string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            acceptedSocket.Send(bytes);
        }

        public void Dispose()
        {
            acceptedSocket?.Dispose();
            listener.Stop();
        }
    }
}
