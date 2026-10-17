using Mtf.Network.Services;
using Mtf.Network.UnitTest.TestHelpers;
using NUnit.Framework;
using System;
using System.Drawing;
using System.Drawing.Imaging;

namespace Mtf.Network.UnitTest.Services
{
    [TestFixture]
    public class ImageUtilsTests
    {
        private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

        [Test]
        public void ImageToByteArray_Compress_ProducesWebP()
        {
            using (var bitmap = TestImages.Bitmap(40, 30, seed: 2))
            {
                var bytes = ImageUtils.ImageToByteArray(bitmap, true);

                Assert.That(FrameDecoder.IsWebP(bytes), Is.True);
                Assert.That(FrameDecoder.GetWebPLength(bytes, 0, bytes.Length), Is.EqualTo(bytes.Length));
            }
        }

        [Test]
        public void ImageToByteArray_NoCompress_ProducesPng()
        {
            using (var bitmap = TestImages.Bitmap())
            {
                var bytes = ImageUtils.ImageToByteArray(bitmap, false);

                Assert.That(bytes.Length, Is.GreaterThan(PngSignature.Length));
                for (var i = 0; i < PngSignature.Length; i++)
                {
                    Assert.That(bytes[i], Is.EqualTo(PngSignature[i]));
                }
            }
        }

        [Test]
        public void ImageToByteArray_NullImage_ReturnsNull()
        {
            Assert.That(ImageUtils.ImageToByteArray(null, true), Is.Null);
            Assert.That(ImageUtils.ImageToByteArray(null, false), Is.Null);
            Assert.That(ImageUtils.ImageToWebP(null), Is.Null);
            Assert.That(ImageUtils.ToWebP(null), Is.Null);
        }

        [Test]
        public void ImageToWebP_RoundTripsSizeAndColour()
        {
            var expected = TestImages.FillColor(5);
            using (var bitmap = TestImages.Bitmap(50, 20, seed: 5))
            {
                var bytes = ImageUtils.ImageToWebP(bitmap, 90);

                using (var decoded = (Bitmap)FrameDecoder.Decode(bytes))
                {
                    Assert.That(decoded.Size, Is.EqualTo(new Size(50, 20)));
                    var pixel = decoded.GetPixel(25, 10);
                    Assert.That(pixel.R, Is.EqualTo(expected.R).Within(3));
                    Assert.That(pixel.G, Is.EqualTo(expected.G).Within(3));
                    Assert.That(pixel.B, Is.EqualTo(expected.B).Within(3));
                }
            }
        }

        [TestCase(PixelFormat.Format16bppRgb565)]
        [TestCase(PixelFormat.Format24bppRgb)]
        [TestCase(PixelFormat.Format32bppArgb)]
        [TestCase(PixelFormat.Format32bppPArgb)]
        public void ImageToWebP_HandlesAnyGdiPixelFormat(PixelFormat pixelFormat)
        {
            using (var bitmap = TestImages.Bitmap(16, 16, seed: 1, pixelFormat: pixelFormat))
            {
                var bytes = ImageUtils.ImageToWebP(bitmap);

                Assert.That(FrameDecoder.IsWebP(bytes), Is.True);
                using (var decoded = FrameDecoder.Decode(bytes))
                {
                    Assert.That(decoded.Size, Is.EqualTo(new Size(16, 16)));
                }
            }
        }

        [Test]
        public void ImageToWebP_DoesNotDisposeOrAlterTheInput()
        {
            using (var bitmap = TestImages.Bitmap(16, 16, seed: 1))
            {
                ImageUtils.ImageToWebP(bitmap);

                Assert.That(() => bitmap.GetPixel(0, 0), Throws.Nothing);
                Assert.That(bitmap.PixelFormat, Is.EqualTo(PixelFormat.Format32bppArgb));
            }
        }

        [Test]
        public void ImageToWebP_InvalidQualityThrows()
        {
            using (var bitmap = TestImages.Bitmap())
            {
                Assert.That(() => ImageUtils.ImageToWebP(bitmap, -1), Throws.TypeOf<ArgumentOutOfRangeException>());
                Assert.That(() => ImageUtils.ImageToWebP(bitmap, 101), Throws.TypeOf<ArgumentOutOfRangeException>());
            }
        }

        [Test]
        public void ToWebP_ReencodesPng()
        {
            var png = TestImages.Png(30, 10);

            var webp = ImageUtils.ToWebP(png);

            Assert.That(FrameDecoder.IsWebP(webp), Is.True);
            using (var decoded = FrameDecoder.Decode(webp))
            {
                Assert.That(decoded.Size, Is.EqualTo(new Size(30, 10)));
            }
        }

        [Test]
        public void ToWebP_ReturnsWebPInputUnchanged()
        {
            var webp = TestImages.WebP();

            Assert.That(ImageUtils.ToWebP(webp), Is.SameAs(webp));
        }

        [Test]
        public void ToWebP_GarbageThrows()
        {
            Assert.That(() => ImageUtils.ToWebP(new byte[] { 1, 2, 3, 4 }), Throws.ArgumentException);
        }

        [Test]
        public void ByteArrayToImage_DecodesPngAndWebP()
        {
            using (var png = ImageUtils.ByteArrayToImage(TestImages.Png(12, 8)))
            using (var webp = ImageUtils.ByteArrayToImage(TestImages.WebP(12, 8)))
            {
                Assert.That(png.Size, Is.EqualTo(new Size(12, 8)));
                Assert.That(webp.Size, Is.EqualTo(new Size(12, 8)));
            }

            Assert.That(ImageUtils.ByteArrayToImage(null), Is.Null);
        }
    }
}
