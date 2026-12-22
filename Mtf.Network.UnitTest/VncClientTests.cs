using Mtf.Network.UnitTest.TestHelpers;
using NUnit.Framework;
using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;

namespace Mtf.Network.UnitTest
{
    [TestFixture]
    public class VncClientTests
    {
        private const string Password = "vnc test password";

        /// <summary>
        /// Starts the client against the fake server, which plays the password check meanwhile (Start() waits for it).
        /// </summary>
        private static void Start(VncClient client, FakeTcpServer server)
        {
            var serverSide = Task.Run(() =>
            {
                server.AcceptOne();
                return server.CompletePasswordCheck(Password);
            });
            client.Start();
            Assert.That(serverSide.Result, Is.True);
        }

        [Test]
        public void Constructor_WithoutPassword_Throws()
        {
            _ = Assert.Throws<ArgumentException>(() => new VncClient("127.0.0.1", 1, null));
            _ = Assert.Throws<ArgumentException>(() => new VncClient("127.0.0.1", 1, String.Empty));
        }

        [Test]
        public void Start_ConnectsAndSendsGetScreenRecorderPortCommand()
        {
            var server = new FakeTcpServer();
            var client = new VncClient("127.0.0.1", server.Port, Password);
            try
            {
                Start(client, server);

                Assert.That(server.ReceiveText(), Is.EqualTo("getscreenrecorderport"));
            }
            finally
            {
                server.Dispose();
                client.Dispose();
            }
        }

        [Test]
        public void Start_WithWrongPassword_Throws()
        {
            var server = new FakeTcpServer();
            var client = new VncClient("127.0.0.1", server.Port, "wrong password");
            try
            {
                var serverSide = Task.Run(() =>
                {
                    server.AcceptOne();
                    return server.CompletePasswordCheck(Password);
                });

                _ = Assert.Throws<System.Security.Authentication.AuthenticationException>(() => client.Start());
                Assert.That(serverSide.Result, Is.False);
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
            var client = new VncClient("127.0.0.1", server.Port, Password);
            try
            {
                Start(client, server);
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
            var client = new VncClient("127.0.0.1", server.Port, Password);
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

                    Start(client, server);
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
            var client = new VncClient("127.0.0.1", server.Port, Password);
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

                    Start(client, server);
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
            var client = new VncClient("127.0.0.1", server.Port, Password);
            try
            {
                var errorRaised = false;
                client.ErrorOccurred += (s, e) => errorRaised = true;

                Start(client, server);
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
            var client = new VncClient("127.0.0.1", 1, Password);
            client.Dispose();
            Assert.DoesNotThrow(() => client.Dispose());
        }
    }
}
