using Mtf.Network.Services;
using NUnit.Framework;
using System;
using System.Linq;

namespace Mtf.Network.UnitTest.Services
{
    [TestFixture]
    public class MagicPacketForgerTests
    {
        [Test]
        public void Forge_ThrowsArgumentNullException_WhenMacIsNull()
        {
            _ = Assert.Throws<ArgumentNullException>((TestDelegate)(() => MagicPacketForger.Forge(null)));
        }

        [Test]
        public void Forge_StartsWithSixFFBytes()
        {
            var mac = new byte[] { 0x01, 0x23, 0x45, 0x67, 0x89, 0xAB };

            var packet = MagicPacketForger.Forge(mac);

            Assert.That(packet.Take(6), Is.All.EqualTo((byte)255));
        }

        [Test]
        public void Forge_HasExpectedTotalLength()
        {
            var mac = new byte[] { 0x01, 0x23, 0x45, 0x67, 0x89, 0xAB };

            var packet = MagicPacketForger.Forge(mac);

            Assert.That(packet.Length, Is.EqualTo(6 + 16 * 6));
        }

        [Test]
        public void Forge_RepeatsMacAddressSixteenTimes()
        {
            var mac = new byte[] { 0x01, 0x23, 0x45, 0x67, 0x89, 0xAB };

            var packet = MagicPacketForger.Forge(mac);

            for (var repetition = 0; repetition < 16; repetition++)
            {
                var offset = 6 + repetition * 6;
                var segment = packet.Skip(offset).Take(6);
                Assert.That(segment, Is.EqualTo(mac));
            }
        }
    }
}
