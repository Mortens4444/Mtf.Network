using Mtf.Network.EventArg;
using NUnit.Framework;

namespace Mtf.Network.UnitTest.EventArg
{
    [TestFixture]
    public class MessageEventArgsTests
    {
        [Test]
        public void Constructor_SetsMessage()
        {
            var args = new MessageEventArgs("hello");

            Assert.That(args.Message, Is.EqualTo("hello"));
        }
    }
}
