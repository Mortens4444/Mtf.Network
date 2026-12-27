using Mtf.Network.Models;
using Mtf.Network.Services;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Drawing;

namespace Mtf.Network.UnitTest.Services
{
    /// <summary>The screen itself is not captured here.</summary>
    [TestFixture]
    public class ScreenCameraTests
    {
        private static readonly IReadOnlyList<ScreenInfo> TwoScreens = new[]
        {
            new ScreenInfo(@"\\.\DISPLAY1", new Rectangle(2560, -54, 1920, 1080), false),
            new ScreenInfo(@"\\.\DISPLAY5", new Rectangle(0, 0, 2560, 1080), true)
        };

        [Test]
        public void TheNumberComesFromTheNameOfTheDevice()
        {
            Assert.That(TwoScreens[0].Number, Is.EqualTo(1));
            Assert.That(TwoScreens[1].Number, Is.EqualTo(5));
            Assert.That(new ScreenInfo("WinDisc", Rectangle.Empty, false).Number, Is.Zero);
            Assert.That(new ScreenInfo(@"\\.\DISPLAY12", Rectangle.Empty, false).Number, Is.EqualTo(12));
        }

        [Test]
        public void EachScreenCanBeCapturedSeparatelyAndAllOfThemInOnePicture()
        {
            Assert.That(new ScreenCameraImageSource(1, () => TwoScreens).GetBounds(), Is.EqualTo(TwoScreens[0].Bounds));
            Assert.That(new ScreenCameraImageSource(5, () => TwoScreens).GetBounds(), Is.EqualTo(TwoScreens[1].Bounds));
            Assert.That(new ScreenCameraImageSource(null, () => TwoScreens).GetBounds(), Is.EqualTo(new Rectangle(0, -54, 4480, 1134)));
        }

        [Test]
        public void AScreenThatIsNotConnectedIsAnError()
        {
            Assert.That(() => new ScreenCameraImageSource(2, () => TwoScreens).GetBounds(), Throws.InvalidOperationException);
            Assert.That(() => new ScreenCameraImageSource(null, Array.Empty<ScreenInfo>).GetBounds(), Throws.InvalidOperationException);
        }

        [TestCase(1920, 1080, 0, 1920, 1080)]
        [TestCase(1920, 1080, 1920, 1920, 1080)]
        [TestCase(1920, 1080, 960, 960, 540)]
        [TestCase(4480, 1134, 1921, 1920, 486)]
        public void AWidePictureIsMadeSmallerInProportion(int width, int height, int maxWidth, int expectedWidth, int expectedHeight)
        {
            Assert.That(ScreenCameraImageSource.GetPictureSize(new Size(width, height), maxWidth), Is.EqualTo(new Size(expectedWidth, expectedHeight)));
        }

        [TestCase(64, 48)]
        [TestCase(32, 24)]
        [TestCase(20, 16)]
        public void APictureOfTheScreenIsAJpegImageOfTheGivenSize(int width, int height)
        {
            // Nothing is captured into it: it is black.
            using (var bitmap = new ScreenBitmap(new Size(64, 48)))
            using (var image = (Bitmap)ImageUtils.ByteArrayToImage(bitmap.ToJpeg(new Size(width, height), 80)))
            {
                Assert.That(image.Size, Is.EqualTo(new Size(width, height)));
                Assert.That(image.GetPixel(width / 2, height / 2).ToArgb(), Is.EqualTo(Color.Black.ToArgb()));
            }
        }

        [Test]
        public void EveryScreenOfThisComputerHasASize()
        {
            foreach (var screen in Screens.GetAll())
            {
                Assert.That(screen.DeviceName, Is.Not.Empty);
                Assert.That(screen.Bounds.Width, Is.GreaterThan(0));
                Assert.That(screen.Bounds.Height, Is.GreaterThan(0));
            }
        }
    }
}
