using Mtf.Network.EventArg;
using NUnit.Framework;
using System.Net.NetworkInformation;

namespace Mtf.Network.UnitTest.EventArg
{
    [TestFixture]
    public class PingReplyArrivedEventArgsTests
    {
        [Test]
        public void Constructor_WithNullPingReply_UsesUnknownStatusDefaults()
        {
            var args = new PingReplyArrivedEventArgs(null);

            Assert.That(args.Sender, Is.EqualTo(string.Empty));
            Assert.That(args.Success, Is.False);
            Assert.That(args.PingReply, Is.Null);
            Assert.That(args.ShowStatusMessages, Is.False);
            Assert.That(args.StatusMessage, Is.EqualTo(Network.Services.Ping.GetIPStatusDescription(IPStatus.Unknown)));
        }

        [Test]
        public void Constructor_WithNullPingReplyAndShowStatusMessagesTrue_SetsShowStatusMessages()
        {
            var args = new PingReplyArrivedEventArgs(null, true);

            Assert.That(args.ShowStatusMessages, Is.True);
        }

        [Test]
        public void ToString_ReturnsStatusMessage()
        {
            var args = new PingReplyArrivedEventArgs(null);

            Assert.That(args.ToString(), Is.EqualTo(args.StatusMessage));
        }
    }
}
