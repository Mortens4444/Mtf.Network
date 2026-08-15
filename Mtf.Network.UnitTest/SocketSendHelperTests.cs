using Mtf.Network.UnitTest.TestHelpers;
using NUnit.Framework;
using System;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

namespace Mtf.Network.UnitTest
{
    [TestFixture]
    public class SocketSendHelperTests
    {
        [Test]
        public void Send_ThrowsArgumentNullException_WhenBytesAreNull()
        {
            using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                _ = Assert.Throws<ArgumentNullException>((TestDelegate)(() =>
                    SocketSendHelper.Send(socket, null, socket, false, false, Encoding.UTF8, null)));
            }
        }

        [Test]
        public void Send_ReturnsFalse_WhenSocketIsNotConnected()
        {
            using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                var result = SocketSendHelper.Send(socket, new byte[] { 1 }, socket, false, false, Encoding.UTF8, null);
                Assert.That(result, Is.False);
            }
        }

        [Test]
        public void Send_ReturnsFalse_WhenSocketIsNull()
        {
            var result = SocketSendHelper.Send(null, new byte[] { 1 }, null, false, false, Encoding.UTF8, null);
            Assert.That(result, Is.False);
        }

        [Test]
        public void Send_WithAppendNewLine_SendsDataThenNewline()
        {
            using (var server = new FakeTcpServer())
            using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                socket.Connect("127.0.0.1", server.Port);
                server.AcceptOne();

                var result = SocketSendHelper.Send(socket, Encoding.UTF8.GetBytes("hi"), socket, true, false, Encoding.UTF8, null);

                Assert.That(result, Is.True);
                Assert.That(server.ReceiveText(), Is.EqualTo("hi" + Environment.NewLine));
            }
        }

        [Test]
        public void SendAsync_ThrowsArgumentNullException_WhenBytesAreNull()
        {
            using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                _ = Assert.Throws<ArgumentNullException>((TestDelegate)(() =>
                    SocketSendHelper.SendAsync(socket, null, false, Encoding.UTF8, null)));
            }
        }

        [Test]
        public async Task SendAsync_ReturnsFalse_WhenSocketIsNotConnected()
        {
            using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                var result = await SocketSendHelper.SendAsync(socket, new byte[] { 1 }, false, Encoding.UTF8, null);
                Assert.That(result, Is.False);
            }
        }

        [Test]
        public async Task SendAsync_WithAppendNewLine_SendsDataThenNewline()
        {
            using (var server = new FakeTcpServer())
            using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                socket.Connect("127.0.0.1", server.Port);
                server.AcceptOne();

                var result = await SocketSendHelper.SendAsync(socket, Encoding.UTF8.GetBytes("hi"), true, Encoding.UTF8, null);

                Assert.That(result, Is.True);
                Assert.That(server.ReceiveText(), Is.EqualTo("hi" + Environment.NewLine));
            }
        }

        [Test]
        public async Task SendAsync_WithoutAppendNewLine_SendsDataOnly()
        {
            using (var server = new FakeTcpServer())
            using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                socket.Connect("127.0.0.1", server.Port);
                server.AcceptOne();

                var result = await SocketSendHelper.SendAsync(socket, Encoding.UTF8.GetBytes("hi"), false, Encoding.UTF8, null);

                Assert.That(result, Is.True);
                Assert.That(server.ReceiveText(), Is.EqualTo("hi"));
            }
        }
    }
}
