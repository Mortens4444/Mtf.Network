using Mtf.Network.Interfaces;
using Mtf.Network.UnitTest.TestHelpers;
using NUnit.Framework;
using System;
using System.Drawing;
using System.Net.Sockets;

namespace Mtf.Network.UnitTest
{
    [TestFixture]
    public class VncServerTests
    {
        // VncServer.Start() also spins up real screen-capture (WinAPI-bound, out of unit-test scope).
        // These tests exercise construction and command routing directly against CommandServer
        // instead, without ever calling Start()/Dispose() (both assume Start() ran first - a
        // pre-existing gap: they NullReferenceException on a cancellationTokenSource that Start()
        // never assigned).

        private sealed class StubScreenInfoProvider : IScreenInfoProvider
        {
            public string Id => "stub-screen";

            public Rectangle GetBounds() => new Rectangle(0, 0, 1920, 1080);

            public Size GetPrimaryScreenSize() => new Size(1920, 1080);
        }

        [Test]
        public void Constructor_ThrowsArgumentNullException_WhenScreenInfoProviderIsNull()
        {
            _ = Assert.Throws<ArgumentNullException>((TestDelegate)(() => new VncServer(null)));
        }

        [Test]
        public void Constructor_WiresUpCommandServerAndImageCaptureServer()
        {
            var vncServer = new VncServer(new StubScreenInfoProvider());

            Assert.That(vncServer.CommandServer, Is.Not.Null);
            Assert.That(vncServer.ImageCaptureServer, Is.Not.Null);
        }

        [Test]
        public void CommandServerDataArrived_GetScreenSize_RepliesWithScreenDimensions()
        {
            var vncServer = new VncServer(new StubScreenInfoProvider());
            try
            {
                vncServer.CommandServer.Start();

                using (var rawClient = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
                {
                    rawClient.Connect("127.0.0.1", vncServer.CommandServer.ListenerPortOfServer);

                    var request = System.Text.Encoding.UTF8.GetBytes("getscreensize");
                    _ = rawClient.Send(request);

                    var buffer = new byte[256];
                    rawClient.ReceiveTimeout = 5000;
                    var read = rawClient.Receive(buffer);
                    var response = System.Text.Encoding.UTF8.GetString(buffer, 0, read);

                    Assert.That(response, Is.EqualTo("screensize:1920x1080"));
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
