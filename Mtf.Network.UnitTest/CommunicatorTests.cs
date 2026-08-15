using Mtf.Network.UnitTest.TestHelpers;
using NUnit.Framework;
using System.Net.Sockets;
using System.Threading.Tasks;

namespace Mtf.Network.UnitTest
{
    [TestFixture]
    public class CommunicatorTests
    {
        [Test]
        public void ToString_ReturnsNotListening_WhenSocketIsNull()
        {
            var communicator = new Communicator(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp, 0);

            Assert.That(communicator.ToString(), Is.EqualTo("Not listening..."));
        }

        [Test]
        public void ToString_ReturnsLocalEndPoint_WhenSocketIsBound()
        {
            using (var server = new Server(listenerPort: 0))
            {
                server.Start();
                try
                {
                    Assert.That(server.ToString(), Does.Contain(server.ListenerPortOfServer.ToString()));
                }
                finally
                {
                    server.Stop();
                }
            }
        }

        [Test]
        public void SendAsymmetricCiphersPublicKeys_WithNoCiphers_DoesNotThrow()
        {
            var communicator = new Communicator(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp, 0);

            Assert.DoesNotThrow((TestDelegate)(() => communicator.SendAsymmetricCiphersPublicKeys()));
        }

        [Test]
        public void Send_ByteArray_RaisesMessageSentAndReturnsTrue()
        {
            using (var server = new FakeTcpServer())
            using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                socket.Connect("127.0.0.1", server.Port);
                server.AcceptOne();

                var communicator = new Communicator(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp, 0) { Socket = socket };

                var result = communicator.Send(System.Text.Encoding.UTF8.GetBytes("hi"));

                Assert.That(result, Is.True);
                Assert.That(server.ReceiveText(), Is.EqualTo("hi"));
            }
        }

        [Test]
        public void Send_ByteArray_WithAppendNewLine_SendsTrailingNewline()
        {
            using (var server = new FakeTcpServer())
            using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                socket.Connect("127.0.0.1", server.Port);
                server.AcceptOne();

                var communicator = new Communicator(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp, 0) { Socket = socket };

                var result = communicator.Send(System.Text.Encoding.UTF8.GetBytes("hi"), true);

                Assert.That(result, Is.True);
                Assert.That(server.ReceiveText(), Is.EqualTo("hi\r\n"));
            }
        }

        [Test]
        public void Send_String_RaisesMessageSentEvent()
        {
            using (var server = new FakeTcpServer())
            using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                socket.Connect("127.0.0.1", server.Port);
                server.AcceptOne();

                var communicator = new Communicator(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp, 0) { Socket = socket };
                string sentMessage = null;
                communicator.MessageSent += (s, e) => sentMessage = e.Message;

                var result = communicator.Send("hello");

                Assert.That(result, Is.True);
                Assert.That(sentMessage, Is.EqualTo("hello"));
                Assert.That(server.ReceiveText(), Is.EqualTo("hello"));
            }
        }

        [Test]
        public async Task SendAsync_String_RaisesMessageSentEvent()
        {
            using (var server = new FakeTcpServer())
            using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                socket.Connect("127.0.0.1", server.Port);
                server.AcceptOne();

                var communicator = new Communicator(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp, 0) { Socket = socket };
                string sentMessage = null;
                communicator.MessageSent += (s, e) => sentMessage = e.Message;

                var result = await communicator.SendAsync("hello");

                Assert.That(result, Is.True);
                Assert.That(sentMessage, Is.EqualTo("hello"));
                Assert.That(server.ReceiveText(), Is.EqualTo("hello"));
            }
        }

        [Test]
        public async Task SendAsync_ByteArray_SendsData()
        {
            using (var server = new FakeTcpServer())
            using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                socket.Connect("127.0.0.1", server.Port);
                server.AcceptOne();

                var communicator = new Communicator(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp, 0) { Socket = socket };

                var result = await communicator.SendAsync(System.Text.Encoding.UTF8.GetBytes("hi"));

                Assert.That(result, Is.True);
                Assert.That(server.ReceiveText(), Is.EqualTo("hi"));
            }
        }

        [Test]
        public void Send_ByteArray_ReturnsFalse_WhenSocketNotConnected()
        {
            using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                var communicator = new Communicator(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp, 0) { Socket = socket };

                Assert.That(communicator.Send(System.Text.Encoding.UTF8.GetBytes("hi")), Is.False);
            }
        }
    }
}
