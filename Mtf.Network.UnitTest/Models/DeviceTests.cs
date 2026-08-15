using Mtf.Network.Models;
using NUnit.Framework;

namespace Mtf.Network.UnitTest.Models
{
    [TestFixture]
    public class DeviceTests
    {
        [Test]
        public void DeviceList_DefaultsToEmptyList()
        {
            var device = new Device();
            Assert.That(device.DeviceList, Is.Not.Null.And.Empty);
        }

        [Test]
        public void Properties_RoundTripAssignedValues()
        {
            var services = new System.Collections.Generic.List<ServiceType> { new ServiceType { ServiceId = "svc1" } };
            var device = new Device
            {
                IPAddress = "192.168.1.1",
                Port = 8080,
                NumberOfStreams = 2,
                Services = services,
                CacheContol = "max-age=1800",
                ST = "upnp:rootdevice",
                EXT = "",
                Server = "test-server",
                MacAddress = "00:11:22:33:44:55",
                DeviceType = "urn:schemas-upnp-org:device:Camera:1",
                FriendlyName = "Camera 1",
                Manufacturer = "Acme",
                ManufacturerUrl = "http://acme.example",
                PresentationUrl = "http://192.168.1.1/",
                ModelDescription = "desc",
                ModelName = "model",
                ModelNumber = "1",
                ModelUrl = "http://acme.example/model",
                SerialNumber = "SN1",
                ProductSerial = "PS1",
                UDN = "uuid:1234",
                UPC = "upc1",
                USN = "uuid:1234::upnp:rootdevice",
                Location = "http://192.168.1.1:80/desc.xml",
            };

            Assert.Multiple((TestDelegate)(() =>
            {
                Assert.That(device.IPAddress, Is.EqualTo("192.168.1.1"));
                Assert.That(device.Port, Is.EqualTo(8080));
                Assert.That(device.NumberOfStreams, Is.EqualTo(2));
                Assert.That(device.Services, Is.SameAs(services));
                Assert.That(device.CacheContol, Is.EqualTo("max-age=1800"));
                Assert.That(device.ST, Is.EqualTo("upnp:rootdevice"));
                Assert.That(device.Server, Is.EqualTo("test-server"));
                Assert.That(device.MacAddress, Is.EqualTo("00:11:22:33:44:55"));
                Assert.That(device.DeviceType, Is.EqualTo("urn:schemas-upnp-org:device:Camera:1"));
                Assert.That(device.FriendlyName, Is.EqualTo("Camera 1"));
                Assert.That(device.Manufacturer, Is.EqualTo("Acme"));
                Assert.That(device.ManufacturerUrl, Is.EqualTo("http://acme.example"));
                Assert.That(device.PresentationUrl, Is.EqualTo("http://192.168.1.1/"));
                Assert.That(device.ModelDescription, Is.EqualTo("desc"));
                Assert.That(device.ModelName, Is.EqualTo("model"));
                Assert.That(device.ModelNumber, Is.EqualTo("1"));
                Assert.That(device.ModelUrl, Is.EqualTo("http://acme.example/model"));
                Assert.That(device.SerialNumber, Is.EqualTo("SN1"));
                Assert.That(device.ProductSerial, Is.EqualTo("PS1"));
                Assert.That(device.UDN, Is.EqualTo("uuid:1234"));
                Assert.That(device.UPC, Is.EqualTo("upc1"));
                Assert.That(device.USN, Is.EqualTo("uuid:1234::upnp:rootdevice"));
                Assert.That(device.Location, Is.EqualTo("http://192.168.1.1:80/desc.xml"));
            }));
        }
    }
}
