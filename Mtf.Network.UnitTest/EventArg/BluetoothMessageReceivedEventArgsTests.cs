using Mtf.Network.EventArg;
using NUnit.Framework;
using System;

namespace Mtf.Network.UnitTest.EventArg
{
    [TestFixture]
    public class BluetoothMessageReceivedEventArgsTests
    {
        [Test]
        public void Constructor_SetsDataProperty()
        {
            var data = new byte[] { 1, 2, 3 };

            var args = new BluetoothMessageReceivedEventArgs(data);

            Assert.That(args.Data, Is.SameAs(data));
        }

        [Test]
        public void Constructor_ThrowsArgumentNullException_WhenDataIsNull()
        {
            var ex = Assert.Throws<ArgumentNullException>((TestDelegate)(() => new BluetoothMessageReceivedEventArgs(null)));

            Assert.That(ex.ParamName, Is.EqualTo("data"));
        }

        [Test]
        public void Constructor_AcceptsEmptyArray()
        {
            var args = new BluetoothMessageReceivedEventArgs(Array.Empty<byte>());

            Assert.That(args.Data, Is.Empty);
        }

        [Test]
        public void IsAssignableToEventArgs()
        {
            var args = new BluetoothMessageReceivedEventArgs(Array.Empty<byte>());

            Assert.That(args, Is.InstanceOf<System.EventArgs>());
        }
    }
}
