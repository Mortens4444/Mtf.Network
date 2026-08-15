using Mtf.Network.UnitTest.TestHelpers;
using NUnit.Framework;

namespace Mtf.Network.UnitTest
{
    [TestFixture]
    public class TelnetClientTests
    {
        [Test]
        public void Constructor_UsesDefaultPort23_WhenNotSpecified()
        {
            using (var client = new TelnetClient("127.0.0.1"))
            {
                Assert.That(client.ListenerPortOfServer, Is.EqualTo(23));
            }
        }

        [Test]
        public void Connect_SendsAndReceivesDataOverTheInheritedClientPipeline()
        {
            using (var server = new FakeTcpServer())
            using (var client = new TelnetClient("127.0.0.1", server.Port))
            {
                client.Connect();
                server.AcceptOne();

                _ = client.Send("hello\r\n");
                Assert.That(server.ReceiveText(), Is.EqualTo("hello\r\n"));
            }
        }
    }
}
