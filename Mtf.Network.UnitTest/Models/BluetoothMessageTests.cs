using Mtf.Network.Models;
using NUnit.Framework;
using System;
using System.Text;

namespace Mtf.Network.UnitTest.Models
{
    [TestFixture]
    public class BluetoothMessageTests
    {
        [Test]
        public void Data_RoundTrips_SetAndGet()
        {
            var message = new BluetoothMessage();
            var data = new byte[] { 1, 2, 3 };

            message.Data = data;

            Assert.That(message.Data, Is.SameAs(data));
        }

        [Test]
        public void ToString_ReturnsUtf8DecodedString()
        {
            var message = new BluetoothMessage { Data = Encoding.UTF8.GetBytes("Hello") };

            Assert.That(message.ToString(), Is.EqualTo("Hello"));
        }

        [Test]
        public void ToString_DecodesMultiByteUtf8Characters()
        {
            var message = new BluetoothMessage { Data = Encoding.UTF8.GetBytes("héllo wörld") };

            Assert.That(message.ToString(), Is.EqualTo("héllo wörld"));
        }

        [Test]
        public void ToString_ReturnsEmptyString_WhenDataIsEmpty()
        {
            var message = new BluetoothMessage { Data = Array.Empty<byte>() };

            Assert.That(message.ToString(), Is.Empty);
        }

        [Test]
        public void ToString_ReturnsEmptyString_WhenDataIsNull()
        {
            var message = new BluetoothMessage();

            Assert.That(message.ToString(), Is.Empty);
        }
    }
}
