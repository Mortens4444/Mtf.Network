using Mtf.Network.Enums;
using Mtf.Network.Models;
using NUnit.Framework;
using System;

namespace Mtf.Network.UnitTest.Models
{
    [TestFixture]
    public class HttpPacketTests
    {
        [Test]
        public void ToString_StartsWithRequestLine()
        {
            var packet = new HttpPacket(new Uri("http://example.com/path?query=1"));

            var text = packet.ToString();

            Assert.That(text, Does.StartWith("GET /path?query=1 HTTP/1.1\r\n"));
        }

        [Test]
        public void ToString_UsesConfiguredHttpMethod()
        {
            var packet = new HttpPacket(new Uri("http://example.com/")) { HttpMethod = HttpMethod.POST };

            Assert.That(packet.ToString(), Does.StartWith("POST / HTTP/1.1\r\n"));
        }

        [Test]
        public void HttpProtocol_IsHttps_ForHttpsScheme()
        {
            var packet = new HttpPacket(new Uri("https://example.com/"));

            Assert.That(packet.HttpProtocol, Is.EqualTo(HttpProtocol.HTTPS));
            Assert.That(packet.ToString(), Does.StartWith("GET / HTTP/1.1\r\n"));
        }

        [Test]
        public void ToString_IncludesHostHeaderWithNonDefaultPort()
        {
            var packet = new HttpPacket(new Uri("http://example.com:8080/"));

            Assert.That(packet.Host, Is.EqualTo("example.com:8080"));
            Assert.That(packet.ToString(), Does.Contain("Host: example.com:8080\r\n"));
        }

        [Test]
        public void ToString_IncludesHostHeaderWithoutDefaultPort()
        {
            var packet = new HttpPacket(new Uri("http://example.com/"));

            Assert.That(packet.Host, Is.EqualTo("example.com"));
            Assert.That(packet.ToString(), Does.Contain("Host: example.com\r\n"));
        }

        [Test]
        public void ToString_IncludesNonEmptyDefaultHeaders()
        {
            var packet = new HttpPacket(new Uri("http://example.com/"));

            var text = packet.ToString();

            Assert.That(text, Does.Contain("Accept: */*\r\n"));
            Assert.That(text, Does.Contain("Accept-Charset: UTF-8\r\n"));
            Assert.That(text, Does.Contain("Cache-Control: no-cache\r\n"));
        }

        [Test]
        public void ToString_OmitsEmptyHeaders()
        {
            var packet = new HttpPacket(new Uri("http://example.com/"));

            Assert.That(packet.ToString(), Does.Not.Contain("Authorization:"));
        }

        [Test]
        public void ToString_AppendsKeepAliveConnectionHeader_WhenEnabled()
        {
            var packet = new HttpPacket(new Uri("http://example.com/")) { KeepAliveConnection = true };

            Assert.That(packet.ToString(), Does.Contain("Connection: Keep-Alive\r\n"));
        }

        [Test]
        public void ToString_EndsWithBlankLine()
        {
            var packet = new HttpPacket(new Uri("http://example.com/"));

            Assert.That(packet.ToString(), Does.EndWith("\r\n\r\n"));
        }

        [Test]
        public void HttpProtocolVersion_FormatsAsMajorDotMinor()
        {
            var packet = new HttpPacket(new Uri("http://example.com/")) { HttpProtocolVersion = HttpProtocolVersion.Http20 };

            Assert.That(packet.ToString(), Does.StartWith("GET / HTTP/2.0\r\n"));
        }
    }
}
