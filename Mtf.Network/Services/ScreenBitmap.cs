using Mtf.Network.Models;
using SkiaSharp;
using System;
using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;

namespace Mtf.Network.Services
{
    /// <summary>
    /// A picture of the screen whose pixels GDI and SkiaSharp use without a copy. Capturing, resizing and encoding a screen this way takes about half of the
    /// time it takes with <see cref="Bitmap"/>.
    /// </summary>
    internal sealed class ScreenBitmap : IDisposable
    {
        private const int BytesPerPixel = 4;

        private readonly Size size;
        private readonly IntPtr deviceContext;
        private readonly IntPtr bitmap;
        private readonly IntPtr previousBitmap;
        private readonly IntPtr pixels;

        public ScreenBitmap(Size size)
        {
            this.size = size;
            deviceContext = WinAPI.CreateCompatibleDC(IntPtr.Zero);
            if (deviceContext == IntPtr.Zero)
            {
                throw new Win32Exception();
            }

            // A negative height: the first row is the top one.
            var header = new BITMAPINFOHEADER
            {
                Size = (uint)Marshal.SizeOf(typeof(BITMAPINFOHEADER)),
                Width = size.Width,
                Height = -size.Height,
                Planes = 1,
                BitCount = BytesPerPixel * 8
            };
            bitmap = WinAPI.CreateDIBSection(deviceContext, ref header, 0, out pixels, IntPtr.Zero, 0);
            if (bitmap == IntPtr.Zero)
            {
                var error = Marshal.GetLastWin32Error();
                _ = WinAPI.DeleteDC(deviceContext);
                throw new Win32Exception(error);
            }
            previousBitmap = WinAPI.SelectObject(deviceContext, bitmap);
        }

        /// <summary>Copies the part of the desktop that starts at the given point, with the mouse pointer.</summary>
        public void Capture(Point location)
        {
            var screen = WinAPI.GetDC(IntPtr.Zero);
            try
            {
                if (screen == IntPtr.Zero || !WinAPI.BitBlt(deviceContext, 0, 0, size.Width, size.Height, screen, location.X, location.Y, WinAPI.SRCCOPY))
                {
                    // E.g. the computer is locked.
                    var error = Marshal.GetLastWin32Error();
                    throw new InvalidOperationException("The screen cannot be captured now.", new Win32Exception(error));
                }
            }
            finally
            {
                if (screen != IntPtr.Zero)
                {
                    _ = WinAPI.ReleaseDC(IntPtr.Zero, screen);
                }
            }

            var cursor = new CURSORINFO();
            cursor.Initialize();
            if (WinAPI.GetCursorInfo(ref cursor) && (cursor.flags & WinAPI.CURSOR_SHOWING) != 0 && cursor.hCursor != IntPtr.Zero)
            {
                _ = WinAPI.DrawIcon(deviceContext, cursor.ptScreenPos.X - location.X + ImageUtils.Delta, cursor.ptScreenPos.Y - location.Y + ImageUtils.Delta, cursor.hCursor);
            }
        }

        public byte[] ToJpeg(Size imageSize, int quality)
        {
            _ = WinAPI.GdiFlush();
            using (var picture = new SKPixmap(GetInfo(size), pixels, size.Width * BytesPerPixel))
            {
                if (imageSize == size)
                {
                    return Encode(picture, quality);
                }

                using (var resized = new SKBitmap(GetInfo(imageSize)))
                using (var resizedPicture = resized.PeekPixels())
                {
                    // Smaller than the half: the average of more pixels is needed (mipmap), otherwise lines disappear.
                    var mipmap = imageSize.Width * 2 < size.Width ? SKMipmapMode.Linear : SKMipmapMode.None;
                    if (!picture.ScalePixels(resizedPicture, new SKSamplingOptions(SKFilterMode.Linear, mipmap)))
                    {
                        throw new InvalidOperationException("The picture of the screen could not be resized.");
                    }
                    return Encode(resizedPicture, quality);
                }
            }
        }

        public void Dispose()
        {
            _ = WinAPI.SelectObject(deviceContext, previousBitmap);
            _ = WinAPI.DeleteObject(bitmap);
            _ = WinAPI.DeleteDC(deviceContext);
        }

        private static SKImageInfo GetInfo(Size size)
        {
            return new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        }

        private static byte[] Encode(SKPixmap picture, int quality)
        {
            using (var data = picture.Encode(SKEncodedImageFormat.Jpeg, quality))
            {
                return data?.ToArray() ?? throw new InvalidOperationException("The picture of the screen could not be encoded as JPEG.");
            }
        }
    }
}
