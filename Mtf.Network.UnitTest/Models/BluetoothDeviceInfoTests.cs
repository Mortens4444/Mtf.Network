using Mtf.Network.Models;
using NUnit.Framework;

namespace Mtf.Network.UnitTest.Models
{
    [TestFixture]
    public class BluetoothDeviceInfoTests
    {
        [Test]
        public void Properties_RoundTrip_SetAndGet()
        {
            var device = new BluetoothDeviceInfo
            {
                Id = "00:11:22:33:44:55",
                Name = "Test Device"
            };

            Assert.Multiple((TestDelegate)(() =>
            {
                Assert.That(device.Id, Is.EqualTo("00:11:22:33:44:55"));
                Assert.That(device.Name, Is.EqualTo("Test Device"));
            }));
        }
    }
}
