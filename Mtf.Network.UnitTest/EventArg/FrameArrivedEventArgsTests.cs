using Mtf.Network.EventArg;
using NUnit.Framework;
using System.Drawing;

namespace Mtf.Network.UnitTest.EventArg
{
    [TestFixture]
    public class FrameArrivedEventArgsTests
    {
        [Test]
        public void Constructor_SetsFrame()
        {
            using (var frame = new Bitmap(1, 1))
            {
                var args = new FrameArrivedEventArgs(frame);

                Assert.That(args.Frame, Is.SameAs(frame));
            }
        }
    }
}
