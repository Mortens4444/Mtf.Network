using Mtf.Network.Models;
using NUnit.Framework;
using System;
using System.Linq;

namespace Mtf.Network.UnitTest.Models
{
    [TestFixture]
    public class SnmpPacketTests
    {
        [Test]
        public void Constructor_ThrowsArgumentNullException_WhenCommunityIsNull()
        {
            _ = Assert.Throws<ArgumentNullException>((TestDelegate)(() => new SnmpPacket(null, "1.3.6.1.2.1.1.1.0", SnmpMethod.Get)));
        }

        [Test]
        public void Constructor_ThrowsArgumentNullException_WhenOidStringIsNull()
        {
            _ = Assert.Throws<ArgumentNullException>((TestDelegate)(() => new SnmpPacket("public", null, SnmpMethod.Get)));
        }

        [Test]
        public void Constructor_BuildsPacketStartingWithSequenceTag()
        {
            var packet = new SnmpPacket("public", "1.3.6.1.2.1.1.1.0", SnmpMethod.Get);

            Assert.That(packet.RawPacket[0], Is.EqualTo(0x30));
            Assert.That(packet.RawPacket[1], Is.EqualTo((byte)(packet.RawPacket.Length - 2)));
        }

        [Test]
        public void Constructor_EncodesCommunityBytesInPacket()
        {
            var packet = new SnmpPacket("public", "1.3.6.1.2.1.1.1.0", SnmpMethod.Get);

            // Sequence(2) + version TLV(3) + community type/length(2) = index 7 is where "public" starts.
            var communityBytes = System.Text.Encoding.ASCII.GetBytes("public");
            for (var i = 0; i < communityBytes.Length; i++)
            {
                Assert.That(packet.RawPacket[7 + i], Is.EqualTo(communityBytes[i]));
            }
        }

        [Test]
        public void Constructor_EncodesMethodByte()
        {
            var packet = new SnmpPacket("public", "1.3.6.1.2.1.1.1.0", SnmpMethod.GetNext);

            var methodIndex = 2 + 3 + 2 + "public".Length;
            Assert.That(packet.RawPacket[methodIndex], Is.EqualTo((byte)SnmpMethod.GetNext));
        }

        [Test]
        public void Constructor_BuildsBerEncodedGetRequest()
        {
            var packet = new SnmpPacket("public", "1.3.6.1.2.1.1.1.0", SnmpMethod.Get);

            Assert.That(packet.RawPacket, Is.EqualTo(new byte[]
            {
                0x30, 0x26,                                     // Message SEQUENCE
                0x02, 0x01, 0x01,                               // version
                0x04, 0x06, 0x70, 0x75, 0x62, 0x6C, 0x69, 0x63, // community "public"
                0xA0, 0x19,                                     // GetRequest-PDU
                0x02, 0x01, 0x01,                               // request-id
                0x02, 0x01, 0x00,                               // error-status
                0x02, 0x01, 0x00,                               // error-index
                0x30, 0x0E,                                     // variable-bindings
                0x30, 0x0C,                                     // variable binding
                0x06, 0x08, 0x2B, 0x06, 0x01, 0x02, 0x01, 0x01, 0x01, 0x00, // name
                0x05, 0x00                                      // value NULL
            }));
        }

        [Test]
        public void Constructor_EncodesLargeRequestIdAsPositiveInteger()
        {
            var packet = new SnmpPacket("public", "1.3.6.1.2.1.1.1.0", SnmpMethod.Get, packetId: 0x80000000);

            var requestIdIndex = 2 + 3 + 2 + "public".Length + 2;
            Assert.That(packet.RawPacket.Skip(requestIdIndex).Take(7), Is.EqualTo(new byte[] { 0x02, 0x05, 0x00, 0x80, 0x00, 0x00, 0x00 }));
        }

        [Test]
        public void OidToByteArray_EncodesFirstTwoComponentsAsSingleByte()
        {
            var oid = SnmpPacket.OidToByteArray("1.3.6.1.2.1.1.1.0");

            // 40 * 1 + 3 = 43 = 0x2B
            Assert.That(oid[0], Is.EqualTo(0x2B));
        }

        [Test]
        public void OidToByteArray_EncodesRemainingComponentsAsLiteralBytesWhenSmall()
        {
            var oid = SnmpPacket.OidToByteArray("1.3.6.1.2.1.1.1.0");

            Assert.That(oid, Is.EqualTo(new byte[] { 0x2B, 0x06, 0x01, 0x02, 0x01, 0x01, 0x01, 0x00 }));
        }

        [Test]
        public void OidToByteArray_EncodesLargeComponentUsingBase128ContinuationBit()
        {
            // 1.3.6.1.4.1.9999 - component 9999 needs multi-byte base-128 encoding.
            var oid = SnmpPacket.OidToByteArray("1.3.6.1.4.1.9999");

            // 9999 = 0b10011100001111 -> base128: [0x4E, 0x0F] with continuation bit on the first byte.
            Assert.That(oid[oid.Length - 2], Is.EqualTo((byte)(0x4E | 0x80)));
            Assert.That(oid[oid.Length - 1], Is.EqualTo(0x0F));
        }

        [Test]
        public void OidToByteArray_ThrowsArgumentException_WhenOidIsNullOrWhitespace()
        {
            _ = Assert.Throws<ArgumentException>((TestDelegate)(() => SnmpPacket.OidToByteArray(" ")));
        }

        [Test]
        public void OidToByteArray_ThrowsFormatException_WhenFewerThanTwoComponents()
        {
            _ = Assert.Throws<FormatException>((TestDelegate)(() => SnmpPacket.OidToByteArray("1")));
        }
    }
}
