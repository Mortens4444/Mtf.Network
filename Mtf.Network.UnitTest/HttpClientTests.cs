using Mtf.Network.Models;
using Mtf.Network.UnitTest.TestHelpers;
using NUnit.Framework;
using System;

namespace Mtf.Network.UnitTest
{
    [TestFixture]
    public class HttpClientTests
    {
        [Test]
        public void Constructor_ThrowsArgumentNullException_WhenUriIsNull()
        {
            _ = Assert.Throws<ArgumentNullException>((TestDelegate)(() => new HttpClient(null)));
        }

        [Test]
        public void Constructor_UsesHostAndPortFromUri()
        {
            using (var client = new HttpClient(new Uri("http://127.0.0.1:8080/")))
            {
                Assert.That(client.ServerHostnameOrIPAddress, Is.EqualTo("127.0.0.1"));
                Assert.That(client.ListenerPortOfServer, Is.EqualTo(8080));
            }
        }

        [Test]
        public void Send_ThrowsArgumentNullException_WhenPacketIsNull()
        {
            using (var client = new HttpClient(new Uri("http://127.0.0.1:1/")))
            {
                _ = Assert.Throws<ArgumentNullException>((TestDelegate)(() => client.Send((HttpPacket)null)));
            }
        }

        [Test]
        public void Send_SendsFormattedHttpRequest()
        {
            using (var server = new FakeTcpServer())
            using (var client = new HttpClient(new Uri($"http://127.0.0.1:{server.Port}/path")))
            {
                client.Connect();
                server.AcceptOne();

                client.Send(new HttpPacket(new Uri($"http://127.0.0.1:{server.Port}/path")));

                var received = server.ReceiveText();
                Assert.That(received, Does.StartWith("GET /path HTTP/1.1\r\n"));
                Assert.That(received, Does.Contain($"Host: 127.0.0.1:{server.Port}\r\n"));
            }
        }
    }
}
