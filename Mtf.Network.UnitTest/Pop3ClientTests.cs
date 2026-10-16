using Mtf.Network.UnitTest.TestHelpers;
using NUnit.Framework;

namespace Mtf.Network.UnitTest
{
    [TestFixture]
    public class Pop3ClientTests
    {
        private FakeTcpServer server;
        private Pop3Client client;

        [SetUp]
        public void SetUp()
        {
            server = new FakeTcpServer();
            client = new Pop3Client("127.0.0.1", server.Port);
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
        public void Constructor_UsesDefaultPort110_WhenNotSpecified()
        {
            using (var defaultClient = new Pop3Client("127.0.0.1"))
            {
                Assert.That(defaultClient.ListenerPortOfServer, Is.EqualTo(110));
            }
        }

        [Test]
        public void User_SendsUserCommand()
        {
            client.User("alice");
            Assert.That(server.ReceiveText(), Is.EqualTo("USER alice\r\n"));
        }

        [Test]
        public void Pass_SendsPassCommand()
        {
            client.Pass("secret");
            Assert.That(server.ReceiveText(), Is.EqualTo("PASS secret\r\n"));
        }

        [Test]
        public void List_WithoutMessage_SendsBareListCommand()
        {
            client.List();
            Assert.That(server.ReceiveText(), Is.EqualTo("LIST\r\n"));
        }

        [Test]
        public void List_WithMessage_SendsListCommandWithArgument()
        {
            client.List("1");
            Assert.That(server.ReceiveText(), Is.EqualTo("LIST 1\r\n"));
        }

        [Test]
        public void Retrieve_SendsRetrCommand()
        {
            client.Retrieve("1");
            Assert.That(server.ReceiveText(), Is.EqualTo("RETR 1\r\n"));
        }

        [Test]
        public void Delete_SendsDeleCommand()
        {
            client.Delete("1");
            Assert.That(server.ReceiveText(), Is.EqualTo("DELE 1\r\n"));
        }

        [Test]
        public void Apop_SendsApopCommand()
        {
            client.Apop("alice", "digest123");
            Assert.That(server.ReceiveText(), Is.EqualTo("APOP alice digest123\r\n"));
        }

        [Test]
        public void Uidl_WithoutMessage_SendsBareUidlCommand()
        {
            client.Uidl();
            Assert.That(server.ReceiveText(), Is.EqualTo("UIDL\r\n"));
        }

        [Test]
        public void Uidl_WithMessage_SendsUidlCommandWithArgument()
        {
            client.Uidl("1");
            Assert.That(server.ReceiveText(), Is.EqualTo("UIDL 1\r\n"));
        }

        [Test]
        public void Top_SendsTopCommand()
        {
            client.Top("1", 5);
            Assert.That(server.ReceiveText(), Is.EqualTo("TOP 1 5\r\n"));
        }

        [Test]
        public void GetStatus_SendsStatCommand()
        {
            client.GetStatus();
            Assert.That(server.ReceiveText(), Is.EqualTo("STAT\r\n"));
        }

        [Test]
        public void Reset_SendsRsetCommand()
        {
            client.Reset();
            Assert.That(server.ReceiveText(), Is.EqualTo("RSET\r\n"));
        }

        [Test]
        public void NoOperation_SendsNoopCommand()
        {
            client.NoOperation();
            Assert.That(server.ReceiveText(), Is.EqualTo("NOOP\r\n"));
        }

        [Test]
        public void Quit_SendsQuitCommand()
        {
            client.Quit();
            Assert.That(server.ReceiveText(), Is.EqualTo("QUIT\r\n"));
        }
    }
}
