using Mtf.Network.Models;
using NUnit.Framework;

namespace Mtf.Network.UnitTest.Models
{
    [TestFixture]
    public class ServiceTypeTests
    {
        [Test]
        public void Properties_RoundTripAssignedValues()
        {
            var serviceType = new ServiceType
            {
                ServiceId = "urn:upnp-org:serviceId:Test1",
                Type = "urn:schemas-upnp-org:service:Test:1",
                ScpdUrl = "/scpd.xml",
                ControlUrl = "/control",
                EventSubUrl = "/event",
            };

            Assert.That(serviceType.ServiceId, Is.EqualTo("urn:upnp-org:serviceId:Test1"));
            Assert.That(serviceType.Type, Is.EqualTo("urn:schemas-upnp-org:service:Test:1"));
            Assert.That(serviceType.ScpdUrl, Is.EqualTo("/scpd.xml"));
            Assert.That(serviceType.ControlUrl, Is.EqualTo("/control"));
            Assert.That(serviceType.EventSubUrl, Is.EqualTo("/event"));
        }
    }
}
