using NUnit.Framework;
using System;
using System.Net.Sockets;

namespace Mtf.Network.UnitTest
{
    [TestFixture]
    public class SocketConfiguratorTests
    {
        [Test]
        public void SetTimeout_ThrowsArgumentNullException_WhenSocketIsNull()
        {
            _ = Assert.Throws<ArgumentNullException>((TestDelegate)(() => SocketConfigurator.SetTimeout(null)));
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
            _ = Assert.Throws<ArgumentNullException>((TestDelegate)(() => SocketConfigurator.SetBufferSize(null)));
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
    }
}
