using System;
using System.Drawing;
using System.Globalization;

namespace Mtf.Network.Models
{
    /// <summary>A screen of this computer, see <see cref="Services.Screens"/>.</summary>
    public sealed class ScreenInfo
    {
        public ScreenInfo(string deviceName, Rectangle bounds, bool isPrimary)
        {
            DeviceName = deviceName ?? throw new ArgumentNullException(nameof(deviceName));
            Bounds = bounds;
            IsPrimary = isPrimary;

            var digits = deviceName.Length;
            while (digits > 0 && Char.IsDigit(deviceName[digits - 1]))
            {
                digits--;
            }
            Number = Int32.TryParse(deviceName.Substring(digits), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0;
        }

        /// <summary>The name Windows gives it, e.g. \\.\DISPLAY1.</summary>
        public string DeviceName { get; }

        /// <summary>
        /// The number at the end of <see cref="DeviceName"/>. It stays the same when another screen is unplugged, so the numbers may have gaps
        /// (e.g. 1 and 5). It is not always the number shown in the display settings of Windows.
        /// </summary>
        public int Number { get; }

        /// <summary>Its place on the desktop, in pixels (not scaled). It may be negative: the primary screen starts at 0, 0.</summary>
        public Rectangle Bounds { get; }

        public bool IsPrimary { get; }

        public override string ToString()
        {
            return $"{DeviceName} {Bounds.Width}x{Bounds.Height} ({Bounds.X}, {Bounds.Y}){(IsPrimary ? ", primary" : String.Empty)}";
        }
    }
}
