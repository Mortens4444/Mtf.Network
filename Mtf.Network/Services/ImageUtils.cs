using Mtf.Network.Models;
using SkiaSharp;
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

namespace Mtf.Network.Services
{
    public static class ImageUtils
    {
        /// <summary>
        /// WebP quality (0..100) used when an image is compressed.
        /// </summary>
        public const int DefaultWebPQuality = 80;

        private const int Delta = -8;

        public static Image ByteArrayToImage(byte[] imageArray)
        {
            return imageArray == null ? null : FrameDecoder.Decode(imageArray);
        }

        public static byte[] GetScreenAreaInByteArray(Rectangle rectangle)
        {
            return GetScreenAreaInByteArray(rectangle, false);
        }

        /// <summary>
        /// Captures the screen area. With <paramref name="compress"/> the capture is encoded as WebP straight from the
        /// 32 bpp capture (no PNG round trip); otherwise it is a 16 bpp PNG.
        /// </summary>
        public static byte[] GetScreenAreaInByteArray(Rectangle rectangle, bool compress)
        {
            using (var bitmap = GetScreenAreaBitmap(rectangle, compress ? PixelFormat.Format32bppPArgb : PixelFormat.Format16bppRgb565))
            {
                return ImageToByteArray(bitmap, compress);
            }
        }

        public static Bitmap GetScreenAreaBitmap(Rectangle rectangle, PixelFormat pixelFormat)
        {
            using (var bmp = new Bitmap(rectangle.Width, rectangle.Height))
            {
                using (var graphics = Graphics.FromImage(bmp))
                {
                    graphics.CopyFromScreen(rectangle.X, rectangle.Y, 0, 0, bmp.Size);
                    var cursorInfo = new CURSORINFO();
                    cursorInfo.Initialize();
                    WinAPI.GetCursorInfo(ref cursorInfo);
                    if (cursorInfo.hCursor != IntPtr.Zero)
                    {
                        var cursorPosition = new Point(cursorInfo.ptScreenPos.X - rectangle.X + Delta, cursorInfo.ptScreenPos.Y - rectangle.Y + Delta);
                        var hdc = graphics.GetHdc();
                        WinAPI.DrawIcon(hdc, cursorPosition.X, cursorPosition.Y, cursorInfo.hCursor);
                        graphics.ReleaseHdc(hdc);
                    }
                }
                return bmp.Clone(new Rectangle(0, 0, bmp.Width, bmp.Height), pixelFormat);
            }
        }

        public static byte[] ImageToByteArray(Image image)
        {
            return ImageToByteArray(image, ImageFormat.Png);
        }

        /// <summary>
        /// Encodes <paramref name="image"/> as WebP when <paramref name="compress"/> is set, otherwise as PNG.
        /// </summary>
        public static byte[] ImageToByteArray(Image image, bool compress)
        {
            return compress ? ImageToWebP(image, DefaultWebPQuality) : ImageToByteArray(image, ImageFormat.Png);
        }

        public static byte[] ImageToByteArray(Image image, ImageFormat format)
        {
            if (image == null)
            {
                return null;
            }

            using (var memoryStream = new MemoryStream())
            {
                image.Save(memoryStream, format);
                return memoryStream.ToArray();
            }
        }

        /// <summary>
        /// Encodes <paramref name="image"/> as WebP with SkiaSharp (GDI+ has no WebP encoder).
        /// </summary>
        public static byte[] ImageToWebP(Image image, int quality = DefaultWebPQuality)
        {
            if (image == null)
            {
                return null;
            }
            if (quality < 0 || quality > 100)
            {
                throw new ArgumentOutOfRangeException(nameof(quality), "WebP quality must be between 0 and 100.");
            }

            var bitmap = image as Bitmap;
            var ownsBitmap = bitmap == null || bitmap.PixelFormat != PixelFormat.Format32bppPArgb;
            if (ownsBitmap)
            {
                bitmap = ToPremultipliedArgb(image);
            }

            try
            {
                var bits = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                try
                {
                    var info = new SKImageInfo(bitmap.Width, bitmap.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
                    using (var skBitmap = new SKBitmap())
                    {
                        if (!skBitmap.InstallPixels(info, bits.Scan0, bits.Stride))
                        {
                            throw new InvalidOperationException("The image pixels could not be handed over to SkiaSharp.");
                        }

                        using (var skImage = SKImage.FromBitmap(skBitmap))
                        using (var data = skImage.Encode(SKEncodedImageFormat.Webp, quality))
                        {
                            if (data == null)
                            {
                                throw new InvalidOperationException("The image could not be encoded as WebP.");
                            }

                            return data.ToArray();
                        }
                    }
                }
                finally
                {
                    bitmap.UnlockBits(bits);
                }
            }
            finally
            {
                if (ownsBitmap)
                {
                    bitmap.Dispose();
                }
            }
        }

        /// <summary>
        /// Re-encodes an already encoded image (PNG, JPEG, BMP, GIF) as WebP. WebP input is returned as is.
        /// </summary>
        public static byte[] ToWebP(byte[] encodedImage, int quality = DefaultWebPQuality)
        {
            if (encodedImage == null || FrameDecoder.IsWebP(encodedImage))
            {
                return encodedImage;
            }

            using (var image = FrameDecoder.Decode(encodedImage))
            {
                return ImageToWebP(image, quality);
            }
        }

        private static Bitmap ToPremultipliedArgb(Image image)
        {
            var bitmap = new Bitmap(image.Width, image.Height, PixelFormat.Format32bppPArgb);
            try
            {
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    graphics.DrawImageUnscaled(image, 0, 0);
                }
                return bitmap;
            }
            catch
            {
                bitmap.Dispose();
                throw;
            }
        }
    }
}
