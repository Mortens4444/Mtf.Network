using Mtf.Network.Models;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;

namespace Mtf.Network.Services
{
    /// <summary>The screens of this computer (of the desktop of the user who runs the program: a Windows service has none).</summary>
    public static class Screens
    {
        /// <summary>The screens connected now, ordered by their number.</summary>
        public static IReadOnlyList<ScreenInfo> GetAll()
        {
            var result = new List<ScreenInfo>();
            using (new PixelCoordinates())
            {
                WinAPI.MonitorEnumProc add = (monitor, hdc, rectangle, data) =>
                {
                    var info = new MONITORINFOEX { Size = Marshal.SizeOf(typeof(MONITORINFOEX)) };
                    if (WinAPI.GetMonitorInfo(monitor, ref info))
                    {
                        var bounds = Rectangle.FromLTRB(info.Monitor.Left, info.Monitor.Top, info.Monitor.Right, info.Monitor.Bottom);
                        result.Add(new ScreenInfo(info.DeviceName, bounds, (info.Flags & WinAPI.MONITORINFOF_PRIMARY) != 0));
                    }
                    return true;
                };
                _ = WinAPI.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, add, IntPtr.Zero);
                GC.KeepAlive(add);
            }
            return result.OrderBy(screen => screen.Number).ThenBy(screen => screen.DeviceName, StringComparer.Ordinal).ToList();
        }

        /// <summary>The smallest rectangle that holds every screen; empty without screens.</summary>
        public static Rectangle GetBounds(IEnumerable<ScreenInfo> screens)
        {
            if (screens == null)
            {
                throw new ArgumentNullException(nameof(screens));
            }

            return screens.Select(screen => screen.Bounds).DefaultIfEmpty(Rectangle.Empty).Aggregate(Rectangle.Union);
        }
    }
}
