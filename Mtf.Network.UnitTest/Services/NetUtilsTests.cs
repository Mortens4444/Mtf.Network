using Mtf.Network.Services;
using NUnit.Framework;
using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;

namespace Mtf.Network.UnitTest.Services
{
    [TestFixture]
    public class NetUtilsTests
    {
        [Test]
        public void FormatIPEndPoint_ReturnsExpectedByteSequence()
        {
            var endPoint = new IPEndPoint(IPAddress.Parse("192.168.1.10"), 4660);

            var result = NetUtils.FormatIPEndPoint(endPoint);

            Assert.That(result, Is.EqualTo("192,168,1,10,18,52"));
        }

        [Test]
        public void FormatIPEndPoint_ThrowsArgumentNullException_WhenEndPointIsNull()
        {
            Assert.Throws<ArgumentNullException>((TestDelegate)(() => NetUtils.FormatIPEndPoint(null)));
        }

        [TestCase(1, (byte)0, (byte)1)]
        [TestCase(65535, (byte)255, (byte)255)]
        public void FormatIPEndPoint_EncodesPortAsTwoTrailingBytes(int port, byte expectedP1, byte expectedP2)
        {
            var endPoint = new IPEndPoint(IPAddress.Loopback, port);

            var parts = NetUtils.FormatIPEndPoint(endPoint).Split(',');

            Assert.Multiple((TestDelegate)(() =>
            {
                Assert.That(byte.Parse(parts[4]), Is.EqualTo(expectedP1));
                Assert.That(byte.Parse(parts[5]), Is.EqualTo(expectedP2));
            }));
        }

        [Test]
        public void IsPortAvailable_ReturnsFalse_WhenPortIsOccupied()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                var port = ((IPEndPoint)listener.LocalEndpoint).Port;

                Assert.That(NetUtils.IsPortAvailable(port), Is.False);
            }
            finally
            {
                listener.Stop();
            }
        }

        [Test]
        public void IsPortAvailable_ReturnsTrue_AfterPortIsReleased()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();

            Assert.That(NetUtils.IsPortAvailable(port), Is.True);
        }

        [Test]
        public void GetFreePort_ReturnsPortWithinValidRange()
        {
            var port = NetUtils.GetFreePort();

            Assert.That(port, Is.InRange(1024, 65534));
        }

        [Test]
        public void GetFreePort_ReturnsAvailablePort()
        {
            var port = NetUtils.GetFreePort();

            Assert.That(NetUtils.IsPortAvailable(port), Is.True);
        }

        [Test]
        public void AreTheSameIp_ReturnsTrue_WhenStringsAreIdentical()
        {
            Assert.That(NetUtils.AreTheSameIp("10.0.0.5", "10.0.0.5"), Is.True);
        }

        [Test]
        public void AreTheSameIp_ReturnsFalse_WhenNeitherIsLocalOrWildcard()
        {
            Assert.That(NetUtils.AreTheSameIp("8.8.8.8", "1.1.1.1"), Is.False);
        }

        [Test]
        public void AreTheSameIp_ReturnsFalse_WhenOnlyOneSideIsWildcard()
        {
            Assert.That(NetUtils.AreTheSameIp("0.0.0.0", "8.8.8.8"), Is.False);
        }

        [Test]
        public void AreTheSameIp_ReturnsTrue_WhenWildcardMatchesLocalAddress()
        {
            var localIp = NetUtils.GetLocalIPAddresses(AddressFamily.InterNetwork).FirstOrDefault();
            if (localIp == null)
            {
                Assert.Ignore("No local IPv4 address is configured on this machine.");
            }

            Assert.That(NetUtils.AreTheSameIp("0.0.0.0", localIp), Is.True);
        }

        [Test]
        public void GetLocalIPAddresses_ReturnsOnlyRequestedAddressFamily()
        {
            var addresses = NetUtils.GetLocalIPAddresses(AddressFamily.InterNetwork).ToList();

            Assert.That(addresses.All(ip => IPAddress.Parse(ip).AddressFamily == AddressFamily.InterNetwork), Is.True);
        }

        [Test]
        public void CreateSocket_Server_BindsAndListensOnFreePort()
        {
            using (var socket = NetUtils.CreateSocket(IPAddress.Loopback, 0, AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp, true))
            {
                Assert.Multiple((TestDelegate)(() =>
                {
                    Assert.That(socket.IsBound, Is.True);
                    Assert.That(((IPEndPoint)socket.LocalEndPoint).Port, Is.InRange(1024, 65534));
                }));
            }
        }

        [Test]
        public void CreateSocket_Client_ConnectsToListeningServer()
        {
            using (var serverSocket = NetUtils.CreateSocket(IPAddress.Loopback, 0, AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp, true))
            {
                var port = ((IPEndPoint)serverSocket.LocalEndPoint).Port;

                using (var clientSocket = NetUtils.CreateSocket(IPAddress.Loopback, port, AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp, false))
                {
                    Assert.That(clientSocket.Connected, Is.True);
                }
            }
        }

        [Test]
        public void CreateSocket_Client_ThrowsSocketException_WhenConnectionIsRefused()
        {
            var port = NetUtils.GetFreePort();

            Assert.Throws<SocketException>((TestDelegate)(() => NetUtils.CreateSocket(IPAddress.Loopback, port, AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp, false)));
        }
    }
}
