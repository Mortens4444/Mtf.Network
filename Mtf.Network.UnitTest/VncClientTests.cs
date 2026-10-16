using Mtf.Network.UnitTest.TestHelpers;
using NUnit.Framework;
using System.Drawing;
using System.Threading;

namespace Mtf.Network.UnitTest
{
    [TestFixture]
    public class VncClientTests
    {
        // VncClient.Dispose() calls Stop(), which calls the underlying Client.Disconnect(). Socket.Disconnect(true)
        // blocks (for up to ~2 minutes) while the receiver still has a Receive() pending on a connection the peer
        // keeps open. Disposing the fake server first closes the connection from the network side, which ends
        // that Receive() and lets Disconnect() return at once.

        [Test]
        public void Start_ConnectsAndSendsGetScreenRecorderPortCommand()
        {
            var server = new FakeTcpServer();
            var client = new VncClient("127.0.0.1", server.Port);
            try
            {
                client.Start();
                server.AcceptOne();

                Assert.That(server.ReceiveText(), Is.EqualTo("getscreenrecorderport"));
            }
            finally
            {
                server.Dispose();
                client.Dispose();
            }
        }

        [Test]
        public void Send_SendsRawMessageThroughTheUnderlyingClient()
        {
            var server = new FakeTcpServer();
            var client = new VncClient("127.0.0.1", server.Port);
            try
            {
                client.Start();
                server.AcceptOne();
                server.ReceiveText();

                client.Send("custom command");

                Assert.That(server.ReceiveText(), Is.EqualTo("custom command"));
            }
            finally
            {
                server.Dispose();
                client.Dispose();
            }
        }

        [Test]
        public void DataArrived_UnknownCommand_RaisesErrorOccurredWithRecognitionMessage()
        {
            var server = new FakeTcpServer();
            var client = new VncClient("127.0.0.1", server.Port);
            try
            {
                string errorMessage = null;
                using (var errorRaised = new ManualResetEventSlim(false))
                {
                    client.ErrorOccurred += (s, e) =>
                    {
                        errorMessage = e.Exception.Message;
                        errorRaised.Set();
                    };

                    client.Start();
                    server.AcceptOne();
                    server.ReceiveText();

                    server.Send("Unknown command");

                    Assert.That(errorRaised.Wait(5000), Is.True);
                }
                Assert.That(errorMessage, Is.EqualTo("Server could not recognize the sent command: Unknown command"));
            }
            finally
            {
                server.Dispose();
                client.Dispose();
            }
        }

        [Test]
        public void DataArrived_UnexpectedMessage_RaisesErrorOccurredWithGenericMessage()
        {
            var server = new FakeTcpServer();
            var client = new VncClient("127.0.0.1", server.Port);
            try
            {
                string errorMessage = null;
                using (var errorRaised = new ManualResetEventSlim(false))
                {
                    client.ErrorOccurred += (s, e) =>
                    {
                        errorMessage = e.Exception.Message;
                        errorRaised.Set();
                    };

                    client.Start();
                    server.AcceptOne();
                    server.ReceiveText();

                    server.Send("something-unexpected");

                    Assert.That(errorRaised.Wait(5000), Is.True);
                }
                Assert.That(errorMessage, Is.EqualTo("Server sent an unexpected message: something-unexpected"));
            }
            finally
            {
                server.Dispose();
                client.Dispose();
            }
        }

        [Test]
        public void DataArrived_ScreenSizeMessage_SetsScreenSize()
        {
            var server = new FakeTcpServer();
            var client = new VncClient("127.0.0.1", server.Port);
            try
            {
                var errorRaised = false;
                client.ErrorOccurred += (s, e) => errorRaised = true;

                client.Start();
                server.AcceptOne();
                server.ReceiveText();

                // The exact reply VncServer sends to getscreensize.
                server.Send("screensize:1920x1080");

                Assert.That(SpinWait.SpinUntil(() => client.ScreenSize == new Size(1920, 1080), 5000), Is.True);
                Assert.That(errorRaised, Is.False);
            }
            finally
            {
                server.Dispose();
                client.Dispose();
            }
        }

        [Test]
        public void Dispose_CanBeCalledTwiceWithoutThrowing()
        {
            var client = new VncClient("127.0.0.1", 1);
            client.Dispose();
            Assert.DoesNotThrow((TestDelegate)(() => client.Dispose()));
        }
    }
}
