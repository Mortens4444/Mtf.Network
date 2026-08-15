using Mtf.Network.Services;
using NUnit.Framework;
using System;

namespace Mtf.Network.UnitTest.Services
{
    [TestFixture]
    public class MacAddressConverterTests
    {
        [Test]
        public void StringToByteArray_WithDashes_ReturnsExpectedBytes()
        {
            var result = MacAddressConverter.StringToByteArray("01-23-45-67-89-AB");

            Assert.That(result, Is.EqualTo(new byte[] { 0x01, 0x23, 0x45, 0x67, 0x89, 0xAB }));
        }

        [Test]
        public void StringToByteArray_WithColons_ReturnsExpectedBytes()
        {
            var result = MacAddressConverter.StringToByteArray("01:23:45:67:89:AB");

            Assert.That(result, Is.EqualTo(new byte[] { 0x01, 0x23, 0x45, 0x67, 0x89, 0xAB }));
        }

        [Test]
        public void StringToByteArray_WithoutSeparators_ReturnsExpectedBytes()
        {
            var result = MacAddressConverter.StringToByteArray("0123456789AB");

            Assert.That(result, Is.EqualTo(new byte[] { 0x01, 0x23, 0x45, 0x67, 0x89, 0xAB }));
        }

        [Test]
        public void StringToByteArray_ThrowsInvalidOperationException_WhenNullOrEmpty()
        {
            _ = Assert.Throws<InvalidOperationException>((TestDelegate)(() => MacAddressConverter.StringToByteArray(null)));
            _ = Assert.Throws<InvalidOperationException>((TestDelegate)(() => MacAddressConverter.StringToByteArray(string.Empty)));
        }

        [Test]
        public void StringToByteArray_ThrowsInvalidOperationException_WhenWrongLength()
        {
            _ = Assert.Throws<InvalidOperationException>((TestDelegate)(() => MacAddressConverter.StringToByteArray("01:23:45")));
        }
    }
}
