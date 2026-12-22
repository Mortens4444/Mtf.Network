using Mtf.Network.Services;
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

        /// <summary>
        /// Plays the server's side of the password check (Server.Password) with the accepted client.
        /// </summary>
        /// <returns>Whether the client knew the password.</returns>
        public bool CompletePasswordCheck(string password, int timeoutMs = 5000)
        {
            var authentication = new PasswordAuthentication(password);
            var nonce = PasswordAuthentication.CreateNonce();
            acceptedSocket.Send(authentication.CreateChallenge(nonce));
            acceptedSocket.ReceiveTimeout = timeoutMs;
            var accepted = authentication.Verify(nonce, PasswordAuthentication.ReadLine(buffer => acceptedSocket.Receive(buffer)));
            acceptedSocket.Send(accepted ? PasswordAuthentication.Accepted : PasswordAuthentication.Rejected);
            return accepted;
        }

        public string ReceiveText(int timeoutMs = 5000)
        {
            return Encoding.UTF8.GetString(ReceiveBytes(timeoutMs));
        }

        public byte[] ReceiveBytes(int timeoutMs = 5000)
        {
            acceptedSocket.ReceiveTimeout = timeoutMs;
            var buffer = new byte[8192];
            var read = acceptedSocket.Receive(buffer);
            var result = new byte[read];
            Array.Copy(buffer, result, read);
            return result;
        }

        public void Send(string text)
        {
            Send(Encoding.UTF8.GetBytes(text));
        }

        public void Send(byte[] bytes)
        {
            acceptedSocket.Send(bytes);
        }

        public void Dispose()
        {
            acceptedSocket?.Dispose();
            listener.Stop();
        }
    }
}
