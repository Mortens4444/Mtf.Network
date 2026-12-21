using Mtf.Cryptography.AsymmetricCiphers;
using Mtf.Cryptography.Interfaces;
using Mtf.Cryptography.SymmetricCiphers;
using Mtf.Network.EventArg;
using Mtf.Network.UnitTest.TestHelpers;
using NUnit.Framework;
using System;
using System.Collections.Generic;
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
    public class TlsTests
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

        private string rootDirectory;

        [SetUp]
        public void SetUp()
        {
            rootDirectory = Path.Combine(Path.GetTempPath(), "Mtf.Network.TlsTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(rootDirectory);
        }

        [TearDown]
        public void TearDown()
        {
            try
            {
                Directory.Delete(rootDirectory, true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        [TestCase(false, TestName = "Tls_MessagesAndSignedFilesBothWays")]
        [TestCase(true, TestName = "Tls_MessagesAndSignedFilesBothWays_WithCiphers")]
        public void MessagesAndSignedFilesTravelBothWaysOverTls(bool ciphers)
        {
            var key = CreateRsaParameters();
            var publicKey = new RSAParameters { Modulus = key.Modulus, Exponent = key.Exponent };
            var toServer = CreateFile("app.py", 100 * 1024, 1);
            var toClient = CreateFile("update.zip", 70 * 1024, 2);

            using (var certificate = TestCertificates.Server())
            using (var server = new Server(ipAddress: IPAddress.Loopback, ciphers: CreateCiphers(ciphers))
            {
                TlsCertificate = certificate,
                ReceivedFilesDirectory = Path.Combine(rootDirectory, "server"),
                TrustedFileSigners = new[] { publicKey },
                FileSigningKey = key
            })
            {
                var atServer = new Collector(server);
                server.DataArrived += (s, e) =>
                {
                    if (Encoding.UTF8.GetString(e.Data) == "hello")
                    {
                        _ = server.SendMessageToClient(e.Socket, "world");
                    }
                };
                server.Start();

                using (var client = new Client(server, ciphers: CreateCiphers(ciphers))
                {
                    UseTls = true,
                    TlsServerCertificateHash = server.TlsCertificateHash,
                    ReceivedFilesDirectory = Path.Combine(rootDirectory, "client"),
                    TrustedFileSigners = new[] { publicKey },
                    FileSigningKey = key
                })
                {
                    var atClient = new Collector(client);
                    client.Connect();
                    Assert.That(SpinWait.SpinUntil(() => server.ConnectedClients.Count == 1, Timeout), Is.True);

                    Assert.That(client.Send("hello"), Is.True);
                    Assert.That(atClient.WaitForText("world"), Is.True, atClient.Describe());

                    Assert.That(client.SendFiles(toServer), Is.True);
                    Assert.That(atServer.WaitForFiles(1), Is.True, atServer.Describe());
                    Assert.That(File.ReadAllBytes(atServer.Files[0].FilePath), Is.EqualTo(File.ReadAllBytes(toServer)));

                    Assert.That(server.SendFilesToAllClients(toClient), Is.True);
                    Assert.That(atClient.WaitForFiles(1), Is.True, atClient.Describe());
                    Assert.That(File.ReadAllBytes(atClient.Files[0].FilePath), Is.EqualTo(File.ReadAllBytes(toClient)));

                    Assert.That(atServer.Errors, Is.Empty);
                    Assert.That(atClient.Errors, Is.Empty);
                }
            }
        }

        [Test]
        public void ClientReconnectsOverTls()
        {
            using (var certificate = TestCertificates.Server())
            using (var server = new Server(ipAddress: IPAddress.Loopback) { TlsCertificate = certificate })
            {
                var atServer = new Collector(server);
                server.Start();
                using (var client = new Client(server) { UseTls = true, TlsServerCertificateHash = server.TlsCertificateHash })
                {
                    client.Connect();
                    Assert.That(client.Send("one"), Is.True);
                    Assert.That(atServer.WaitForText("one"), Is.True, atServer.Describe());

                    client.Disconnect();
                    client.Connect();
                    Assert.That(client.Send("two"), Is.True);
                    Assert.That(atServer.WaitForText("onetwo"), Is.True, atServer.Describe());
                }
            }
        }

        [Test]
        public void CertificateWithAnotherHashIsRejected()
        {
            using (var certificate = TestCertificates.Server())
            using (var other = TestCertificates.OtherServer())
            using (var server = new Server(ipAddress: IPAddress.Loopback) { TlsCertificate = certificate })
            {
                server.Start();
                using (var client = new Client(server) { UseTls = true, TlsServerCertificateHash = TlsHash(other) })
                {
                    Assert.Throws<AuthenticationException>(client.Connect);
                    Assert.That(client.Socket.Connected, Is.False);
                }
            }
        }

        [Test]
        public void UntrustedCertificateIsRejectedWithoutAPinnedHash()
        {
            using (var certificate = TestCertificates.Server())
            using (var server = new Server(ipAddress: IPAddress.Loopback) { TlsCertificate = certificate })
            {
                server.Start();
                using (var client = new Client(server) { UseTls = true })
                {
                    Assert.Throws<AuthenticationException>(client.Connect);
                }
            }
        }

        [Test]
        public void PinnedHashMayBeWrittenWithColonsAndLowerCase()
        {
            using (var certificate = TestCertificates.Server())
            using (var server = new Server(ipAddress: IPAddress.Loopback) { TlsCertificate = certificate })
            {
                server.Start();
                var hash = server.TlsCertificateHash.ToLowerInvariant();
                var withColons = String.Join(":", Enumerable.Range(0, hash.Length / 2).Select(i => hash.Substring(i * 2, 2)));
                using (var client = new Client(server) { UseTls = true, TlsServerCertificateHash = withColons })
                {
                    Assert.DoesNotThrow(client.Connect);
                }
            }
        }

        [Test]
        public void PlainClientGetsNothingThroughToATlsServer()
        {
            using (var certificate = TestCertificates.Server())
            using (var server = new Server(ipAddress: IPAddress.Loopback) { TlsCertificate = certificate })
            {
                var atServer = new Collector(server);
                server.Start();
                using (var client = new Client(server))
                {
                    client.Connect();
                    _ = client.Send("hello");

                    Assert.That(SpinWait.SpinUntil(() => atServer.Errors.Count > 0, Timeout), Is.True);
                    Assert.That(atServer.Text, Is.Empty);
                    Assert.That(server.ConnectedClients, Is.Empty);
                }
            }
        }

        private static string TlsHash(System.Security.Cryptography.X509Certificates.X509Certificate certificate)
        {
            return Mtf.Network.Services.TlsSupport.GetCertificateHash(certificate);
        }

        private static ICipher[] CreateCiphers(bool ciphers)
        {
            return ciphers ? new ICipher[] { new CaesarCipher(1), new RsaCipher(CreateRsaParameters()) } : Array.Empty<ICipher>();
        }

        private static RSAParameters CreateRsaParameters()
        {
            using (var rsa = new RSACryptoServiceProvider(2048))
            {
                rsa.PersistKeyInCsp = false;
                return rsa.ExportParameters(true);
            }
        }

        private string CreateFile(string name, int length, int seed)
        {
            var directory = Path.Combine(rootDirectory, "source");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, name);
            var data = new byte[length];
            new Random(seed).NextBytes(data);
            File.WriteAllBytes(path, data);
            return path;
        }

        /// <summary>
        /// Collects what a communicator receives.
        /// </summary>
        private sealed class Collector
        {
            private readonly object sync = new object();
            private readonly List<FileReceivedEventArgs> files = new List<FileReceivedEventArgs>();
            private readonly List<Exception> errors = new List<Exception>();
            private readonly MemoryStream data = new MemoryStream();

            public Collector(Communicator communicator)
            {
                communicator.FileReceived += (s, e) =>
                {
                    lock (sync)
                    {
                        files.Add(e);
                    }
                };
                communicator.DataArrived += (s, e) =>
                {
                    lock (sync)
                    {
                        data.Write(e.Data, 0, e.Data.Length);
                    }
                };
                communicator.ErrorOccurred += (s, e) =>
                {
                    lock (sync)
                    {
                        errors.Add(e.Exception);
                    }
                };
            }

            public IList<FileReceivedEventArgs> Files
            {
                get
                {
                    lock (sync)
                    {
                        return files.ToList();
                    }
                }
            }

            public IList<Exception> Errors
            {
                get
                {
                    lock (sync)
                    {
                        return errors.ToList();
                    }
                }
            }

            public string Text
            {
                get
                {
                    lock (sync)
                    {
                        return Encoding.UTF8.GetString(data.ToArray());
                    }
                }
            }

            public bool WaitForFiles(int count)
            {
                return SpinWait.SpinUntil(() => Files.Count >= count || Errors.Count > 0, Timeout) && Errors.Count == 0;
            }

            public bool WaitForText(string text)
            {
                return SpinWait.SpinUntil(() => Text == text, Timeout);
            }

            public string Describe()
            {
                return $"Files: {Files.Count}, text: '{Text}', errors: {String.Join(" | ", Errors.Select(e => e.GetType().Name + ": " + e.Message))}";
            }
        }
    }
}
