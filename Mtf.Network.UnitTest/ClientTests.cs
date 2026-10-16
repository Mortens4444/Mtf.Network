using Mtf.Network.UnitTest.TestHelpers;
using NUnit.Framework;
using System.Reflection;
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
    }
}
