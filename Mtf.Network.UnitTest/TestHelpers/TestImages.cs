using SkiaSharp;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

namespace Mtf.Network.UnitTest.TestHelpers
{
    // Small solid-colour images in the encodings the capture pipeline deals with.
    internal static class TestImages
    {
        public static Color FillColor(int seed)
        {
            return Color.FromArgb(255, (seed * 40) % 256, 100, 200);
        }

        public static byte[] Png(int width = 32, int height = 24, int seed = 0)
        {
            return Gdi(ImageFormat.Png, width, height, seed);
        }

        public static byte[] Jpeg(int width = 32, int height = 24, int seed = 0)
        {
            return Gdi(ImageFormat.Jpeg, width, height, seed);
        }

        public static byte[] WebP(int width = 32, int height = 24, int seed = 0, int quality = 80)
        {
            var color = FillColor(seed);
            using (var bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul))
            {
                bitmap.Erase(new SKColor(color.R, color.G, color.B));
                using (var image = SKImage.FromBitmap(bitmap))
                using (var data = image.Encode(SKEncodedImageFormat.Webp, quality))
                {
                    return data.ToArray();
                }
            }
        }

        public static Bitmap Bitmap(int width = 32, int height = 24, int seed = 0, PixelFormat pixelFormat = PixelFormat.Format32bppArgb)
        {
            var bitmap = new Bitmap(width, height, pixelFormat);
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.Clear(FillColor(seed));
            }
            return bitmap;
        }

        private static byte[] Gdi(ImageFormat format, int width, int height, int seed)
        {
            using (var bitmap = Bitmap(width, height, seed))
            using (var memory = new MemoryStream())
            {
                bitmap.Save(memory, format);
                return memory.ToArray();
            }
        }
    }
}
