using NUnit.Framework;
using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace Mtf.Network.UnitTest
{
    [TestFixture]
    public class SocketConfiguratorTests
    {
        [Test]
        public void SetTimeout_ThrowsArgumentNullException_WhenSocketIsNull()
        {
            _ = Assert.Throws<ArgumentNullException>(() => SocketConfigurator.SetTimeout(null));
        }

        [Test]
        public void SetTimeout_SetsReceiveAndSendTimeout()
        {
            using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                SocketConfigurator.SetTimeout(socket, 1234);

                Assert.That(socket.ReceiveTimeout, Is.EqualTo(1234));
                Assert.That(socket.SendTimeout, Is.EqualTo(1234));
            }
        }

        [Test]
        public void SetBufferSize_ThrowsArgumentNullException_WhenSocketIsNull()
        {
            _ = Assert.Throws<ArgumentNullException>(() => SocketConfigurator.SetBufferSize(null));
        }

        [Test]
        public void SetBufferSize_SetsReceiveAndSendBufferSize()
        {
            using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                SocketConfigurator.SetBufferSize(socket, 16384);

                Assert.That(socket.ReceiveBufferSize, Is.EqualTo(16384));
                Assert.That(socket.SendBufferSize, Is.EqualTo(16384));
            }
        }

        [Test]
        public void ConnectionsHaveLargeBuffersOnBothSides()
        {
            using (var server = new Server(ipAddress: IPAddress.Loopback))
            {
                server.Start();
                using (var client = new Client(server))
                {
                    client.Connect();
                    Assert.That(SpinWait.SpinUntil(() => server.ConnectedClients.Count == 1, 5000), Is.True);

                    foreach (var socket in new[] { client.Socket, server.ConnectedClients.First().Key })
                    {
                        Assert.That(socket.ReceiveBufferSize, Is.GreaterThanOrEqualTo(Constants.SocketBufferSize));
                        Assert.That(socket.SendBufferSize, Is.GreaterThanOrEqualTo(Constants.SocketBufferSize));
                    }
                }
            }
        }
    }
}
