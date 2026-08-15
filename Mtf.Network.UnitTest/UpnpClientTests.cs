using Mtf.Network.EventArg;
using Mtf.Network.Models;
using NUnit.Framework;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Mtf.Network.UnitTest
{
    [TestFixture]
    public class UpnpClientTests
    {
        [Test]
        public void Constructor_UsesSsdpMulticastDefaults()
        {
            using (var client = new UpnpClient())
            {
                Assert.That(client.ServerHostnameOrIPAddress, Is.EqualTo("239.255.255.250"));
                Assert.That(client.ListenerPortOfServer, Is.EqualTo(1900));
                Assert.That(client.Encoding, Is.EqualTo(Encoding.ASCII));
                Assert.That(client.Socket.DontFragment, Is.True);
            }
        }

        [Test]
        public async Task SendMessageAsync_SendsRawBytesToTheConfiguredEndpoint()
        {
            using (var udpServer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                var serverPort = ((IPEndPoint)udpServer.Client.LocalEndPoint).Port;
                using (var client = new UpnpClient("127.0.0.1", (ushort)serverPort))
                {
                    var receiveTask = udpServer.ReceiveAsync();

                    await client.SendMessageAsync("hello upnp");

                    Assert.That(await Task.WhenAny(receiveTask, Task.Delay(5000)), Is.EqualTo(receiveTask));
                    Assert.That(Encoding.ASCII.GetString(receiveTask.Result.Buffer), Is.EqualTo("hello upnp"));
                }
            }
        }

        [Test]
        public async Task SendDiscoveryMessage_SendsMSearchRequest()
        {
            using (var udpServer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                var serverPort = ((IPEndPoint)udpServer.Client.LocalEndPoint).Port;
                using (var client = new UpnpClient("127.0.0.1", (ushort)serverPort))
                {
                    var receiveTask = udpServer.ReceiveAsync();

                    await client.SendDiscoveryMessage();

                    Assert.That(await Task.WhenAny(receiveTask, Task.Delay(5000)), Is.EqualTo(receiveTask));
                    var message = Encoding.ASCII.GetString(receiveTask.Result.Buffer);
                    Assert.That(message, Does.StartWith("M-SEARCH * HTTP/1.1\r\n"));
                    Assert.That(message, Does.Contain($"HOST: 127.0.0.1:{serverPort}\r\n"));
                    Assert.That(message, Does.Contain("MAN: \"ssdp:discover\"\r\n"));
                    Assert.That(message, Does.Contain("ST: ssdp:all\r\n"));
                }
            }
        }

        [Test]
        public void DataArrived_WithoutLocationHeader_RaisesDeviceDiscoveredWithoutHttpFetch()
        {
            using (var udpServer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                var serverPort = ((IPEndPoint)udpServer.Client.LocalEndPoint).Port;
                using (var client = new UpnpClient("127.0.0.1", (ushort)serverPort))
                using (var discovered = new ManualResetEventSlim(false))
                {
                    Device device = null;
                    client.DeviceDiscovered += (s, e) =>
                    {
                        device = e.Device;
                        discovered.Set();
                    };

                    client.Connect();

                    var response = Encoding.ASCII.GetBytes(
                        "HTTP/1.1 200 OK\r\nCache-Control: max-age=1800\r\nST: upnp:rootdevice\r\nEXT:\r\nSERVER: test-server\r\nUSN: uuid:test::upnp:rootdevice\r\n\r\n");
                    _ = udpServer.Client.SendTo(response, new IPEndPoint(IPAddress.Loopback, client.ListenerPortOfClient));

                    Assert.That(discovered.Wait(5000), Is.True);
                    // ExtractBetween is not trimming whitespace, so the leading space after ":" survives.
                    Assert.That(device.CacheContol, Is.EqualTo(" max-age=1800"));
                    Assert.That(device.ST, Is.EqualTo(" upnp:rootdevice"));
                    Assert.That(device.Server, Is.EqualTo(" test-server"));
                    Assert.That(device.USN, Is.EqualTo(" uuid:test::upnp:rootdevice"));
                    Assert.That(device.Location, Is.Null.Or.Empty);
                }
            }
        }
    }
}
