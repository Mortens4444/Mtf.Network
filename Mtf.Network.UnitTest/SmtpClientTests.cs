using Mtf.Network.Enums;
using Mtf.Network.UnitTest.TestHelpers;
using NUnit.Framework;
using System;
using System.Threading;

namespace Mtf.Network.UnitTest
{
    [TestFixture]
    public class SmtpClientTests
    {
        private FakeTcpServer server;
        private SmtpClient client;

        [SetUp]
        public void SetUp()
        {
            server = new FakeTcpServer();
            client = new SmtpClient("127.0.0.1", server.Port);
            client.Connect();
            server.AcceptOne();
        }

        [TearDown]
        public void TearDown()
        {
            client.Dispose();
            server.Dispose();
        }

        [Test]
        public void Constructor_UsesDefaultPort25_WhenNotSpecified()
        {
            using (var defaultClient = new SmtpClient("127.0.0.1"))
            {
                Assert.That(defaultClient.ListenerPortOfServer, Is.EqualTo(25));
            }
        }

        [Test]
        public void Helo_SendsHeloCommand()
        {
            client.Helo("client.example.com");
            Assert.That(server.ReceiveText(), Is.EqualTo("HELO client.example.com\r\n"));
        }

        [Test]
        public void Ehlo_SendsEhloCommand()
        {
            client.Ehlo("client.example.com");
            Assert.That(server.ReceiveText(), Is.EqualTo("EHLO client.example.com\r\n"));
        }

        [Test]
        public void Data_SendsDataCommand()
        {
            client.Data();
            Assert.That(server.ReceiveText(), Is.EqualTo("DATA\r\n"));
        }

        [Test]
        public void Reset_SendsRsetCommand()
        {
            client.Reset();
            Assert.That(server.ReceiveText(), Is.EqualTo("RSET\r\n"));
        }

        [Test]
        public void StartTls_SendsStartTlsCommand()
        {
            client.StartTls();
            Assert.That(server.ReceiveText(), Is.EqualTo("STARTTLS\r\n"));
        }

        [Test]
        public void NoOperation_SendsNoopCommand()
        {
            client.NoOperation();
            Assert.That(server.ReceiveText(), Is.EqualTo("NOOP\r\n"));
        }

        [Test]
        public void Turn_SendsTurnCommand()
        {
            client.Turn();
            Assert.That(server.ReceiveText(), Is.EqualTo("TURN\r\n"));
        }

        [Test]
        public void Expanse_SendsExpnCommand()
        {
            client.Expanse("list1");
            Assert.That(server.ReceiveText(), Is.EqualTo("EXPN list1\r\n"));
        }

        [Test]
        public void MailFrom_SendsMailFromCommand()
        {
            client.MailFrom("a@b.com");
            Assert.That(server.ReceiveText(), Is.EqualTo("MAIL FROM: <a@b.com>\r\n"));
        }

        [Test]
        public void MailFrom_WithMessageSize_SendsSizeParameter()
        {
            client.MailFrom("a@b.com", 1024);
            Assert.That(server.ReceiveText(), Is.EqualTo("MAIL FROM: <a@b.com> SIZE=1024\r\n"));
        }

        [Test]
        public void Verify_SendsVrfyCommand()
        {
            client.Verify("a@b.com");
            Assert.That(server.ReceiveText(), Is.EqualTo("VRFY a@b.com\r\n"));
        }

        [Test]
        public void SendFrom_SendsSendFromCommand()
        {
            client.SendFrom("a@b.com");
            Assert.That(server.ReceiveText(), Is.EqualTo("SEND FROM: <a@b.com>\r\n"));
        }

        [Test]
        public void SendOrMailFrom_SendsSomlFromCommand()
        {
            client.SendOrMailFrom("a@b.com");
            Assert.That(server.ReceiveText(), Is.EqualTo("SOML FROM: <a@b.com>\r\n"));
        }

        [Test]
        public void SamlFrom_SendsSamlFromCommand()
        {
            client.SamlFrom("a@b.com");
            Assert.That(server.ReceiveText(), Is.EqualTo("SAML FROM: <a@b.com>\r\n"));
        }

        [Test]
        public void Quit_SendsQuitCommand()
        {
            client.Quit();
            Assert.That(server.ReceiveText(), Is.EqualTo("QUIT\r\n"));
        }

        [Test]
        public void Authenticate_Plain_SendsBase64EncodedCredentials()
        {
            client.Authenticate(SmtpAuthenticationMechanism.Plain, "alice", "secret");
            Assert.That(server.ReceiveText(), Is.EqualTo("AUTH PLAIN YWxpY2UAYWxpY2UAc2VjcmV0\r\n"));
        }

        [Test]
        public void Authenticate_Login_AnswersEachChallengeWithOneCredential()
        {
            client.Authenticate(SmtpAuthenticationMechanism.Login, "alice", "secret");
            Assert.That(server.ReceiveText(), Is.EqualTo("AUTH LOGIN\r\n"));

            server.Send("334 VXNlcm5hbWU6\r\n");
            Assert.That(server.ReceiveText(), Is.EqualTo("YWxpY2U=\r\n"));

            server.Send("334 UGFzc3dvcmQ6\r\n");
            Assert.That(server.ReceiveText(), Is.EqualTo("c2VjcmV0\r\n"));
        }

        [Test]
        public void Authenticate_Login_IgnoresTheReplyToAnEarlierCommand()
        {
            client.Ehlo("client.example.com");
            client.Authenticate(SmtpAuthenticationMechanism.Login, "alice", "secret");
            var sent = server.ReceiveText();
            while (!sent.EndsWith("AUTH LOGIN\r\n", StringComparison.Ordinal))
            {
                sent += server.ReceiveText();
            }
            Assert.That(sent, Is.EqualTo("EHLO client.example.com\r\nAUTH LOGIN\r\n"));

            // The multi-line EHLO reply arrives together with the AUTH LOGIN challenge.
            server.Send("250-mail.example.com\r\n250 AUTH LOGIN PLAIN\r\n334 VXNlcm5hbWU6\r\n");
            Assert.That(server.ReceiveText(), Is.EqualTo("YWxpY2U=\r\n"));

            server.Send("334 UGFzc3dvcmQ6\r\n");
            Assert.That(server.ReceiveText(), Is.EqualTo("c2VjcmV0\r\n"));
        }

        [Test]
        public void Authenticate_Login_HandlesAChallengeSplitAcrossReads()
        {
            client.Authenticate(SmtpAuthenticationMechanism.Login, "alice", "secret");
            Assert.That(server.ReceiveText(), Is.EqualTo("AUTH LOGIN\r\n"));

            server.Send("334 VXNl");
            Thread.Sleep(100);
            server.Send("cm5hbWU6\r\n");

            Assert.That(server.ReceiveText(), Is.EqualTo("YWxpY2U=\r\n"));
        }

        [Test]
        public void Authenticate_Login_SendsNoCredentials_WhenServerRejectsAuthLogin()
        {
            using (var replyProcessed = new ManualResetEventSlim(false))
            {
                // Handlers run in subscription order, so this one runs after the client's own handler.
                client.DataArrived += (s, e) => replyProcessed.Set();

                client.Authenticate(SmtpAuthenticationMechanism.Login, "alice", "secret");
                Assert.That(server.ReceiveText(), Is.EqualTo("AUTH LOGIN\r\n"));

                server.Send("504 Unrecognized authentication type\r\n");
                Assert.That(replyProcessed.Wait(5000), Is.True);
                client.NoOperation();

                Assert.That(server.ReceiveText(), Is.EqualTo("NOOP\r\n"));
            }
        }

        [Test]
        public void Authenticate_CramMd5_SendsAuthCommandOnly()
        {
            client.Authenticate(SmtpAuthenticationMechanism.CramMd5, "alice", "secret");
            Assert.That(server.ReceiveText(), Is.EqualTo("AUTH CRAM-MD5\r\n"));
        }

        [Test]
        public void Authenticate_DigestMd5_SendsAuthCommandOnly()
        {
            client.Authenticate(SmtpAuthenticationMechanism.DigestMd5, "alice", "secret");
            Assert.That(server.ReceiveText(), Is.EqualTo("AUTH DIGEST-MD5\r\n"));
        }

        [Test]
        public void Authenticate_XoAuth2_SendsTokenCommand()
        {
            client.Authenticate(SmtpAuthenticationMechanism.XoAuth2, "alice", "token123");
            Assert.That(server.ReceiveText(), Is.EqualTo("AUTH XOAUTH2 token123\r\n"));
        }

        [Test]
        public void Authenticate_UnsupportedMechanism_ThrowsArgumentException()
        {
            _ = Assert.Throws<ArgumentException>((TestDelegate)(() => client.Authenticate((SmtpAuthenticationMechanism)999, "alice", "secret")));
        }

        [Test]
        public void Dispose_SendsQuitCommand()
        {
            client.Dispose();
            Assert.That(server.ReceiveText(), Is.EqualTo("QUIT\r\n"));
        }
    }
}
