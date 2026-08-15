using Mtf.Network.Models;
using NUnit.Framework;
using System.Runtime.InteropServices;

namespace Mtf.Network.UnitTest.Models
{
    [TestFixture]
    public class CURSORINFOTests
    {
        [Test]
        public void Initialize_SetsCbSizeToStructMarshalSize()
        {
            var cursorInfo = new CURSORINFO();
            cursorInfo.Initialize();

            Assert.That(cursorInfo.cbSize, Is.EqualTo((uint)Marshal.SizeOf(typeof(CURSORINFO))));
        }

        [Test]
        public void Fields_AreAssignable()
        {
            var cursorInfo = new CURSORINFO
            {
                flags = 1,
                ptScreenPos = new POINT(10, 20),
            };

            Assert.That(cursorInfo.flags, Is.EqualTo(1u));
            Assert.That(cursorInfo.ptScreenPos.X, Is.EqualTo(10));
            Assert.That(cursorInfo.ptScreenPos.Y, Is.EqualTo(20));
        }
    }
}
