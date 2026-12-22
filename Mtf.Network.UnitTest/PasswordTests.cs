using Mtf.Cryptography.AsymmetricCiphers;
using Mtf.Cryptography.Interfaces;
using Mtf.Cryptography.SymmetricCiphers;
using Mtf.Network.Services;
using Mtf.Network.UnitTest.TestHelpers;
using NUnit.Framework;
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Mtf.Network.UnitTest
{
    [TestFixture]
    public class PasswordTests
    {
        private const string Password = "correct horse battery staple";

        private static ICipher[] CreateCiphers(bool ciphers)
        {
            if (!ciphers)
            {
                return Array.Empty<ICipher>();
            }

            using (var rsa = new RSACryptoServiceProvider(2048))
            {
                rsa.PersistKeyInCsp = false;
                return new ICipher[] { new CaesarCipher(1), new RsaCipher(rsa.ExportParameters(true)) };
            }
        }

        /// <summary>
        /// Connects, sends "ping" and returns what the server answered ("pong").
        /// </summary>
        private static string PingPong(Server server, Client client)
        {
            server.DataArrived += (s, e) =>
            {
                if (Encoding.UTF8.GetString(e.Data) == "ping")
                {
                    _ = server.SendMessageToClient(e.Socket, "pong");
                }
            };

            using (var arrived = new ManualResetEventSlim(false))
            {
                string answer = null;
                client.DataArrived += (s, e) =>
                {
                    answer = Encoding.UTF8.GetString(e.Data);
                    arrived.Set();
                };

                client.Connect();
                Assert.That(SpinWait.SpinUntil(() => server.ConnectedClients.Count == 1, 5000), Is.True);
                Assert.That(client.Send("ping"), Is.True);
                Assert.That(arrived.Wait(5000), Is.True);
                return answer;
            }
        }

        [TestCase(false, TestName = "Password_ClientThatKnowsIt_IsConnected")]
        [TestCase(true, TestName = "Password_ClientThatKnowsIt_IsConnected_WithCiphers")]
        public void ClientThatKnowsThePassword_IsConnected(bool ciphers)
        {
            using (var server = new Server(ipAddress: IPAddress.Loopback, ciphers: CreateCiphers(ciphers)) { Password = Password })
            {
                server.Start();
                using (var client = new Client(server, ciphers: CreateCiphers(ciphers)) { Password = Password })
                {
                    Assert.That(PingPong(server, client), Is.EqualTo("pong"));
                }
            }
        }

        [Test]
        public void PasswordAndTls_Together()
        {
            using (var certificate = TestCertificates.Server())
            using (var server = new Server(ipAddress: IPAddress.Loopback) { Password = Password, TlsCertificate = certificate })
            {
                server.Start();
                using (var client = new Client(server) { Password = Password, UseTls = true, TlsServerCertificateHash = server.TlsCertificateHash })
                {
                    Assert.That(PingPong(server, client), Is.EqualTo("pong"));
                }
            }
        }

        [Test]
        public void WrongPassword_IsRejectedAndReported()
        {
            var errors = new ConcurrentQueue<Exception>();
            using (var server = new Server(ipAddress: IPAddress.Loopback) { Password = Password })
            {
                server.ErrorOccurred += (s, e) => errors.Enqueue(e.Exception);
                server.Start();
                using (var client = new Client(server) { Password = "wrong password" })
                {
                    _ = Assert.Throws<AuthenticationException>(() => client.Connect());
                    Assert.That(client.IsConnected, Is.False);
                }

                Assert.That(server.ConnectedClients, Is.Empty);
                Assert.That(SpinWait.SpinUntil(() => errors.Any(e => e is AuthenticationException), 5000), Is.True);
            }
        }

        [Test]
        public void ClientWithoutPassword_IsNeverConnected()
        {
            using (var server = new Server(ipAddress: IPAddress.Loopback) { Password = Password, AuthenticationTimeout = 500 })
            {
                var dataArrived = false;
                server.DataArrived += (s, e) => dataArrived = true;
                server.Start();
                using (var client = new Client(server))
                {
                    client.Connect();
                    _ = client.Send("hello\n");

                    Thread.Sleep(1500);

                    Assert.That(server.ConnectedClients, Is.Empty);
                    Assert.That(dataArrived, Is.False);
                }
            }
        }

        [Test]
        public void ClientWithPassword_RejectsServerWithoutOne()
        {
            using (var server = new Server(ipAddress: IPAddress.Loopback))
            {
                server.Start();
                using (var client = new Client(server) { Password = Password })
                {
                    // The server sends nothing, so the client waits for a challenge in vain.
                    _ = Assert.Catch<Exception>(() => client.Connect());
                    Assert.That(client.IsConnected, Is.False);
                }
            }
        }

        [Test]
        public void Response_ProvesOnlyTheRightPassword()
        {
            var authentication = new PasswordAuthentication(Password);
            var nonce = PasswordAuthentication.CreateNonce();
            var challenge = Encoding.ASCII.GetString(authentication.CreateChallenge(nonce)).TrimEnd('\n');

            var right = Encoding.ASCII.GetString(PasswordAuthentication.CreateResponse(Password, challenge)).TrimEnd('\n');
            var wrong = Encoding.ASCII.GetString(PasswordAuthentication.CreateResponse("wrong", challenge)).TrimEnd('\n');

            Assert.Multiple(() =>
            {
                Assert.That(authentication.Verify(nonce, right), Is.True);
                Assert.That(authentication.Verify(nonce, wrong), Is.False);
                Assert.That(authentication.Verify(PasswordAuthentication.CreateNonce(), right), Is.False, "An answer to another challenge must not pass.");
                Assert.That(authentication.Verify(nonce, "garbage"), Is.False);
                Assert.That(right, Does.Not.Contain(Password));
            });
        }

        [Test]
        public void Challenge_WithTooManyIterations_IsRefusedByTheClient()
        {
            var challenge = $"MTF-AUTH-CHALLENGE {Convert.ToBase64String(new byte[16])} {PasswordAuthentication.MaxIterations + 1} {Convert.ToBase64String(new byte[32])}";

            _ = Assert.Throws<InvalidDataException>(() => PasswordAuthentication.CreateResponse(Password, challenge));
        }
    }
}
