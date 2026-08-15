using Mtf.Network.Services;
using NUnit.Framework;

namespace Mtf.Network.UnitTest.Services
{
    [TestFixture]
    public class WakeOnLanTests
    {
        [Test]
        public void SendMagicPacket_WithNullMacAddress_ReturnsWithoutThrowing()
        {
            Assert.DoesNotThrow((TestDelegate)(() => WakeOnLan.SendMagicPacket(null)));
        }

        [Test]
        public void SendMagicPacket_WithWhitespaceMacAddress_ReturnsWithoutThrowing()
        {
            Assert.DoesNotThrow((TestDelegate)(() => WakeOnLan.SendMagicPacket("   ")));
        }

        [Test]
        public void SendMagicPacket_WithValidMacAddress_DoesNotThrow()
        {
            Assert.DoesNotThrow((TestDelegate)(() => WakeOnLan.SendMagicPacket("01-23-45-67-89-AB")));
        }
    }
}
