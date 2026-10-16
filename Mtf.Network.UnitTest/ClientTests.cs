using Mtf.Network.UnitTest.TestHelpers;
using NUnit.Framework;
using NUnit.Framework.Constraints;
using System;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Mtf.Network.UnitTest
{
    [TestFixture]
    public class ClientTests
    {
        private static Task GetReceiverTask(Client client)
        {
            return (Task)typeof(Client).GetField("receiverTask", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(client);
        }

        [Test]
        public void Receiver_Stops_WhenPeerClosesGracefully()
        {
            var server = new FakeTcpServer();
            using (var client = new Client("127.0.0.1", server.Port))
            {
                client.Connect();
                server.AcceptOne();

                server.Dispose();

                Assert.That(GetReceiverTask(client).Wait(5000), Is.True);
            }
        }

        [Test]
        public void DataStartingWithKeyHeader_IsDeliveredAsData_WhenNoKeyIsExpected()
        {
            using (var server = new FakeTcpServer())
            using (var client = new Client("127.0.0.1", server.Port))
            using (var received = new ManualResetEventSlim(false))
            {
                string text = null;
                client.DataArrived += (s, e) =>
                {
                    text = Encoding.UTF8.GetString(e.Data);
                    received.Set();
                };
                client.Connect();
                server.AcceptOne();

                server.Send("RSA key: is what the doc says");

                Assert.That(received.Wait(5000), Is.True);
                Assert.That(text, Is.EqualTo("RSA key: is what the doc says"));
            }
        }

        [Test]
        public void Dispose_ConnectedClient_DoesNotWaitForDisposeTimeout()
        {
            using (var server = new FakeTcpServer())
            {
                var client = new Client("127.0.0.1", server.Port);
                client.Connect();
                server.AcceptOne();

                var stopwatch = Stopwatch.StartNew();
                client.Dispose();

                Assert.That(stopwatch.ElapsedMilliseconds, Is.LessThan(Constants.DisposeTimeout));
                Assert.That(GetReceiverTask(client).IsCompleted, Is.True);
            }
        }

        [Test]
        public void Dispose_AfterDisconnect_ClosesSocket()
        {
            var server = new FakeTcpServer();
            var client = new Client("127.0.0.1", server.Port);
            client.Connect();
            server.AcceptOne();
            var socket = client.Socket;

            // Socket.Disconnect(true) blocks while a Receive() is pending on a connection the peer keeps
            // open, so let the peer close first.
            server.Dispose();
            client.Disconnect();
            client.Dispose();

            Assert.That(new ActualValueDelegate<int>(() => socket.Available), Throws.TypeOf<ObjectDisposedException>());
        }
    }
}
