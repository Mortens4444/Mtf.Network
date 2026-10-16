using Mtf.Cryptography.AsymmetricCiphers;
using Mtf.Cryptography.Interfaces;
using Mtf.Network.UnitTest.TestHelpers;
using NUnit.Framework;
using NUnit.Framework.Constraints;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Mtf.Network.UnitTest
{
    [TestFixture]
    public class ClientTests
    {
        private static Task GetReceiverTask(Client client)
        {
            return (Task)typeof(Client).GetField("receiverTask", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(client);
        }

        private static RSAParameters CreateKey()
        {
            using (var rsa = new RSACng(2048))
            {
                return rsa.ExportParameters(true);
            }
        }

        private static byte[] CreateKeyFrame(RSAParameters key)
        {
            using (var cipher = new RsaCipher(key))
            {
                return Encoding.UTF8.GetBytes(RsaCipher.RsaKeyHeader + Convert.ToBase64String(cipher.PublicKey) + "\n");
            }
        }

        [Test]
        public void KeyFrame_JoinedWithFollowingData_DeliversTheData()
        {
            var clientKey = CreateKey();
            using (var server = new FakeTcpServer())
            using (var client = new Client("127.0.0.1", server.Port, ciphers: new ICipher[] { new RsaCipher(clientKey) }))
            using (var toClient = new RsaCipher(clientKey))
            using (var received = new ManualResetEventSlim(false))
            {
                string text = null;
                client.DataArrived += (s, e) =>
                {
                    text = Encoding.UTF8.GetString(e.Data);
                    received.Set();
                };

                var connectTask = Task.Run(() => client.Connect());
                server.AcceptOne();
                Assert.That(server.ReceiveText(), Does.StartWith(RsaCipher.RsaKeyHeader).And.EndWith("\n"));

                server.Send(CreateKeyFrame(CreateKey()).Concat(toClient.Encrypt(Encoding.UTF8.GetBytes("hello"))).ToArray());

                Assert.That(connectTask.Wait(5000), Is.True);
                Assert.That(received.Wait(5000), Is.True);
                Assert.That(text, Is.EqualTo("hello"));
            }
        }

        [Test]
        public void KeyFrame_AfterOtherDataInTheSameRead_IsFound()
        {
            var clientKey = CreateKey();
            using (var server = new FakeTcpServer())
            using (var client = new Client("127.0.0.1", server.Port, ciphers: new ICipher[] { new RsaCipher(clientKey) }))
            using (var toClient = new RsaCipher(clientKey))
            using (var received = new ManualResetEventSlim(false))
            {
                string text = null;
                client.DataArrived += (s, e) =>
                {
                    text = Encoding.UTF8.GetString(e.Data);
                    received.Set();
                };

                var connectTask = Task.Run(() => client.Connect());
                server.AcceptOne();
                server.ReceiveText();

                server.Send(toClient.Encrypt(Encoding.UTF8.GetBytes("early")).Concat(CreateKeyFrame(CreateKey())).ToArray());

                Assert.That(connectTask.Wait(5000), Is.True);
                Assert.That(received.Wait(5000), Is.True);
                Assert.That(text, Is.EqualTo("early"));
            }
        }

        [Test]
        public void KeyFrame_WithHeaderSplitAfterOtherData_IsReassembled()
        {
            var clientKey = CreateKey();
            var serverKey = CreateKey();
            using (var server = new FakeTcpServer())
            using (var client = new Client("127.0.0.1", server.Port, ciphers: new ICipher[] { new RsaCipher(clientKey) }))
            using (var toClient = new RsaCipher(clientKey))
            using (var serverCipher = new RsaCipher(serverKey))
            using (var received = new ManualResetEventSlim(false))
            {
                string text = null;
                client.DataArrived += (s, e) =>
                {
                    text = Encoding.UTF8.GetString(e.Data);
                    received.Set();
                };

                var connectTask = Task.Run(() => client.Connect());
                server.AcceptOne();
                server.ReceiveText();

                var frame = CreateKeyFrame(serverKey);
                server.Send(toClient.Encrypt(Encoding.UTF8.GetBytes("early")).Concat(frame.Take(5)).ToArray());
                Thread.Sleep(100);
                server.Send(frame.Skip(5).ToArray());

                Assert.That(connectTask.Wait(5000), Is.True);
                Assert.That(received.Wait(5000), Is.True);
                Assert.That(text, Is.EqualTo("early"));
                Assert.That(client.Send("x"), Is.True);
                Assert.That(Encoding.UTF8.GetString(serverCipher.Decrypt(server.ReceiveBytes())), Is.EqualTo("x"));
            }
        }

        [Test]
        public void KeyFrame_AfterTheKeyExchange_UpdatesThePeerKey()
        {
            var clientKey = CreateKey();
            var newServerKey = CreateKey();
            using (var server = new FakeTcpServer())
            using (var client = new Client("127.0.0.1", server.Port, ciphers: new ICipher[] { new RsaCipher(clientKey) }))
            using (var toClient = new RsaCipher(clientKey))
            using (var serverCipher = new RsaCipher(newServerKey))
            using (var received = new ManualResetEventSlim(false))
            {
                var errorRaised = false;
                client.ErrorOccurred += (s, e) => errorRaised = true;
                client.DataArrived += (s, e) => received.Set();

                var connectTask = Task.Run(() => client.Connect());
                server.AcceptOne();
                server.ReceiveText();
                server.Send(CreateKeyFrame(CreateKey()));
                Assert.That(connectTask.Wait(5000), Is.True);

                server.Send(CreateKeyFrame(newServerKey));
                server.Send(toClient.Encrypt(Encoding.UTF8.GetBytes("after")));
                Assert.That(received.Wait(5000), Is.True);

                Assert.That(client.Send("x"), Is.True);
                Assert.That(Encoding.UTF8.GetString(serverCipher.Decrypt(server.ReceiveBytes())), Is.EqualTo("x"));
                Assert.That(errorRaised, Is.False);
            }
        }

        [Test]
        public void UndecryptableData_RaisesErrorOccurred_AndReceivingContinues()
        {
            var sharedKey = CreateKey();
            using (var server = new FakeTcpServer())
            using (var client = new Client("127.0.0.1", server.Port, ciphers: new ICipher[] { new RsaCipher(sharedKey) }) { ExchangeAsymmetricKeys = false })
            using (var toClient = new RsaCipher(sharedKey))
            using (var errorRaised = new ManualResetEventSlim(false))
            using (var received = new ManualResetEventSlim(false))
            {
                string text = null;
                client.ErrorOccurred += (s, e) => errorRaised.Set();
                client.DataArrived += (s, e) =>
                {
                    text = Encoding.UTF8.GetString(e.Data);
                    received.Set();
                };
                client.Connect();
                server.AcceptOne();

                server.Send("not encrypted");
                Assert.That(errorRaised.Wait(5000), Is.True);

                server.Send(toClient.Encrypt(Encoding.UTF8.GetBytes("still here")));
                Assert.That(received.Wait(5000), Is.True);
                Assert.That(text, Is.EqualTo("still here"));
            }
        }

        [Test]
        public void KeyFrame_SplitAcrossReads_IsReassembled()
        {
            var serverKey = CreateKey();
            using (var server = new FakeTcpServer())
            using (var client = new Client("127.0.0.1", server.Port, ciphers: new ICipher[] { new RsaCipher(CreateKey()) }))
            using (var serverCipher = new RsaCipher(serverKey))
            {
                var connectTask = Task.Run(() => client.Connect());
                server.AcceptOne();
                server.ReceiveText();

                var frame = CreateKeyFrame(serverKey);
                server.Send(frame.Take(20).ToArray());
                Thread.Sleep(100);
                server.Send(frame.Skip(20).ToArray());

                Assert.That(connectTask.Wait(5000), Is.True);
                Assert.That(client.Send("x"), Is.True);
                Assert.That(Encoding.UTF8.GetString(serverCipher.Decrypt(server.ReceiveBytes())), Is.EqualTo("x"));
            }
        }

        [Test]
        public void Connect_ThrowsTimeoutException_WhenServerSendsNoKey()
        {
            using (var server = new Server(ipAddress: System.Net.IPAddress.Loopback))
            {
                server.Start();
                using (var client = new Client(server, ciphers: new ICipher[] { new RsaCipher(CreateKey()) }))
                {
                    Assert.That(() => client.Connect(), Throws.TypeOf<TimeoutException>());
                }
                server.Stop();
            }
        }

        [Test]
        public void Connect_ThrowsIOException_WhenServerClosesDuringKeyExchange()
        {
            using (var server = new FakeTcpServer())
            using (var client = new Client("127.0.0.1", server.Port, ciphers: new ICipher[] { new RsaCipher(CreateKey()) }) { Timeout = 10000 })
            {
                var connectTask = Task.Run(() => client.Connect());
                server.AcceptOne();
                server.ReceiveText();

                server.Dispose();

                Assert.That(SpinWait.SpinUntil(() => connectTask.IsCompleted, 5000), Is.True);
                Assert.That(connectTask.Exception?.InnerException, Is.TypeOf<IOException>());
            }
        }

        [Test]
        public void Connect_WithoutKeyExchange_SendsNoKeyAndEncryptsWithOwnKey()
        {
            var sharedKey = CreateKey();
            using (var server = new FakeTcpServer())
            using (var client = new Client("127.0.0.1", server.Port, ciphers: new ICipher[] { new RsaCipher(sharedKey) }) { ExchangeAsymmetricKeys = false })
            using (var serverCipher = new RsaCipher(sharedKey))
            {
                client.Connect();
                server.AcceptOne();

                Assert.That(client.Send("x"), Is.True);

                Assert.That(Encoding.UTF8.GetString(serverCipher.Decrypt(server.ReceiveBytes())), Is.EqualTo("x"));
            }
        }

        [Test]
        public void Connect_AfterFailedKeyExchange_CanConnectAgain()
        {
            using (var silentServer = new FakeTcpServer())
            using (var server = new Server(ipAddress: System.Net.IPAddress.Loopback, ciphers: new ICipher[] { new RsaCipher(CreateKey()) }))
            {
                server.Start();
                using (var client = new Client("127.0.0.1", silentServer.Port, ciphers: new ICipher[] { new RsaCipher(CreateKey()) }) { Timeout = 500 })
                {
                    Assert.That(() => client.Connect(), Throws.TypeOf<TimeoutException>());

                    client.ListenerPortOfServer = server.ListenerPortOfServer;
                    client.Connect();

                    Assert.That(SpinWait.SpinUntil(() => server.ClientPublicKeys.Count == 1, 5000), Is.True);
                }
                server.Stop();
            }
        }

        [Test]
        public void Connect_AfterDisconnect_ReconnectsAndReceives()
        {
            using (var server = new Server(ipAddress: System.Net.IPAddress.Loopback))
            {
                server.Start();
                using (var client = new Client(server))
                using (var received = new ManualResetEventSlim(false))
                {
                    string text = null;
                    client.DataArrived += (s, e) =>
                    {
                        text = Encoding.UTF8.GetString(e.Data);
                        received.Set();
                    };
                    client.Connect();
                    client.Disconnect();
                    Assert.That(SpinWait.SpinUntil(() => server.ConnectedClients.IsEmpty, 5000), Is.True);

                    client.Connect();
                    Assert.That(SpinWait.SpinUntil(() => server.ConnectedClients.Count == 1, 5000), Is.True);
                    Assert.That(server.SendMessageToAllClients("again"), Is.True);

                    Assert.That(received.Wait(5000), Is.True);
                    Assert.That(text, Is.EqualTo("again"));
                }
                server.Stop();
            }
        }

        [Test]
        public void Connect_AfterDisconnect_ExchangesKeysAgain()
        {
            using (var server = new Server(ipAddress: System.Net.IPAddress.Loopback, ciphers: new ICipher[] { new RsaCipher(CreateKey()) }))
            using (var serverReceived = new ManualResetEventSlim(false))
            {
                string serverText = null;
                server.DataArrived += (s, e) =>
                {
                    serverText = Encoding.UTF8.GetString(e.Data);
                    serverReceived.Set();
                };
                server.Start();
                using (var client = new Client(server, ciphers: new ICipher[] { new RsaCipher(CreateKey()) }))
                using (var received = new ManualResetEventSlim(false))
                {
                    string text = null;
                    client.DataArrived += (s, e) =>
                    {
                        text = Encoding.UTF8.GetString(e.Data);
                        received.Set();
                    };
                    client.Connect();
                    client.Disconnect();
                    Assert.That(SpinWait.SpinUntil(() => server.ConnectedClients.IsEmpty, 5000), Is.True);

                    client.Connect();
                    Assert.That(SpinWait.SpinUntil(() => server.ClientPublicKeys.Count == 1, 5000), Is.True);
                    Assert.That(server.SendMessageToAllClients("again"), Is.True);
                    Assert.That(client.Send("back"), Is.True);

                    Assert.That(received.Wait(5000), Is.True);
                    Assert.That(serverReceived.Wait(5000), Is.True);
                    Assert.That(text, Is.EqualTo("again"));
                    Assert.That(serverText, Is.EqualTo("back"));
                }
                server.Stop();
            }
        }

        [Test]
        public void Receiver_Stops_WhenPeerClosesGracefully()
        {
            var server = new FakeTcpServer();
            using (var client = new Client("127.0.0.1", server.Port))
            {
                client.Connect();
                server.AcceptOne();

                server.Dispose();

                Assert.That(GetReceiverTask(client).Wait(5000), Is.True);
            }
        }

        [Test]
        public void DataStartingWithKeyHeader_IsDeliveredAsData_WhenNoKeyIsExpected()
        {
            using (var server = new FakeTcpServer())
            using (var client = new Client("127.0.0.1", server.Port))
            using (var received = new ManualResetEventSlim(false))
            {
                string text = null;
                client.DataArrived += (s, e) =>
                {
                    text = Encoding.UTF8.GetString(e.Data);
                    received.Set();
                };
                client.Connect();
                server.AcceptOne();

                server.Send("RSA key: is what the doc says");

                Assert.That(received.Wait(5000), Is.True);
                Assert.That(text, Is.EqualTo("RSA key: is what the doc says"));
            }
        }

        [Test]
        public void Dispose_ConnectedClient_DoesNotWaitForDisposeTimeout()
        {
            using (var server = new FakeTcpServer())
            {
                var client = new Client("127.0.0.1", server.Port);
                client.Connect();
                server.AcceptOne();

                var stopwatch = Stopwatch.StartNew();
                client.Dispose();

                Assert.That(stopwatch.ElapsedMilliseconds, Is.LessThan(Constants.DisposeTimeout));
                Assert.That(GetReceiverTask(client).IsCompleted, Is.True);
            }
        }

        [Test]
        public void Dispose_AfterDisconnect_ClosesSocket()
        {
            var server = new FakeTcpServer();
            var client = new Client("127.0.0.1", server.Port);
            client.Connect();
            server.AcceptOne();
            var socket = client.Socket;

            // The peer keeps the connection open while a Receive() is pending; Disconnect() must not block on it.
            var stopwatch = Stopwatch.StartNew();
            client.Disconnect();
            client.Dispose();
            server.Dispose();

            Assert.That(stopwatch.ElapsedMilliseconds, Is.LessThan(Constants.DisposeTimeout));
            Assert.That(() => socket.Available, Throws.TypeOf<ObjectDisposedException>());
        }
    }
}
