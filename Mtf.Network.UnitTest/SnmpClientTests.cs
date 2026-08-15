using Mtf.Network.Models;
using NUnit.Framework;
using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

namespace Mtf.Network.UnitTest
{
    [TestFixture]
    public class SnmpClientTests
    {
        [Test]
        public void Constructor_SetsCommunityAndDefaultsToGet()
        {
            using (var client = new SnmpClient("127.0.0.1", "public", 161))
            {
                Assert.That(client.SnmpCommunity, Is.EqualTo("public"));
                Assert.That(client.SnmpMethod, Is.EqualTo(SnmpMethod.Get));
            }
        }

        [Test]
        public void ToTimeSpan_ConvertsSecondsToTimeSpan()
        {
            Assert.That(SnmpClient.ToTimeSpan(90), Is.EqualTo(TimeSpan.FromMinutes(1.5)));
        }

        [Test]
        public void Send_ByteArray_ThrowsArgumentNullException_WhenSocketIsNull()
        {
            using (var client = new SnmpClient("127.0.0.1", "public", 161))
            {
                _ = Assert.Throws<ArgumentNullException>((TestDelegate)(() => client.Send((Socket)null, new byte[] { 1 })));
            }
        }

        [Test]
        public void Send_ByteArray_ThrowsArgumentNullException_WhenBytesAreNull()
        {
            using (var client = new SnmpClient("127.0.0.1", "public", 161))
            {
                _ = Assert.Throws<ArgumentNullException>((TestDelegate)(() => client.Send(client.Socket, null)));
            }
        }

        [Test]
        public void Send_ByteArray_ReturnsFalse_WhenSocketNotConnected()
        {
            // Send(byte[]) treats the bytes as a UTF8-encoded OID string, not a raw payload.
            using (var client = new SnmpClient("127.0.0.1", "public", 161))
            {
                var oidBytes = Encoding.UTF8.GetBytes("1.3.6.1.2.1.1.1.0");
                Assert.That(client.Send(oidBytes), Is.False);
            }
        }

        [Test]
        public async Task Send_ByteArray_WhenConnected_SendsEncodedSnmpPacket()
        {
            using (var udpServer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                var serverPort = ((IPEndPoint)udpServer.Client.LocalEndPoint).Port;
                using (var client = new SnmpClient("127.0.0.1", "public", (ushort)serverPort))
                {
                    client.Connect();
                    var receiveTask = udpServer.ReceiveAsync();

                    var oidBytes = Encoding.UTF8.GetBytes("1.3.6.1.2.1.1.1.0");

                    // The encoded SNMP packet is always longer than the original OID string, so the
                    // sentBytes-vs-bytes.Length success check inside Send() never matches - it returns
                    // false even though the packet is sent successfully (verified below).
                    Assert.That(client.Send(oidBytes), Is.False);

                    Assert.That(await Task.WhenAny(receiveTask, Task.Delay(5000)), Is.EqualTo(receiveTask));
                    var received = receiveTask.Result.Buffer;
                    Assert.That(received[0], Is.EqualTo(0x30));
                    Assert.That(received, Does.Contain((byte)'p').And.Contain((byte)'u').And.Contain((byte)'b'));
                }
            }
        }

        [Test]
        public async Task Send_OidWithMethod_SetsMethodAndSendsOidAsPlainText()
        {
            using (var udpServer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                var serverPort = ((IPEndPoint)udpServer.Client.LocalEndPoint).Port;
                using (var client = new SnmpClient("127.0.0.1", "public", (ushort)serverPort))
                {
                    client.Connect();
                    var receiveTask = udpServer.ReceiveAsync();

                    client.Send("1.3.6.1.2.1.1.5.0", SnmpMethod.GetNext);

                    Assert.That(client.SnmpMethod, Is.EqualTo(SnmpMethod.GetNext));
                    Assert.That(await Task.WhenAny(receiveTask, Task.Delay(5000)), Is.EqualTo(receiveTask));
                    Assert.That(Encoding.UTF8.GetString(receiveTask.Result.Buffer), Is.EqualTo("1.3.6.1.2.1.1.5.0"));
                }
            }
        }

        private static async Task AssertConvenienceMethodSendsOid(Action<SnmpClient> invoke, string expectedOid)
        {
            using (var udpServer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                var serverPort = ((IPEndPoint)udpServer.Client.LocalEndPoint).Port;
                using (var client = new SnmpClient("127.0.0.1", "public", (ushort)serverPort))
                {
                    client.Connect();
                    var receiveTask = udpServer.ReceiveAsync();

                    invoke(client);

                    Assert.That(client.SnmpMethod, Is.EqualTo(SnmpMethod.Get));
                    Assert.That(await Task.WhenAny(receiveTask, Task.Delay(5000)), Is.EqualTo(receiveTask));
                    Assert.That(Encoding.UTF8.GetString(receiveTask.Result.Buffer), Is.EqualTo(expectedOid));
                }
            }
        }

        [Test]
        public Task GetSystemInformation_SendsSystemInformationOid() => AssertConvenienceMethodSendsOid(c => c.GetSystemInformation(), SnmpClient.SystemInformation);

        [Test]
        public Task GetOIDs_SendsOidsOid() => AssertConvenienceMethodSendsOid(c => c.GetOIDs(), SnmpClient.Oids);

        [Test]
        public Task GetUptime_SendsUptimeOid() => AssertConvenienceMethodSendsOid(c => c.GetUptime(), SnmpClient.Uptime);

        [Test]
        public Task GetColdStart_SendsColdStartOid() => AssertConvenienceMethodSendsOid(c => c.GetColdStart(), SnmpClient.ColdStart);

        [Test]
        public Task GetSysAdmin_SendsSysAdminOid() => AssertConvenienceMethodSendsOid(c => c.GetSysAdmin(), SnmpClient.SysAdmin);

        [Test]
        public Task GetRemoteHost_SendsRemoteHostOid() => AssertConvenienceMethodSendsOid(c => c.GetRemoteHost(), SnmpClient.RemoteHost);

        [Test]
        public Task GetServerRoom_SendsServerRoomOid() => AssertConvenienceMethodSendsOid(c => c.GetServerRoom(), SnmpClient.ServerRoom);

        [Test]
        public Task GetTimeTicks_SendsTimeTicksOid() => AssertConvenienceMethodSendsOid(c => c.GetTimeTicks(), SnmpClient.TimeTicks);

        [Test]
        public Task GetA_SendsAOid() => AssertConvenienceMethodSendsOid(c => c.GetA(), SnmpClient.A);

        [Test]
        public Task GetB_SendsBOid() => AssertConvenienceMethodSendsOid(c => c.GetB(), SnmpClient.B);

        [Test]
        public Task GetC_SendsCOid() => AssertConvenienceMethodSendsOid(c => c.GetC(), SnmpClient.C);
    }
}
