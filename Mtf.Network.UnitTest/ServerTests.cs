using Mtf.Cryptography.AsymmetricCiphers;
using Mtf.Cryptography.Interfaces;
using NUnit.Framework;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Mtf.Network.UnitTest
{
    [TestFixture]
    public class ServerTests
    {
        private static RSAParameters CreateKey()
        {
            using (var rsa = new RSACng(2048))
            {
                return rsa.ExportParameters(true);
            }
        }

        [Test]
        public void Stop_BeforeStart_DoesNotThrow()
        {
            using (var server = new Server())
            {
                Assert.DoesNotThrow((TestDelegate)(() => server.Stop()));
            }
        }

        [Test]
        public void Equals_ComparesByListenerPort()
        {
            // Equals only compares ListenerPortOfServer, which the constructor already sets - no
            // need to actually bind a socket (and no exposure to ephemeral-port allocation races).
            using (var server1 = new Server(listenerPort: 11111))
            using (var server2 = new Server(listenerPort: 22222))
            using (var server3 = new Server(listenerPort: 11111))
            {
                Assert.That(server1.Equals(server2), Is.False);
                Assert.That(server1.Equals(server3), Is.True);
                Assert.That(server1.Equals(server1), Is.True);
                Assert.That(server1.Equals("not a server"), Is.False);
            }
        }

        [Test]
        public void GetHashCode_DoesNotThrow()
        {
            using (var server = new Server())
            {
                Assert.DoesNotThrow((TestDelegate)(() => server.GetHashCode()));
            }
        }

        [Test]
        public void SendMessageToClient_SendsToSpecificSocket()
        {
            // Server.ListenerPortOfServer resolves to the real bound port only after Start(), so the
            // client (which captures it via the Client(Server) constructor overload) must be created
            // after that, not before.
            using (var server = new Server(ipAddress: IPAddress.Loopback))
            {
                server.Start();
                using (var client = new Client(server))
                using (var received = new ManualResetEventSlim(false))
                {
                    byte[] receivedData = null;
                    client.DataArrived += (s, e) =>
                    {
                        receivedData = e.Data;
                        received.Set();
                    };

                    client.Connect();

                    SpinWait.SpinUntil(() => server.ConnectedClients.Count > 0, 5000);
                    var clientSocket = new System.Collections.Generic.List<Socket>(server.ConnectedClients.Keys)[0];

                    var result = server.SendMessageToClient(clientSocket, "hello");

                    Assert.That(result, Is.True);
                    Assert.That(received.Wait(5000), Is.True);
                    Assert.That(Encoding.UTF8.GetString(receivedData), Is.EqualTo("hello"));
                }
                server.Stop();
            }
        }

        [Test]
        public void SendBytesInChunksToAllClients_SplitsDataAcrossMultipleSends()
        {
            using (var server = new Server(ipAddress: IPAddress.Loopback))
            {
                server.Start();
                using (var client = new Client(server))
                {
                    // Each chunk is sent with appendNewLine, as a separate Send() call from the next
                    // chunk's; TCP does not preserve those call boundaries on the wire, so accumulate by
                    // total byte count instead of by DataArrived firing count (which is nondeterministic).
                    var accumulated = new System.Collections.Generic.List<byte>();
                    const string expectedOnWire = "01234567\r\n89ABCDEF\r\n";
                    using (var allReceived = new ManualResetEventSlim(false))
                    {
                        client.DataArrived += (s, e) =>
                        {
                            lock (accumulated)
                            {
                                accumulated.AddRange(e.Data);
                                if (accumulated.Count >= expectedOnWire.Length)
                                {
                                    allReceived.Set();
                                }
                            }
                        };

                        client.Connect();
                        SpinWait.SpinUntil(() => server.ConnectedClients.Count > 0, 5000);

                        // SendBufferSize is large (Constants.MaxBufferSize by default via SetBufferSize),
                        // so force a small buffer to guarantee the data splits into multiple chunks.
                        server.Socket.SendBufferSize = 8;
                        var data = Encoding.UTF8.GetBytes("0123456789ABCDEF");

                        var result = server.SendBytesInChunksToAllClients(data);

                        Assert.That(result, Is.True);
                        Assert.That(allReceived.Wait(5000), Is.True);
                    }

                    Assert.That(Encoding.UTF8.GetString(accumulated.ToArray()), Is.EqualTo(expectedOnWire));
                }
                server.Stop();
            }
        }

        [Test]
        public void SendBytesInChunksToAllClients_ReturnsFalse_WhenDataIsNull()
        {
            using (var server = new Server())
            {
                Assert.That(server.SendBytesInChunksToAllClients(null), Is.False);
            }
        }

        [Test]
        public void SendBytesInChunksToAllClients_WithHeaderAndData_SendsBothPayloads()
        {
            using (var server = new Server(ipAddress: IPAddress.Loopback))
            {
                server.Start();
                using (var client = new Client(server))
                {
                    var accumulated = new System.Collections.Generic.List<byte>();
                    const string expectedOnWire = "HDR\r\nBODY\r\n";
                    using (var allReceived = new ManualResetEventSlim(false))
                    {
                        client.DataArrived += (s, e) =>
                        {
                            lock (accumulated)
                            {
                                accumulated.AddRange(e.Data);
                                if (accumulated.Count >= expectedOnWire.Length)
                                {
                                    allReceived.Set();
                                }
                            }
                        };

                        client.Connect();
                        SpinWait.SpinUntil(() => server.ConnectedClients.Count > 0, 5000);

                        var header = Encoding.UTF8.GetBytes("HDR");
                        var data = Encoding.UTF8.GetBytes("BODY");

                        server.SendBytesInChunksToAllClients(header, data);

                        Assert.That(allReceived.Wait(5000), Is.True);
                    }

                    Assert.That(Encoding.UTF8.GetString(accumulated.ToArray()), Is.EqualTo(expectedOnWire));
                }
                server.Stop();
            }
        }

        [Test]
        public void ServerReadCallback_ClientDisconnectsGracefully_RemovesFromConnectedClients()
        {
            using (var server = new Server(ipAddress: IPAddress.Loopback))
            {
                server.Start();
                using (var client = new Client(server))
                {
                    client.Connect();
                    SpinWait.SpinUntil(() => server.ConnectedClients.Count > 0, 5000);

                    client.Disconnect();

                    Assert.That(SpinWait.SpinUntil(() => server.ConnectedClients.Count == 0, 5000), Is.True);
                }
                server.Stop();
            }
        }

        [Test]
        public void ClientDisconnect_RemovesClientPublicKey()
        {
            using (var server = new Server(ipAddress: IPAddress.Loopback, ciphers: new ICipher[] { new RsaCipher(CreateKey()) }))
            {
                server.Start();
                using (var client = new Client(server, ciphers: new ICipher[] { new RsaCipher(CreateKey()) }))
                {
                    client.Connect();
                    Assert.That(SpinWait.SpinUntil(() => server.ClientPublicKeys.Count == 1, 5000), Is.True);

                    client.Dispose();

                    Assert.That(SpinWait.SpinUntil(() => server.ConnectedClients.IsEmpty && server.ClientPublicKeys.IsEmpty, 5000), Is.True);
                }
                server.Stop();
            }
        }

        [Test]
        public void ClientPublicKey_IsAnsweredOnlyToTheSendingClient()
        {
            var key = CreateKey();
            using (var server = new Server(ipAddress: IPAddress.Loopback, ciphers: new ICipher[] { new RsaCipher(key) }))
            {
                server.Start();
                using (var bystander = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
                {
                    bystander.Connect(IPAddress.Loopback, server.ListenerPortOfServer);
                    Assert.That(SpinWait.SpinUntil(() => server.ConnectedClients.Count == 1, 5000), Is.True);

                    using (var client = new Client(server, ciphers: new ICipher[] { new RsaCipher(key) }))
                    {
                        client.Connect();
                        Assert.That(SpinWait.SpinUntil(() => server.ClientPublicKeys.Count == 1, 5000), Is.True);

                        Assert.That(bystander.Poll(500000, SelectMode.SelectRead), Is.False);
                    }
                }
                server.Stop();
            }
        }

        [Test]
        public void SendMessageToClient_EncryptsWithThatClientsPublicKey()
        {
            using (var server = new Server(ipAddress: IPAddress.Loopback, ciphers: new ICipher[] { new RsaCipher(CreateKey()) }))
            {
                server.Start();
                using (var client1 = new Client(server, ciphers: new ICipher[] { new RsaCipher(CreateKey()) }))
                using (var client2 = new Client(server, ciphers: new ICipher[] { new RsaCipher(CreateKey()) }))
                using (var received1 = new ManualResetEventSlim(false))
                using (var received2 = new ManualResetEventSlim(false))
                {
                    string text1 = null;
                    string text2 = null;
                    client1.DataArrived += (s, e) =>
                    {
                        text1 = Encoding.UTF8.GetString(e.Data);
                        received1.Set();
                    };
                    client2.DataArrived += (s, e) =>
                    {
                        text2 = Encoding.UTF8.GetString(e.Data);
                        received2.Set();
                    };

                    client1.Connect();
                    client2.Connect();
                    Assert.That(SpinWait.SpinUntil(() => server.ClientPublicKeys.Count == 2, 5000), Is.True);

                    var socket1 = server.ConnectedClients.Keys.First(s => ((IPEndPoint)s.RemoteEndPoint).Port == client1.ListenerPortOfClient);
                    var socket2 = server.ConnectedClients.Keys.First(s => ((IPEndPoint)s.RemoteEndPoint).Port == client2.ListenerPortOfClient);
                    Assert.That(server.SendMessageToClient(socket1, "to-c1"), Is.True);
                    Assert.That(server.SendMessageToClient(socket2, "to-c2"), Is.True);

                    Assert.That(received1.Wait(5000), Is.True);
                    Assert.That(received2.Wait(5000), Is.True);
                    Assert.That(text1, Is.EqualTo("to-c1"));
                    Assert.That(text2, Is.EqualTo("to-c2"));
                }
                server.Stop();
            }
        }

        [Test]
        public void KeyExchange_WithPkcs1Padding_ExchangesDataBothWays()
        {
            using (var server = new Server(ipAddress: IPAddress.Loopback, ciphers: new ICipher[] { new RsaCipher(CreateKey(), useOaepPadding: false) }))
            using (var serverReceived = new ManualResetEventSlim(false))
            {
                string serverText = null;
                server.DataArrived += (s, e) =>
                {
                    serverText = Encoding.UTF8.GetString(e.Data);
                    server.SendMessageToClient(e.Socket, "pong");
                    serverReceived.Set();
                };
                server.Start();
                using (var client = new Client(server, ciphers: new ICipher[] { new RsaCipher(CreateKey(), useOaepPadding: false) }))
                using (var clientReceived = new ManualResetEventSlim(false))
                {
                    string clientText = null;
                    client.DataArrived += (s, e) =>
                    {
                        clientText = Encoding.UTF8.GetString(e.Data);
                        clientReceived.Set();
                    };

                    client.Connect();
                    Assert.That(client.Send("ping"), Is.True);

                    Assert.That(serverReceived.Wait(5000), Is.True);
                    Assert.That(clientReceived.Wait(5000), Is.True);
                    Assert.That(serverText, Is.EqualTo("ping"));
                    Assert.That(clientText, Is.EqualTo("pong"));
                }
                server.Stop();
            }
        }
    }
}
