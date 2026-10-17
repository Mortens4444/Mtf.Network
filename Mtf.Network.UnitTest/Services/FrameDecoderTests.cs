using Mtf.Network.Services;
using Mtf.Network.UnitTest.TestHelpers;
using NUnit.Framework;
using System;
using System.Drawing;
using System.Text;

namespace Mtf.Network.UnitTest.Services
{
    [TestFixture]
    public class FrameDecoderTests
    {
        [Test]
        public void IsWebP_RecognizesRiffWebPHeader()
        {
            var webp = TestImages.WebP();
            var png = TestImages.Png();

            Assert.That(FrameDecoder.IsWebP(webp, 0, webp.Length), Is.True);
            Assert.That(FrameDecoder.IsWebP(webp), Is.True);
            Assert.That(FrameDecoder.IsWebP(png, 0, png.Length), Is.False);
            Assert.That(FrameDecoder.IsWebP(Encoding.ASCII.GetBytes("RIFF1234WEBX"), 0, 12), Is.False);
            Assert.That(FrameDecoder.IsWebP(new byte[5], 0, 5), Is.False);
            Assert.That(FrameDecoder.IsWebP(null, 0, 0), Is.False);
            Assert.That(FrameDecoder.IsWebP(null), Is.False);
        }

        [Test]
        public void IsWebP_HonoursOffset()
        {
            var webp = TestImages.WebP();
            var padded = new byte[webp.Length + 7];
            Buffer.BlockCopy(webp, 0, padded, 7, webp.Length);

            Assert.That(FrameDecoder.IsWebP(padded, 7, webp.Length), Is.True);
            Assert.That(FrameDecoder.IsWebP(padded, 0, padded.Length), Is.False);
        }

        [Test]
        public void GetWebPLength_ReturnsFileLengthFromRiffHeader()
        {
            var webp = TestImages.WebP();

            Assert.That(FrameDecoder.GetWebPLength(webp, 0, webp.Length), Is.EqualTo(webp.Length));
        }

        [Test]
        public void GetWebPLength_OnlyNeedsTheHeader()
        {
            var webp = TestImages.WebP();
            var headerOnly = new byte[FrameDecoder.WebPHeaderSize];
            Buffer.BlockCopy(webp, 0, headerOnly, 0, headerOnly.Length);

            Assert.That(FrameDecoder.GetWebPLength(headerOnly, 0, headerOnly.Length), Is.EqualTo(webp.Length));
        }

        [Test]
        public void GetWebPLength_ReturnsMinusOneForNonWebP()
        {
            var png = TestImages.Png();

            Assert.That(FrameDecoder.GetWebPLength(png, 0, png.Length), Is.EqualTo(-1));
            Assert.That(FrameDecoder.GetWebPLength(null, 0, 0), Is.EqualTo(-1));
        }

        [Test]
        public void Decode_Png()
        {
            using (var image = FrameDecoder.Decode(TestImages.Png(48, 20)))
            {
                Assert.That(image.Size, Is.EqualTo(new Size(48, 20)));
            }
        }

        [Test]
        public void Decode_Jpeg()
        {
            using (var image = FrameDecoder.Decode(TestImages.Jpeg(48, 20)))
            {
                Assert.That(image.Size, Is.EqualTo(new Size(48, 20)));
            }
        }

        [Test]
        public void Decode_WebP()
        {
            var expected = TestImages.FillColor(3);
            using (var image = FrameDecoder.Decode(TestImages.WebP(40, 30, seed: 3)))
            {
                Assert.That(image.Size, Is.EqualTo(new Size(40, 30)));
                var pixel = ((Bitmap)image).GetPixel(10, 10);
                Assert.That(pixel.R, Is.EqualTo(expected.R).Within(3));
                Assert.That(pixel.G, Is.EqualTo(expected.G).Within(3));
                Assert.That(pixel.B, Is.EqualTo(expected.B).Within(3));
            }
        }

        [Test]
        public void Decode_WebPFromOffsetInsideLargerBuffer()
        {
            var webp = TestImages.WebP();
            var buffer = new byte[webp.Length + 20];
            Buffer.BlockCopy(webp, 0, buffer, 10, webp.Length);

            using (var image = FrameDecoder.Decode(buffer, 10, webp.Length))
            {
                Assert.That(image.Size, Is.EqualTo(new Size(32, 24)));
            }
        }

        [Test]
        public void Decode_ResultIsIndependentOfBuffer()
        {
            var png = TestImages.Png();
            using (var image = FrameDecoder.Decode(png))
            {
                Array.Clear(png, 0, png.Length);

                Assert.That(() => ((Bitmap)image).GetPixel(1, 1), Throws.Nothing);
            }
        }

        [Test]
        public void Decode_InvalidInputThrows()
        {
            Assert.That(() => FrameDecoder.Decode(null), Throws.ArgumentNullException);
            Assert.That(() => FrameDecoder.Decode(new byte[0]), Throws.ArgumentException);
            Assert.That(() => FrameDecoder.Decode(new byte[10], 5, 10), Throws.TypeOf<ArgumentOutOfRangeException>());
            Assert.That(() => FrameDecoder.Decode(Encoding.ASCII.GetBytes("definitely not an image")), Throws.ArgumentException);
            Assert.That(() => FrameDecoder.Decode(Encoding.ASCII.GetBytes("RIFF\0\0\0\0WEBPgarbage")), Throws.ArgumentException);
        }
    }
}
