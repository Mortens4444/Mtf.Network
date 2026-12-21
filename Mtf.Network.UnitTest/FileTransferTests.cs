using Mtf.Cryptography.AsymmetricCiphers;
using Mtf.Cryptography.Interfaces;
using Mtf.Cryptography.SymmetricCiphers;
using Mtf.Network.EventArg;
using Mtf.Network.Services;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Mtf.Network.UnitTest
{
    [TestFixture]
    public class FileTransferTests
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

        private string rootDirectory;

        [SetUp]
        public void SetUp()
        {
            rootDirectory = Path.Combine(Path.GetTempPath(), "Mtf.Network.FileTransferTests", Guid.NewGuid().ToString("N"));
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

        [TestCase(1)]
        [TestCase(7)]
        [TestCase(4096)]
        [TestCase(Int32.MaxValue)]
        public void FramesAreFoundWhereverTheReadsSplitTheStream(int readLength)
        {
            var big = CreateContent(70000, 1);
            var third = Encoding.UTF8.GetBytes("third");
            var transfer = BuildTransfer(null, new[] { "big.bin", "empty.txt", "third.txt" }, new[] { big, Array.Empty<byte>(), third });
            var stream = Concat(Encoding.UTF8.GetBytes("hello"), transfer, Encoding.UTF8.GetBytes("bye"));

            var harness = new ReceiverHarness(Path.Combine(rootDirectory, "received"));
            for (var offset = 0; offset < stream.Length; offset += readLength)
            {
                harness.Process(Slice(stream, offset, (int)Math.Min(readLength, (long)stream.Length - offset)));
            }

            Assert.That(harness.Errors, Is.Empty);
            Assert.That(harness.Text, Is.EqualTo("hellobye"));
            Assert.That(harness.Receiver.IsIdle, Is.True);
            Assert.That(harness.Files.Select(f => f.FileName), Is.EqualTo(new[] { "big.bin", "empty.txt", "third.txt" }));
            Assert.That(File.ReadAllBytes(harness.Files[0].FilePath), Is.EqualTo(big));
            Assert.That(File.ReadAllBytes(harness.Files[1].FilePath), Is.Empty);
            Assert.That(File.ReadAllBytes(harness.Files[2].FilePath), Is.EqualTo(third));
            Assert.That(harness.Files.Select(f => f.IsLastFile), Is.EqualTo(new[] { false, false, true }));
        }

        [Test]
        public void BeginningOfMagicAtTheEndOfAReadIsHeldBackUntilFlushed()
        {
            var magicStart = Slice(FileTransferProtocol.Magic, 0, 3);
            var data = Concat(Encoding.UTF8.GetBytes("abc"), magicStart);
            var harness = new ReceiverHarness(Path.Combine(rootDirectory, "received"));

            harness.Process(data);
            Assert.That(harness.Receiver.HasUndecidedTail, Is.True);
            Assert.That(harness.DataPieces, Is.Empty);

            harness.Receiver.Flush();
            Assert.That(harness.DataPieces, Has.Count.EqualTo(1));
            Assert.That(harness.DataPieces[0], Is.EqualTo(data));
            Assert.That(harness.Receiver.IsIdle, Is.True);
        }

        [Test]
        public void HeldBackDataIsNotJoinedWithTheNextRead()
        {
            // Each read may have been encrypted on its own: joined, neither could be decrypted.
            var first = Concat(Encoding.UTF8.GetBytes("abc"), new byte[] { FileTransferProtocol.Magic[0] });
            var second = Encoding.UTF8.GetBytes("def");
            var harness = new ReceiverHarness(Path.Combine(rootDirectory, "received"));

            harness.Process(first);
            harness.Process(second);

            Assert.That(harness.DataPieces, Is.EqualTo(new[] { first, second }));
            Assert.That(harness.Receiver.IsIdle, Is.True);
        }

        [Test]
        public void HeldBackBeginningOfAFrameIsCompletedByTheNextRead()
        {
            var transfer = BuildTransfer(null, new[] { "a.txt" }, new[] { Encoding.UTF8.GetBytes("a") });
            var harness = new ReceiverHarness(Path.Combine(rootDirectory, "received"));

            harness.Process(Concat(Encoding.UTF8.GetBytes("abc"), Slice(transfer, 0, 3)));
            harness.Process(Slice(transfer, 3, transfer.Length - 3));

            Assert.That(harness.Errors, Is.Empty);
            Assert.That(harness.DataPieces, Is.EqualTo(new[] { Encoding.UTF8.GetBytes("abc") }));
            Assert.That(harness.Files, Has.Count.EqualTo(1));
        }

        [Test]
        public void HeaderAloneDoesNotAllocateTheAnnouncedBody()
        {
            var header = Concat(FileTransferProtocol.Magic, BitConverter.GetBytes(FileTransferProtocol.MaxBodyLength));
            var harness = new ReceiverHarness(Path.Combine(rootDirectory, "received"));

            harness.Process(Concat(header, new byte[10]));

            var body = (byte[])typeof(FileTransferReceiver).GetField("frameBody", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(harness.Receiver);
            Assert.That(body.Length, Is.LessThanOrEqualTo(128 * 1024));
        }

        [Test]
        public void TooManyFilesInProgressAreRejected()
        {
            var harness = new ReceiverHarness(Path.Combine(rootDirectory, "received"));
            var id = Guid.NewGuid();
            for (var i = 0; i <= FileTransferProtocol.MaxIncomingFiles; i++)
            {
                harness.Process(FileTransferProtocol.CreateStartFrame(id, i, FileTransferProtocol.MaxIncomingFiles + 1, 10, $"f{i}.txt", null, null));
            }

            Assert.That(harness.Errors, Has.Count.EqualTo(1));
            Assert.That(harness.Errors[0], Is.InstanceOf<InvalidDataException>());
            Assert.That(Directory.GetFiles(Path.Combine(rootDirectory, "received"), "*.part"), Has.Length.EqualTo(FileTransferProtocol.MaxIncomingFiles));
            harness.Receiver.Close(false);
        }

        [Test]
        public void MagicFollowedByAnInvalidLengthIsOrdinaryData()
        {
            var data = Concat(Encoding.UTF8.GetBytes("x"), FileTransferProtocol.Magic, new byte[] { 0, 0, 0, 0 }, Encoding.UTF8.GetBytes("y"));
            var harness = new ReceiverHarness(Path.Combine(rootDirectory, "received"));

            harness.Process(data);

            Assert.That(harness.Errors, Is.Empty);
            Assert.That(harness.Files, Is.Empty);
            Assert.That(harness.DataPieces.SelectMany(p => p), Is.EqualTo(data));
        }

        [Test]
        public void FramesAreDeliveredAsDataWhileReceivingFilesIsOff()
        {
            var transfer = BuildTransfer(null, new[] { "a.txt" }, new[] { Encoding.UTF8.GetBytes("a") });
            var harness = new ReceiverHarness(null);

            harness.Communicator.ProcessReceivedData(null, harness.Receiver, transfer);

            Assert.That(harness.Files, Is.Empty);
            Assert.That(harness.DataPieces.SelectMany(p => p), Is.EqualTo(transfer));
        }

        [Test]
        public void RsaEncryptedFramesAreSplitIntoBlocksTheCipherCanTake()
        {
            var rsaParameters = CreateRsaParameters();
            var content = CreateContent(1000, 2);
            var longName = new string('n', 300) + ".txt";
            var sender = new MultiCipherEncryptionHandler(new ICipher[] { new CaesarCipher(3), new RsaCipher(rsaParameters) });
            var transfer = BuildTransfer(sender, new[] { longName }, new[] { content });

            var harness = new ReceiverHarness(Path.Combine(rootDirectory, "received"), new CaesarCipher(3), new RsaCipher(rsaParameters));
            harness.Process(transfer);

            Assert.That(harness.Errors, Is.Empty);
            Assert.That(harness.Files, Has.Count.EqualTo(1));
            Assert.That(harness.Files[0].FileName, Is.EqualTo(longName));
            Assert.That(Path.GetFileName(harness.Files[0].FilePath).Length, Is.LessThanOrEqualTo(200));
            Assert.That(Path.GetExtension(harness.Files[0].FilePath), Is.EqualTo(".txt"));
            Assert.That(File.ReadAllBytes(harness.Files[0].FilePath), Is.EqualTo(content));
        }

        [Test]
        public void AbortedFileIsDeleted()
        {
            var directory = Path.Combine(rootDirectory, "received");
            var id = Guid.NewGuid();
            var stream = Concat(
                FileTransferProtocol.CreateStartFrame(id, 0, 1, 10, "a.txt", null, null),
                FileTransferProtocol.CreateFrame(FileFrameKind.Data, id, 0, new byte[5], 0, 5, null),
                FileTransferProtocol.CreateAbortFrame(id, 0, "disk error", null));
            var harness = new ReceiverHarness(directory);

            harness.Process(stream);

            Assert.That(harness.Files, Is.Empty);
            Assert.That(harness.Errors, Has.Count.EqualTo(1));
            Assert.That(harness.Errors[0].Message, Does.Contain("disk error"));
            Assert.That(Directory.GetFiles(directory), Is.Empty);
        }

        [Test]
        public void IncompleteFileIsDeletedWhenTheConnectionCloses()
        {
            var directory = Path.Combine(rootDirectory, "received");
            var id = Guid.NewGuid();
            var stream = Concat(
                FileTransferProtocol.CreateStartFrame(id, 0, 1, 10, "a.txt", null, null),
                FileTransferProtocol.CreateFrame(FileFrameKind.Data, id, 0, new byte[5], 0, 5, null));
            var harness = new ReceiverHarness(directory);

            harness.Process(stream);
            harness.Receiver.Close(true);

            Assert.That(harness.Files, Is.Empty);
            Assert.That(harness.Errors, Has.Count.EqualTo(1));
            Assert.That(Directory.GetFiles(directory), Is.Empty);
        }

        [Test]
        public void FileLongerThanAnnouncedIsRejected()
        {
            var directory = Path.Combine(rootDirectory, "received");
            var id = Guid.NewGuid();
            var stream = Concat(
                FileTransferProtocol.CreateStartFrame(id, 0, 1, 2, "a.txt", null, null),
                FileTransferProtocol.CreateFrame(FileFrameKind.Data, id, 0, new byte[5], 0, 5, null),
                FileTransferProtocol.CreateFrame(FileFrameKind.End, id, 0, Array.Empty<byte>(), 0, 0, null));
            var harness = new ReceiverHarness(directory);

            harness.Process(stream);

            Assert.That(harness.Files, Is.Empty);
            Assert.That(harness.Errors, Has.Count.EqualTo(1));
            Assert.That(Directory.GetFiles(directory), Is.Empty);
        }

        [Test]
        public void FilesSignedByATrustedKeyForThisChallengeAreAccepted()
        {
            var key = CreateRsaParameters();
            var content = CreateContent(70000, 10);
            var harness = new ReceiverHarness(Path.Combine(rootDirectory, "received"));
            harness.Communicator.TrustedFileSigners = new[] { PublicPart(CreateRsaParameters()), PublicPart(key) };
            var id = Guid.NewGuid();
            var nonce = harness.Receiver.IssueChallenge(id);

            harness.Process(BuildTransfer(null, id, key, nonce, new[] { "app.py", "empty.txt" }, new[] { content, Array.Empty<byte>() }));

            Assert.That(harness.Errors, Is.Empty);
            Assert.That(harness.Files.Select(f => f.FileName), Is.EqualTo(new[] { "app.py", "empty.txt" }));
            Assert.That(File.ReadAllBytes(harness.Files[0].FilePath), Is.EqualTo(content));
            Assert.That(Directory.GetFiles(Path.Combine(rootDirectory, "received"), "*.part"), Is.Empty);
        }

        [Test]
        public void UnsignedFilesAreRejectedWhenSignaturesAreRequired()
        {
            var directory = Path.Combine(rootDirectory, "received");
            var harness = new ReceiverHarness(directory);
            harness.Communicator.TrustedFileSigners = new[] { PublicPart(CreateRsaParameters()) };
            var id = Guid.NewGuid();
            var nonce = harness.Receiver.IssueChallenge(id);

            harness.Process(BuildTransfer(null, id, null, nonce, new[] { "app.py" }, new[] { CreateContent(100, 11) }));

            AssertRejected(harness, directory);
        }

        [Test]
        public void FilesSignedByAnUntrustedKeyAreRejected()
        {
            var directory = Path.Combine(rootDirectory, "received");
            var harness = new ReceiverHarness(directory);
            harness.Communicator.TrustedFileSigners = new[] { PublicPart(CreateRsaParameters()) };
            var id = Guid.NewGuid();
            var nonce = harness.Receiver.IssueChallenge(id);

            harness.Process(BuildTransfer(null, id, CreateRsaParameters(), nonce, new[] { "app.py" }, new[] { CreateContent(100, 12) }));

            AssertRejected(harness, directory);
        }

        [Test]
        public void RecordedTransferPlayedAgainIsRejected()
        {
            var key = CreateRsaParameters();
            var directory = Path.Combine(rootDirectory, "received");
            var harness = new ReceiverHarness(directory);
            harness.Communicator.TrustedFileSigners = new[] { PublicPart(key) };
            var id = Guid.NewGuid();
            var recorded = BuildTransfer(null, id, key, harness.Receiver.IssueChallenge(id), new[] { "app.py" }, new[] { CreateContent(100, 13) });
            harness.Process(recorded);
            Assert.That(harness.Files, Has.Count.EqualTo(1));

            // Again on the same connection, then on a new connection that has a new challenge for the same transfer.
            harness.Process(recorded);
            var newConnection = new ReceiverHarness(directory);
            newConnection.Communicator.TrustedFileSigners = new[] { PublicPart(key) };
            _ = newConnection.Receiver.IssueChallenge(id);
            newConnection.Process(recorded);

            Assert.That(harness.Files, Has.Count.EqualTo(1));
            Assert.That(harness.Errors, Has.Count.EqualTo(1).And.All.TypeOf<SecurityException>());
            Assert.That(newConnection.Files, Is.Empty);
            Assert.That(newConnection.Errors, Has.Count.EqualTo(1).And.All.TypeOf<SecurityException>());
            Assert.That(Directory.GetFiles(directory), Has.Length.EqualTo(1));
        }

        [Test]
        public void ChangedContentIsRejected()
        {
            var key = CreateRsaParameters();
            var directory = Path.Combine(rootDirectory, "received");
            var harness = new ReceiverHarness(directory);
            harness.Communicator.TrustedFileSigners = new[] { PublicPart(key) };
            var id = Guid.NewGuid();
            var nonce = harness.Receiver.IssueChallenge(id);
            var signed = BuildTransfer(null, id, key, nonce, new[] { "app.py" }, new[] { Encoding.UTF8.GetBytes("print('good')") });
            var changed = BuildTransfer(null, id, null, null, new[] { "app.py" }, new[] { Encoding.UTF8.GetBytes("print('evil')") });

            // What a man in the middle could do: keep the signed start and end frames, but put another data frame between them.
            var dataFrame = Slice(changed, FindSecondFrame(changed), FindThirdFrame(changed) - FindSecondFrame(changed));
            harness.Process(Concat(Slice(signed, 0, FindSecondFrame(signed)), dataFrame, Slice(signed, FindThirdFrame(signed), signed.Length - FindThirdFrame(signed))));

            AssertRejected(harness, directory);
        }

        [TestCase(false, TestName = "ClientSendsSignedFilesToServer_NoEncryption")]
        [TestCase(true, TestName = "ClientSendsSignedFilesToServer_CaesarAndRsa")]
        public void ClientSendsSignedFilesToServer(bool encrypt)
        {
            var key = CreateRsaParameters();
            var files = new[] { CreateFile("app.py", 100 * 1024, 14), CreateFile("readme.txt", 5, 15) };
            var serverDirectory = Path.Combine(rootDirectory, "server");

            using (var server = new Server(ipAddress: IPAddress.Loopback, ciphers: CreateCiphers(encrypt)) { ReceivedFilesDirectory = serverDirectory, TrustedFileSigners = new[] { PublicPart(key) } })
            {
                var received = new Collector(server);
                server.Start();

                // A client without the key: its files are rejected.
                using (var stranger = new Client(server, ciphers: CreateCiphers(encrypt)))
                {
                    stranger.Connect();
                    Assert.That(stranger.SendFiles(files), Is.True);
                    Assert.That(SpinWait.SpinUntil(() => received.Errors.Count >= files.Length, Timeout), Is.True, received.Describe());
                    Assert.That(received.Errors, Has.All.TypeOf<SecurityException>());
                }

                received.ClearErrors();
                using (var client = new Client(server, ciphers: CreateCiphers(encrypt)) { FileSigningKey = key })
                {
                    client.ErrorOccurred += (s, e) => received.AddError(e.Exception);
                    client.Connect();

                    Assert.That(client.SendFiles(files), Is.True);
                    Assert.That(received.WaitForFiles(files.Length), Is.True, received.Describe());
                    Assert.That(received.Errors, Is.Empty);
                }

                AssertReceived(received.Files, files, serverDirectory);
                Assert.That(Directory.GetFiles(serverDirectory), Has.Length.EqualTo(files.Length));
            }
        }

        [Test]
        public void ServerSendsSignedFilesToClient()
        {
            var key = CreateRsaParameters();
            var file = CreateFile("update.zip", 1000, 16);
            var clientDirectory = Path.Combine(rootDirectory, "client");

            using (var server = new Server(ipAddress: IPAddress.Loopback) { FileSigningKey = key })
            {
                server.Start();
                using (var client = new Client(server) { ReceivedFilesDirectory = clientDirectory, TrustedFileSigners = new[] { PublicPart(key) } })
                {
                    var received = new Collector(client);
                    server.ErrorOccurred += (s, e) => received.AddError(e.Exception);
                    client.Connect();
                    Assert.That(SpinWait.SpinUntil(() => server.ConnectedClients.Count == 1, Timeout), Is.True);

                    Assert.That(server.SendFilesToAllClients(file), Is.True);

                    Assert.That(received.WaitForFiles(1), Is.True, received.Describe());
                    Assert.That(File.ReadAllBytes(received.Files[0].FilePath), Is.EqualTo(File.ReadAllBytes(file)));
                }
            }
        }

        [Test]
        public void SigningFromAHandlerOfTheSameConnectionFailsInsteadOfHanging()
        {
            var file = CreateFile("a.txt", 1, 17);
            using (var server = new Server(ipAddress: IPAddress.Loopback) { ReceivedFilesDirectory = Path.Combine(rootDirectory, "server") })
            {
                server.Start();
                using (var client = new Client(server) { FileSigningKey = CreateRsaParameters() })
                using (var done = new ManualResetEventSlim(false))
                {
                    Exception error = null;
                    client.DataArrived += (s, e) =>
                    {
                        try
                        {
                            _ = client.SendFiles(file);
                        }
                        catch (InvalidOperationException ex)
                        {
                            error = ex;
                        }
                        done.Set();
                    };
                    client.Connect();
                    Assert.That(SpinWait.SpinUntil(() => server.ConnectedClients.Count == 1, Timeout), Is.True);

                    Assert.That(server.SendMessageToAllClients("go"), Is.True);

                    Assert.That(done.Wait(Timeout), Is.True);
                    Assert.That(error, Is.Not.Null);
                }
            }
        }

        [TestCase("a.txt", "a.txt")]
        [TestCase("../../evil.txt", "evil.txt")]
        [TestCase("..\\..\\evil.txt", "evil.txt")]
        [TestCase("C:\\Windows\\System32\\x.dll", "x.dll")]
        [TestCase("a:b.txt", "a_b.txt")]
        [TestCase("a?b*.txt", "a_b_.txt")]
        [TestCase("CON", "_CON")]
        [TestCase("nul.txt", "_nul.txt")]
        [TestCase("...", "file")]
        [TestCase("..", "file")]
        [TestCase("", "file")]
        [TestCase(null, "file")]
        [TestCase("name. . ", "name")]
        public void FileNamesFromThePeerAreMadeSafe(string fileName, string expected)
        {
            Assert.That(FileTransferReceiver.ToSafeFileName(fileName), Is.EqualTo(expected));
        }

        [TestCase(false, TestName = "ClientSendsFilesToServer_NoEncryption")]
        [TestCase(true, TestName = "ClientSendsFilesToServer_CaesarAndRsa")]
        public void ClientSendsFilesToServer(bool encrypt)
        {
            var files = new[] { CreateFile("big.bin", 100 * 1024, 3), CreateFile("empty.txt", 0, 4), CreateFile("small.txt", 10, 5) };
            var serverDirectory = Path.Combine(rootDirectory, "server");

            using (var server = new Server(ipAddress: IPAddress.Loopback, ciphers: CreateCiphers(encrypt)) { ReceivedFilesDirectory = serverDirectory })
            {
                var received = new Collector(server);
                server.Start();

                using (var client = new Client(server, ciphers: CreateCiphers(encrypt)))
                {
                    client.ErrorOccurred += (s, e) => received.AddError(e.Exception);
                    client.Connect();

                    Assert.That(client.Send("before"), Is.True);
                    Assert.That(client.SendFiles(files), Is.True);
                    Assert.That(client.Send("after"), Is.True);

                    Assert.That(received.WaitForFiles(files.Length), Is.True, received.Describe());
                    Assert.That(received.WaitForText("beforeafter"), Is.True, received.Describe());
                    Assert.That(received.Errors, Is.Empty);
                }

                AssertReceived(received.Files, files, serverDirectory);
            }
        }

        [TestCase(false, TestName = "ServerSendsFilesToClient_NoEncryption")]
        [TestCase(true, TestName = "ServerSendsFilesToClient_CaesarAndRsa")]
        public void ServerSendsFilesToClient(bool encrypt)
        {
            var file = CreateFile("data.bin", 70 * 1024, 6);
            var other = CreateFile("other.txt", 3, 7);
            var clientDirectory = Path.Combine(rootDirectory, "client");

            using (var server = new Server(ipAddress: IPAddress.Loopback, ciphers: CreateCiphers(encrypt)))
            {
                server.Start();
                using (var client = new Client(server, ciphers: CreateCiphers(encrypt)) { ReceivedFilesDirectory = clientDirectory })
                {
                    var received = new Collector(client);
                    server.ErrorOccurred += (s, e) => received.AddError(e.Exception);
                    client.Connect();
                    Assert.That(SpinWait.SpinUntil(() => server.ConnectedClients.Count == 1, Timeout), Is.True);

                    // The same file twice: the second copy must not overwrite the first.
                    Assert.That(server.SendFilesToAllClients(file, other, file), Is.True);
                    Assert.That(server.SendMessageToAllClients("done"), Is.True);

                    Assert.That(received.WaitForFiles(3), Is.True, received.Describe());
                    Assert.That(received.WaitForText("done"), Is.True, received.Describe());

                    Assert.That(received.Errors, Is.Empty);
                    var paths = received.Files.Select(f => Path.GetFileName(f.FilePath)).ToList();
                    Assert.That(paths, Is.EqualTo(new[] { "data.bin", "other.txt", "data (1).bin" }));
                    foreach (var receivedFile in received.Files)
                    {
                        Assert.That(Path.GetDirectoryName(receivedFile.FilePath), Is.EqualTo(clientDirectory));
                        Assert.That(File.ReadAllBytes(receivedFile.FilePath), Is.EqualTo(File.ReadAllBytes(receivedFile.FileName == "data.bin" ? file : other)));
                    }
                }
            }
        }

        [Test]
        public void SendFilesChecksEveryFileBeforeSendingAnything()
        {
            var existing = CreateFile("a.txt", 1, 8);
            var communicator = new Communicator(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp, 0);

            Assert.Throws<FileNotFoundException>(() => communicator.SendFiles(existing, Path.Combine(rootDirectory, "missing.txt")));
        }

        private static void AssertRejected(ReceiverHarness harness, string directory)
        {
            Assert.That(harness.Files, Is.Empty);
            Assert.That(harness.Errors, Has.Count.EqualTo(1));
            Assert.That(harness.Errors[0], Is.TypeOf<SecurityException>());
            Assert.That(Directory.Exists(directory) ? Directory.GetFiles(directory) : Array.Empty<string>(), Is.Empty);
        }

        private static int FindSecondFrame(byte[] transfer)
        {
            return FindFrame(transfer, 1);
        }

        private static int FindThirdFrame(byte[] transfer)
        {
            return FindFrame(transfer, 2);
        }

        /// <summary>
        /// Returns where the frame with the given zero-based position starts in a series of frames.
        /// </summary>
        private static int FindFrame(byte[] transfer, int position)
        {
            var offset = 0;
            for (var i = 0; i < position; i++)
            {
                offset += FileTransferProtocol.HeaderLength + FileTransferProtocol.ReadInt32(transfer, offset + FileTransferProtocol.Magic.Length);
            }
            return offset;
        }

        private static void AssertReceived(IList<FileReceivedEventArgs> received, string[] sentFiles, string directory)
        {
            Assert.That(received.Select(f => f.FileName), Is.EqualTo(sentFiles.Select(Path.GetFileName)));
            Assert.That(received.Select(f => f.FileIndex), Is.EqualTo(Enumerable.Range(0, sentFiles.Length)));
            Assert.That(received.Select(f => f.FileCount).Distinct(), Is.EqualTo(new[] { sentFiles.Length }));
            Assert.That(received.Select(f => f.TransferId).Distinct().Count(), Is.EqualTo(1));
            for (var i = 0; i < sentFiles.Length; i++)
            {
                Assert.That(received[i].FilePath, Is.EqualTo(Path.Combine(directory, Path.GetFileName(sentFiles[i]))));
                Assert.That(File.ReadAllBytes(received[i].FilePath), Is.EqualTo(File.ReadAllBytes(sentFiles[i])));
                Assert.That(received[i].Length, Is.EqualTo(new FileInfo(sentFiles[i]).Length));
            }
        }

        private static ICipher[] CreateCiphers(bool encrypt)
        {
            return encrypt ? new ICipher[] { new CaesarCipher(1), new RsaCipher(CreateRsaParameters()) } : Array.Empty<ICipher>();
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
            File.WriteAllBytes(path, CreateContent(length, seed));
            return path;
        }

        private static byte[] CreateContent(int length, int seed)
        {
            var data = new byte[length];
            new Random(seed).NextBytes(data);
            return data;
        }

        private static byte[] BuildTransfer(MultiCipherEncryptionHandler encryptionHandler, string[] names, byte[][] contents)
        {
            return BuildTransfer(encryptionHandler, Guid.NewGuid(), null, null, names, contents);
        }

        /// <summary>
        /// Builds the frames SendFiles sends; signed with <paramref name="signingKey"/> and <paramref name="nonce"/> unless it is null.
        /// </summary>
        private static byte[] BuildTransfer(MultiCipherEncryptionHandler encryptionHandler, Guid id, RSAParameters? signingKey, byte[] nonce, string[] names, byte[][] contents)
        {
            using (var stream = new MemoryStream())
            {
                for (var i = 0; i < names.Length; i++)
                {
                    byte[] startSignature = null;
                    byte[] endSignature = null;
                    if (signingKey.HasValue)
                    {
                        startSignature = FileTransferProtocol.Sign(signingKey.Value, FileTransferProtocol.GetStartSignedData(nonce, id, i, names.Length, contents[i].Length, names[i]));
                        using (var sha256 = SHA256.Create())
                        {
                            var hash = sha256.ComputeHash(contents[i]);
                            endSignature = FileTransferProtocol.Sign(signingKey.Value, FileTransferProtocol.GetEndSignedData(nonce, id, i, names.Length, contents[i].Length, names[i], hash));
                        }
                    }

                    Write(stream, FileTransferProtocol.CreateStartFrame(id, i, names.Length, contents[i].Length, names[i], startSignature, encryptionHandler));
                    for (var offset = 0; offset < contents[i].Length; offset += FileTransferProtocol.ChunkSize)
                    {
                        var count = Math.Min(FileTransferProtocol.ChunkSize, contents[i].Length - offset);
                        Write(stream, FileTransferProtocol.CreateFrame(FileFrameKind.Data, id, i, contents[i], offset, count, encryptionHandler));
                    }
                    Write(stream, FileTransferProtocol.CreateEndFrame(id, i, endSignature, encryptionHandler));
                }
                return stream.ToArray();
            }
        }

        private static RSAParameters PublicPart(RSAParameters key)
        {
            return new RSAParameters { Modulus = key.Modulus, Exponent = key.Exponent };
        }

        private static void Write(Stream stream, byte[] data)
        {
            stream.Write(data, 0, data.Length);
        }

        private static byte[] Concat(params byte[][] parts)
        {
            return parts.SelectMany(p => p).ToArray();
        }

        private static byte[] Slice(byte[] data, int offset, int count)
        {
            var result = new byte[count];
            Buffer.BlockCopy(data, offset, result, 0, count);
            return result;
        }

        /// <summary>
        /// Drives a <see cref="FileTransferReceiver"/> without a connection.
        /// </summary>
        private sealed class ReceiverHarness
        {
            public ReceiverHarness(string directory, params ICipher[] ciphers)
            {
                Communicator = new Communicator(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp, 0, ciphers)
                {
                    ReceivedFilesDirectory = directory
                };
                Communicator.DataArrived += (s, e) => DataPieces.Add(e.Data);
                Communicator.FileReceived += (s, e) => Files.Add(e);
                Communicator.ErrorOccurred += (s, e) => Errors.Add(e.Exception);
                Receiver = new FileTransferReceiver(Communicator, null);
            }

            public Communicator Communicator { get; }

            public FileTransferReceiver Receiver { get; }

            public List<byte[]> DataPieces { get; } = new List<byte[]>();

            public List<FileReceivedEventArgs> Files { get; } = new List<FileReceivedEventArgs>();

            public List<Exception> Errors { get; } = new List<Exception>();

            public string Text => Encoding.UTF8.GetString(DataPieces.SelectMany(p => p).ToArray());

            public void Process(byte[] data)
            {
                Receiver.Process(data);
            }
        }

        /// <summary>
        /// Collects what a communicator receives over a real connection.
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
                communicator.ErrorOccurred += (s, e) => AddError(e.Exception);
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

            public void ClearErrors()
            {
                lock (sync)
                {
                    errors.Clear();
                }
            }

            public void AddError(Exception exception)
            {
                lock (sync)
                {
                    errors.Add(exception);
                }
            }

            public bool WaitForFiles(int count)
            {
                return SpinWait.SpinUntil(() => Files.Count >= count || Errors.Count > 0, Timeout) && Errors.Count == 0;
            }

            public bool WaitForText(string text)
            {
                return SpinWait.SpinUntil(() => GetText() == text, Timeout);
            }

            public string Describe()
            {
                return $"Files: {Files.Count}, text: '{GetText()}', errors: {String.Join(" | ", Errors.Select(e => e.Message))}";
            }

            private string GetText()
            {
                lock (sync)
                {
                    return Encoding.UTF8.GetString(data.ToArray());
                }
            }
        }
    }
}
