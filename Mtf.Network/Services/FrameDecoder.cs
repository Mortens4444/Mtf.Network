using SkiaSharp;
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

namespace Mtf.Network.Services
{
    /// <summary>
    /// Turns an encoded frame into a GDI+ image. JPEG, PNG, GIF and BMP go through GDI+; WebP (which GDI+ cannot
    /// read) is decoded with SkiaSharp.
    /// </summary>
    public static class FrameDecoder
    {
        public const string WebPMediaType = "image/webp";

        /// <summary>
        /// Size of the RIFF header ("RIFF", little-endian payload length, "WEBP") that every WebP file starts with.
        /// </summary>
        public const int WebPHeaderSize = 12;

        /// <summary>
        /// Returns true when the bytes at <paramref name="offset"/> start with the RIFF/WEBP signature.
        /// </summary>
        public static bool IsWebP(byte[] buffer, int offset, int count)
        {
            if (buffer == null || count < WebPHeaderSize || offset < 0 || offset + count > buffer.Length)
            {
                return false;
            }

            return buffer[offset] == (byte)'R' && buffer[offset + 1] == (byte)'I' && buffer[offset + 2] == (byte)'F' && buffer[offset + 3] == (byte)'F'
                && buffer[offset + 8] == (byte)'W' && buffer[offset + 9] == (byte)'E' && buffer[offset + 10] == (byte)'B' && buffer[offset + 11] == (byte)'P';
        }

        public static bool IsWebP(byte[] buffer)
        {
            return buffer != null && IsWebP(buffer, 0, buffer.Length);
        }

        /// <summary>
        /// Reads the total WebP file length from the RIFF header at <paramref name="offset"/>: the payload length stored in
        /// bytes 4..7 plus the 8 header bytes that precede the payload. Returns -1 when the header is not a WebP header.
        /// </summary>
        public static long GetWebPLength(byte[] buffer, int offset, int count)
        {
            if (!IsWebP(buffer, offset, count))
            {
                return -1;
            }

            var payloadLength = (uint)(buffer[offset + 4] | (buffer[offset + 5] << 8) | (buffer[offset + 6] << 16) | (buffer[offset + 7] << 24));
            return 8L + payloadLength;
        }

        public static Image Decode(byte[] buffer)
        {
            if (buffer == null)
            {
                throw new ArgumentNullException(nameof(buffer));
            }

            return Decode(buffer, 0, buffer.Length);
        }

        /// <summary>
        /// Decodes the frame stored in <paramref name="buffer"/>. The returned image owns its pixels; the buffer can be reused.
        /// </summary>
        public static Image Decode(byte[] buffer, int offset, int count)
        {
            if (buffer == null)
            {
                throw new ArgumentNullException(nameof(buffer));
            }
            if (offset < 0 || count < 0 || offset + count > buffer.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(count));
            }
            if (count == 0)
            {
                throw new ArgumentException("The frame is empty.", nameof(count));
            }

            return IsWebP(buffer, offset, count) ? DecodeWebP(buffer, offset, count) : DecodeWithGdi(buffer, offset, count);
        }

        private static Bitmap DecodeWithGdi(byte[] buffer, int offset, int count)
        {
            using (var stream = new MemoryStream(buffer, offset, count, false))
            using (var image = Image.FromStream(stream))
            {
                // Image.FromStream keeps reading from the stream lazily, so copy the pixels out before the stream goes away.
                return new Bitmap(image);
            }
        }

        private static Bitmap DecodeWebP(byte[] buffer, int offset, int count)
        {
            using (var data = SKData.CreateCopy(new ReadOnlySpan<byte>(buffer, offset, count)))
            using (var codec = SKCodec.Create(data))
            {
                if (codec == null)
                {
                    throw new ArgumentException("The WebP frame could not be decoded.", nameof(buffer));
                }

                // GDI+'s premultiplied 32 bpp layout is Skia's BGRA premultiplied one: decode straight into the bitmap.
                var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
                Bitmap bitmap = null;
                try
                {
                    bitmap = new Bitmap(info.Width, info.Height, PixelFormat.Format32bppPArgb);
                    SKCodecResult result;
                    var bits = bitmap.LockBits(new Rectangle(0, 0, info.Width, info.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                    try
                    {
                        result = codec.GetPixels(info, bits.Scan0, bits.Stride, SKCodecOptions.Default);
                    }
                    finally
                    {
                        bitmap.UnlockBits(bits);
                    }

                    if (result != SKCodecResult.Success && result != SKCodecResult.IncompleteInput)
                    {
                        throw new ArgumentException($"The WebP frame could not be decoded: {result}.", nameof(buffer));
                    }

                    var decoded = bitmap;
                    bitmap = null;
                    return decoded;
                }
                finally
                {
                    bitmap?.Dispose();
                }
            }
        }
    }
}
