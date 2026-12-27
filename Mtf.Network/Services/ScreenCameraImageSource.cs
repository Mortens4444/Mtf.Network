using Mtf.Network.Interfaces;
using Mtf.Network.Models;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Mtf.Network.Services
{
    /// <summary>
    /// One screen of this computer, or all of them in one picture, as the JPEG images of a camera (see <see cref="MjpegServer"/>). The place of the screen is
    /// asked for every image: it may be moved or get another resolution meanwhile. While the screen is not connected, or the computer is locked,
    /// capturing it throws: an old picture is never sent instead.
    /// </summary>
    public class ScreenCameraImageSource : IImageSource
    {
        private readonly int? screenNumber;
        private readonly Func<IReadOnlyList<ScreenInfo>> getScreens;

        /// <param name="screenNumber">The <see cref="ScreenInfo.Number"/> of the screen; null: every screen in one picture, as they are placed on the desktop.</param>
        public ScreenCameraImageSource(int? screenNumber = null)
            : this(screenNumber, Screens.GetAll)
        {
        }

        internal ScreenCameraImageSource(int? screenNumber, Func<IReadOnlyList<ScreenInfo>> getScreens)
        {
            this.screenNumber = screenNumber;
            this.getScreens = getScreens;
        }

        /// <summary>The quality of the JPEG images (1..100).</summary>
        public int Quality { get; set; } = ImageUtils.DefaultJpegQuality;

        /// <summary>A wider picture is made smaller, in proportion. Zero: every picture keeps its size.</summary>
        public int MaxWidth { get; set; }

        public Task<byte[]> CaptureAsync(CancellationToken token)
        {
            return Task.Run(() => Capture(), token);
        }

        /// <summary>The part of the desktop that is captured now.</summary>
        internal Rectangle GetBounds()
        {
            var screens = getScreens();
            if (screenNumber.HasValue)
            {
                screens = screens.Where(screen => screen.Number == screenNumber.Value).ToList();
            }

            var bounds = Screens.GetBounds(screens);
            if (bounds.IsEmpty)
            {
                throw new InvalidOperationException(screenNumber.HasValue ? $"Screen {screenNumber} is not connected." : "No screen is connected.");
            }
            return bounds;
        }

        /// <summary>The size of the picture: even numbers, the video encoders need them.</summary>
        internal static Size GetPictureSize(Size size, int maxWidth)
        {
            if (maxWidth <= 0 || size.Width <= maxWidth)
            {
                return size;
            }

            var height = (int)Math.Round(size.Height * (double)maxWidth / size.Width);
            return new Size(Math.Max(2, maxWidth & ~1), Math.Max(2, height & ~1));
        }

        private byte[] Capture()
        {
            using (new PixelCoordinates())
            {
                var bounds = GetBounds();
                using (var bitmap = new ScreenBitmap(bounds.Size))
                {
                    bitmap.Capture(bounds.Location);
                    return bitmap.ToJpeg(GetPictureSize(bounds.Size, MaxWidth), Quality);
                }
            }
        }
    }
}
