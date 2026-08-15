using Mtf.Network.EventArg;
using Mtf.Network.Models;
using NUnit.Framework;

namespace Mtf.Network.UnitTest.EventArg
{
    [TestFixture]
    public class DeviceDiscoveredEventArgsTests
    {
        [Test]
        public void Constructor_SetsDevice()
        {
            var device = new Device { IPAddress = "192.168.1.1" };
            var args = new DeviceDiscoveredEventArgs(device);

            Assert.That(args.Device, Is.SameAs(device));
        }
    }
}
