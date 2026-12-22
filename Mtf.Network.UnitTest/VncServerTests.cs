using Mtf.Network.Interfaces;
using Mtf.Network.Services;
using NUnit.Framework;
using System;
using System.Drawing;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace Mtf.Network.UnitTest
{
    [TestFixture]
    public class VncServerTests
    {
        // VncServer.Start() also spins up real screen-capture (WinAPI-bound, out of unit-test scope).
        // These tests exercise construction and command routing directly against CommandServer
        // instead, without ever calling Start().

        private const string Password = "vnc test password";

        private sealed class StubScreenInfoProvider : IScreenInfoProvider
        {
            public string Id => "stub-screen";

            public Rectangle GetBounds() => new Rectangle(0, 0, 1920, 1080);

            public Size GetPrimaryScreenSize() => new Size(1920, 1080);
        }

        /// <summary>
        /// Connects a raw socket to the command server and passes its password check.
        /// </summary>
        private static Socket ConnectAndAuthenticate(VncServer vncServer, string password = Password)
        {
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            socket.Connect("127.0.0.1", vncServer.CommandServer.ListenerPortOfServer);
            socket.ReceiveTimeout = 5000;
            _ = socket.Send(PasswordAuthentication.CreateResponse(password, PasswordAuthentication.ReadLine(buffer => socket.Receive(buffer))));
            PasswordAuthentication.CheckAnswer(PasswordAuthentication.ReadLine(buffer => socket.Receive(buffer)));
            return socket;
        }

        [Test]
        public void Constructor_ThrowsArgumentNullException_WhenScreenInfoProviderIsNull()
        {
            _ = Assert.Throws<ArgumentNullException>(() => new VncServer(null, Password));
        }

        [Test]
        public void Constructor_ThrowsArgumentException_WithoutPassword()
        {
            _ = Assert.Throws<ArgumentException>(() => new VncServer(new StubScreenInfoProvider(), null));
            _ = Assert.Throws<ArgumentException>(() => new VncServer(new StubScreenInfoProvider(), String.Empty));
        }

        [Test]
        public void Constructor_ProtectsBothChannelsWithThePassword()
        {
            using (var vncServer = new VncServer(new StubScreenInfoProvider(), Password))
            {
                Assert.That(vncServer.CommandServer.Password, Is.EqualTo(Password));
                Assert.That(vncServer.ImageCaptureServer.Password, Is.EqualTo(Password));
                Assert.That(vncServer.AllowProgramControl, Is.False);
            }
        }

        [Test]
        public void StopAndDispose_WithoutStart_DoNotThrow()
        {
            var vncServer = new VncServer(new StubScreenInfoProvider(), Password);

            Assert.That(() => vncServer.Stop(), Throws.Nothing);
            Assert.That(() => vncServer.Dispose(), Throws.Nothing);
        }

        [Test]
        public void Constructor_WiresUpCommandServerAndImageCaptureServer()
        {
            var vncServer = new VncServer(new StubScreenInfoProvider(), Password);

            Assert.That(vncServer.CommandServer, Is.Not.Null);
            Assert.That(vncServer.ImageCaptureServer, Is.Not.Null);
        }

        [Test]
        public void CommandServerDataArrived_GetScreenSize_RepliesWithScreenDimensions()
        {
            var vncServer = new VncServer(new StubScreenInfoProvider(), Password);
            try
            {
                vncServer.CommandServer.Start();

                using (var rawClient = ConnectAndAuthenticate(vncServer))
                {
                    _ = rawClient.Send(Encoding.UTF8.GetBytes("getscreensize"));

                    var buffer = new byte[256];
                    var read = rawClient.Receive(buffer);
                    var response = Encoding.UTF8.GetString(buffer, 0, read);

                    Assert.That(response, Is.EqualTo("screensize:1920x1080"));
                }
            }
            finally
            {
                vncServer.CommandServer.Stop();
                vncServer.CommandServer.Dispose();
            }
        }

        [Test]
        public void Commands_OfAClientWithoutThePassword_AreNotRun()
        {
            var vncServer = new VncServer(new StubScreenInfoProvider(), Password);
            vncServer.CommandServer.AuthenticationTimeout = 500;
            try
            {
                vncServer.CommandServer.Start();

                using (var rawClient = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
                {
                    rawClient.Connect("127.0.0.1", vncServer.CommandServer.ListenerPortOfServer);
                    rawClient.ReceiveTimeout = 5000;
                    _ = rawClient.Send(Encoding.UTF8.GetBytes("getscreensize"));

                    // The only answer is the challenge, then the connection is closed.
                    var challenge = PasswordAuthentication.ReadLine(buffer => rawClient.Receive(buffer));
                    Assert.That(challenge, Does.StartWith("MTF-AUTH-CHALLENGE "));
                    var buffer2 = new byte[256];
                    Assert.That(rawClient.Receive(buffer2), Is.EqualTo(0));
                    Assert.That(vncServer.CommandServer.ConnectedClients, Is.Empty);
                }
            }
            finally
            {
                vncServer.CommandServer.Stop();
                vncServer.CommandServer.Dispose();
            }
        }

        [Test]
        public void ProgramControl_IsOffByDefault()
        {
            var vncServer = new VncServer(new StubScreenInfoProvider(), Password);
            Exception error = null;
            using (var errorRaised = new ManualResetEventSlim(false))
            {
                vncServer.ErrorOccurred += (s, e) =>
                {
                    error = e.Exception;
                    errorRaised.Set();
                };
                try
                {
                    vncServer.CommandServer.Start();

                    using (var rawClient = ConnectAndAuthenticate(vncServer))
                    {
                        // With program control on this would be started (and fail with a Win32Exception).
                        _ = rawClient.Send(Encoding.UTF8.GetBytes("mtf-network-test-no-such-program"));

                        Assert.That(errorRaised.Wait(5000), Is.True);
                        Assert.That(error, Is.TypeOf<UnauthorizedAccessException>());
                    }
                }
                finally
                {
                    vncServer.CommandServer.Stop();
                    vncServer.CommandServer.Dispose();
                }
            }
        }
    }
}
