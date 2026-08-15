using Mtf.Network.Models;
using NUnit.Framework;

namespace Mtf.Network.UnitTest.Models
{
    [TestFixture]
    public class POINTTests
    {
        [Test]
        public void Constructor_SetsXAndY()
        {
            var point = new POINT(3, 4);

            Assert.That(point.X, Is.EqualTo(3));
            Assert.That(point.Y, Is.EqualTo(4));
        }
    }
}
