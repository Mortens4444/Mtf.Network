using Mtf.Cryptography.AsymmetricCiphers;
using Mtf.Cryptography.SymmetricCiphers;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Mtf.Network.UnitTest
{
    /// <summary>
    /// Connections that end, break or misbehave: neither side may crash, hang or keep a dead connection.
    /// </summary>
    [TestFixture]
    public class ConnectionRobustnessTests
    {
        private const int Timeout = 10000;

        private static RSAParameters CreateKey()
        {
            using (var rsa = new RSACng(2048))
            {
                return rsa.ExportParameters(true);
            }
        }

        private static ushort GetFreePort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = (ushort)((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        [Test]
        public void LongUpload_DoesNotOverflowTheServersStack()
        {
            // Data that is already waiting completes a read at once. A read callback that started the next read itself
            // ran on the same stack every time, and a long upload overflowed it (and killed the process).
            const long total = 40L * 1024 * 1024;
            long received = 0;
            using (var server = new Server(ipAddress: IPAddress.Loopback))
            {
                server.DataArrived += (s, e) =>
                {
                    _ = Interlocked.Add(ref received, e.Data.Length);
                    Thread.SpinWait(200);
                };
                server.Start();

                using (var client = new TcpClient())
                {
                    client.Connect(IPAddress.Loopback, server.ListenerPortOfServer);
                    var chunk = new byte[64 * 1024];
                    var stream = client.GetStream();
                    for (long sent = 0; sent < total; sent += chunk.Length)
                    {
                        stream.Write(chunk, 0, chunk.Length);
                    }

                    Assert.That(SpinWait.SpinUntil(() => Interlocked.Read(ref received) >= total, 60000), Is.True, $"Received {Interlocked.Read(ref received)} of {total} bytes.");
                }
            }
        }

        [Test]
        public void Client_ConnectsAfterAFailedConnect()
        {
            var port = GetFreePort();
            using (var client = new Client("127.0.0.1", port))
            {
                Assert.That(() => client.Connect(), Throws.Exception);

                using (var server = new Server(ipAddress: IPAddress.Loopback, listenerPort: port))
                {
                    var arrived = new ManualResetEventSlim(false);
                    server.DataArrived += (s, e) => arrived.Set();
                    server.Start();

                    client.Connect();
                    Assert.That(client.Send("hello"), Is.True);
                    Assert.That(arrived.Wait(Timeout), Is.True);
                }
            }
        }

        [Test]
        public void Client_ReconnectsAfterTheServerClosedTheConnection()
        {
            var port = GetFreePort();
            using (var client = new Client("127.0.0.1", port))
            {
                using (var server = new Server(ipAddress: IPAddress.Loopback, listenerPort: port))
                {
                    server.Start();
                    client.Connect();
                    Assert.That(SpinWait.SpinUntil(() => server.ConnectedClients.Count == 1, Timeout), Is.True);
                }

                // The server closed the connection gracefully: Socket.Connected stays true, the client must still notice.
                Assert.That(SpinWait.SpinUntil(() => !client.IsConnected, Timeout), Is.True);

                using (var server = new Server(ipAddress: IPAddress.Loopback, listenerPort: port))
                {
                    var arrived = new ManualResetEventSlim(false);
                    server.DataArrived += (s, e) => arrived.Set();
                    server.Start();

                    client.Connect();
                    Assert.That(client.Send("again"), Is.True);
                    Assert.That(arrived.Wait(Timeout), Is.True);
                }
            }
        }

        [Test]
        public void BroadcastTheCipherCannotEncrypt_KeepsTheClients()
        {
            var key = CreateKey();
            using (var server = new Server(ipAddress: IPAddress.Loopback, ciphers: new RsaCipher(key)))
            {
                server.Start();
                using (var client = new Client(server, ciphers: new RsaCipher(key)))
                {
                    var received = new List<string>();
                    var arrived = new ManualResetEventSlim(false);
                    client.DataArrived += (s, e) =>
                    {
                        received.Add(Encoding.UTF8.GetString(e.Data));
                        arrived.Set();
                    };
                    client.Connect();
                    Assert.That(SpinWait.SpinUntil(() => server.ConnectedClients.Count == 1, Timeout), Is.True);

                    // Too long for one RSA block: the cipher throws, but the connection is fine.
                    Assert.That(server.SendMessageToAllClients(new string('x', 1000)), Is.False);
                    Assert.That(server.ConnectedClients, Has.Count.EqualTo(1));

                    Assert.That(server.SendMessageToAllClients("short"), Is.True);
                    Assert.That(arrived.Wait(Timeout), Is.True);
                    Assert.That(received, Is.EqualTo(new[] { "short" }));
                }
            }
        }

        [Test]
        public void ClientThatDoesNotRead_IsDisconnectedAfterClientSendTimeout()
        {
            using (var server = new Server(ipAddress: IPAddress.Loopback) { ClientSendTimeout = 1000 })
            {
                server.Start();
                using (var stuck = new TcpClient())
                {
                    stuck.ReceiveBufferSize = 4096;
                    stuck.Connect(IPAddress.Loopback, server.ListenerPortOfServer);
                    Assert.That(SpinWait.SpinUntil(() => server.ConnectedClients.Count == 1, Timeout), Is.True);

                    // Windows takes the whole of one send into its buffers, whatever its size: the second one blocks.
                    var data = new byte[16 * 1024 * 1024];
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    var sent = server.SendBytesToAllClients(data) & server.SendBytesToAllClients(data) & server.SendBytesToAllClients(data);

                    Assert.That(sent, Is.False);
                    Assert.That(clock.ElapsedMilliseconds, Is.LessThan(Timeout));
                    Assert.That(server.ConnectedClients, Is.Empty);
                }
            }
        }

        [Test]
        public void ExceptionOfADataArrivedHandler_DoesNotDisconnectTheClient()
        {
            using (var server = new Server(ipAddress: IPAddress.Loopback))
            {
                var messages = new List<string>();
                var errors = new List<Exception>();
                var second = new ManualResetEventSlim(false);
                server.ErrorOccurred += (s, e) => errors.Add(e.Exception);
                server.DataArrived += (s, e) =>
                {
                    var text = Encoding.UTF8.GetString(e.Data);
                    messages.Add(text);
                    if (text == "first")
                    {
                        throw new InvalidOperationException("handler failed");
                    }
                    second.Set();
                };
                server.Start();

                using (var client = new Client(server))
                {
                    client.Connect();
                    Assert.That(client.Send("first"), Is.True);
                    Assert.That(SpinWait.SpinUntil(() => errors.Count > 0, Timeout), Is.True);
                    Assert.That(client.Send("second"), Is.True);

                    Assert.That(second.Wait(Timeout), Is.True);
                    Assert.That(server.ConnectedClients, Has.Count.EqualTo(1));
                    Assert.That(errors.Single().Message, Is.EqualTo("handler failed"));
                }
            }
        }

        [Test]
        public void SendAsyncWithLineBreak_SendsOneLineBreak()
        {
            using (var server = new Server(ipAddress: IPAddress.Loopback))
            {
                server.Start();
                using (var client = new Client(server))
                {
                    var text = new StringBuilder();
                    client.DataArrived += (s, e) =>
                    {
                        lock (text)
                        {
                            _ = text.Append(Encoding.UTF8.GetString(e.Data));
                        }
                    };
                    client.Connect();
                    Assert.That(SpinWait.SpinUntil(() => server.ConnectedClients.Count == 1, Timeout), Is.True);

                    Assert.That(server.SendAsync(server.ConnectedClients.Keys.Single(), "hi", true).Result, Is.True);
                    Assert.That(server.SendAsync(server.ConnectedClients.Keys.Single(), "end", false).Result, Is.True);

                    Assert.That(SpinWait.SpinUntil(() => { lock (text) { return text.ToString().EndsWith("end", StringComparison.Ordinal); } }, Timeout), Is.True);
                    Assert.That(text.ToString(), Is.EqualTo("hi" + Environment.NewLine + "end"));
                }
            }
        }

        [Test]
        public void KeyFrameSplitAcrossReads_IsReassembledByTheServer()
        {
            var serverKey = CreateKey();
            var clientKey = CreateKey();
            using (var server = new Server(ipAddress: IPAddress.Loopback, ciphers: new RsaCipher(serverKey)))
            using (var clientCipher = new RsaCipher(clientKey))
            {
                var errors = new List<Exception>();
                server.ErrorOccurred += (s, e) => errors.Add(e.Exception);
                server.Start();

                using (var client = new TcpClient())
                {
                    client.NoDelay = true;
                    client.Connect(IPAddress.Loopback, server.ListenerPortOfServer);
                    var frame = Encoding.UTF8.GetBytes(RsaCipher.RsaKeyHeader + Convert.ToBase64String(clientCipher.PublicKey) + "\n");
                    var stream = client.GetStream();
                    var half = frame.Length / 2;
                    stream.Write(frame, 0, half);
                    Thread.Sleep(200);
                    stream.Write(frame, half, frame.Length - half);

                    Assert.That(SpinWait.SpinUntil(() => server.ClientPublicKeys.Count == 1, Timeout), Is.True, String.Join(" | ", errors.Select(e => e.Message)));
                    Assert.That(server.ClientPublicKeys.Values.Single().Modulus, Is.EqualTo(clientKey.Modulus));
                    Assert.That(server.ConnectedClients, Has.Count.EqualTo(1));
                }
            }
        }

        [Test]
        public void Files_WithAesBeforeRsa_Arrive()
        {
            var rsaKey = CreateKey();
            var aesKey = new byte[32];
            var aesIv = new byte[16];
            new Random(1).NextBytes(aesKey);
            new Random(2).NextBytes(aesIv);
            var directory = Path.Combine(Path.GetTempPath(), "Mtf.Network.RobustnessTests", Guid.NewGuid().ToString("N"));
            var source = Path.Combine(directory, "source.bin");
            Directory.CreateDirectory(directory);
            var content = new byte[200 * 1024];
            new Random(3).NextBytes(content);
            File.WriteAllBytes(source, content);
            try
            {
                using (var serverAes = new AesCipher(aesKey, aesIv))
                using (var clientAes = new AesCipher(aesKey, aesIv))
                using (var server = new Server(ipAddress: IPAddress.Loopback, ciphers: new Mtf.Cryptography.Interfaces.ICipher[] { serverAes, new RsaCipher(rsaKey) })
                {
                    ReceivedFilesDirectory = Path.Combine(directory, "received")
                })
                {
                    var files = new List<string>();
                    var errors = new List<Exception>();
                    server.FileReceived += (s, e) => files.Add(e.FilePath);
                    server.ErrorOccurred += (s, e) => errors.Add(e.Exception);
                    server.Start();

                    using (var client = new Client(server, ciphers: new Mtf.Cryptography.Interfaces.ICipher[] { clientAes, new RsaCipher(rsaKey) }))
                    {
                        client.Connect();
                        Assert.That(client.SendFiles(source), Is.True);

                        Assert.That(SpinWait.SpinUntil(() => files.Count == 1 || errors.Count > 0, Timeout), Is.True);
                        Assert.That(errors, Is.Empty, String.Join(" | ", errors.Select(e => e.Message)));
                        Assert.That(File.ReadAllBytes(files[0]), Is.EqualTo(content));
                    }
                }
            }
            finally
            {
                try
                {
                    Directory.Delete(directory, true);
                }
                catch (IOException)
                {
                }
            }
        }

        [Test]
        public void VideoCaptureClient_StartsAfterAFailedStart()
        {
            var port = GetFreePort();
            using (var videoClient = new VideoCaptureClient("127.0.0.1", port))
            {
                Assert.That(() => videoClient.Start(2000), Throws.Exception);

                var listener = new TcpListener(IPAddress.Loopback, port);
                listener.Start();
                try
                {
                    Assert.That(() => videoClient.Start(2000), Throws.Nothing);
                    Assert.That(SpinWait.SpinUntil(() => listener.Pending(), Timeout), Is.True, "The second Start() did not connect.");
                }
                finally
                {
                    listener.Stop();
                }
            }
        }
    }
}
