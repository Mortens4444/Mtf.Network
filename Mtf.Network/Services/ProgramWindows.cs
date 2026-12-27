using Mtf.Network.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;

namespace Mtf.Network.Services
{
    /// <summary>The windows of the running programs (of the desktop of the user who runs this program).</summary>
    public static class ProgramWindows
    {
        private const string ProgramExtension = ".exe";

        /// <summary>The windows a user can switch to: without the tooltips, the tool windows, and the hidden windows of the Store apps.</summary>
        public static IReadOnlyList<ProgramWindow> GetAll()
        {
            var result = new List<ProgramWindow>();
            var names = new Dictionary<int, string>();
            using (new PixelCoordinates())
            {
                WinAPI.EnumWindowsProc add = (handle, parameter) =>
                {
                    if (IsProgramWindow(handle) && WinAPI.GetWindowRect(handle, out var rectangle))
                    {
                        var processId = GetProcessId(handle);
                        if (!names.TryGetValue(processId, out var name))
                        {
                            name = GetProgramName(processId);
                            names.Add(processId, name);
                        }
                        if (name != null)
                        {
                            result.Add(new ProgramWindow(handle, processId, name, new Size(rectangle.Right - rectangle.Left, rectangle.Bottom - rectangle.Top), WinAPI.IsIconic(handle)));
                        }
                    }
                    return true;
                };
                _ = WinAPI.EnumWindows(add, IntPtr.Zero);
                GC.KeepAlive(add);
            }
            return result;
        }

        /// <summary>The name of a running process without .exe; null when there is no such process.</summary>
        public static string GetProgramName(int processId)
        {
            try
            {
                using (var process = Process.GetProcessById(processId))
                {
                    return process.ProcessName;
                }
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException)
            {
                return null;
            }
        }

        /// <summary>The name as Windows gives it for the process: without .exe.</summary>
        public static string RemoveExtension(string programName)
        {
            if (programName == null)
            {
                throw new ArgumentNullException(nameof(programName));
            }

            return programName.EndsWith(ProgramExtension, StringComparison.OrdinalIgnoreCase) ? programName.Substring(0, programName.Length - ProgramExtension.Length) : programName;
        }

        private static bool IsProgramWindow(IntPtr handle)
        {
            // The dialogs belong to a visible window. The main window of some programs belongs to a hidden one.
            var owner = WinAPI.GetWindow(handle, WinAPI.GW_OWNER);
            return WinAPI.IsWindowVisible(handle)
                && (owner == IntPtr.Zero || !WinAPI.IsWindowVisible(owner))
                && (WinAPI.GetWindowLong(handle, WinAPI.GWL_EXSTYLE) & WinAPI.WS_EX_TOOLWINDOW) == 0
                && (WinAPI.DwmGetWindowAttribute(handle, WinAPI.DWMWA_CLOAKED, out int cloaked, sizeof(int)) != 0 || cloaked == 0);
        }

        /// <summary>The window of a Store app belongs to ApplicationFrameHost, the app itself owns a window inside it.</summary>
        private static int GetProcessId(IntPtr handle)
        {
            _ = WinAPI.GetWindowThreadProcessId(handle, out var processId);
            var result = processId;
            if (GetProgramName((int)processId) == "ApplicationFrameHost")
            {
                WinAPI.EnumWindowsProc find = (child, parameter) =>
                {
                    _ = WinAPI.GetWindowThreadProcessId(child, out var childProcessId);
                    if (childProcessId == processId)
                    {
                        return true;
                    }
                    result = childProcessId;
                    return false;
                };
                _ = WinAPI.EnumChildWindows(handle, find, IntPtr.Zero);
                GC.KeepAlive(find);
            }
            return (int)result;
        }

        /// <param name="getFrameSize">Gives the size of the JPEG for the size of the picture; the picture is made smaller when it does not fit.</param>
        internal static byte[] Capture(IntPtr handle, int maxWidth, int quality, Func<Size, Size> getFrameSize)
        {
            if (WinAPI.IsHungAppWindow(handle))
            {
                throw new InvalidOperationException("The program does not respond.");
            }

            // The window has an invisible border (its shadow), which would be a black frame in the picture.
            RECT window;
            RECT visible;
            using (new PixelCoordinates())
            {
                if (!WinAPI.GetWindowRect(handle, out window))
                {
                    throw new InvalidOperationException("The window was closed.");
                }
                if (WinAPI.DwmGetWindowAttribute(handle, WinAPI.DWMWA_EXTENDED_FRAME_BOUNDS, out visible, Marshal.SizeOf(typeof(RECT))) != 0)
                {
                    visible = window;
                }
            }

            using (new PixelCoordinates(handle))
            {
                if (!WinAPI.GetWindowRect(handle, out var own) || own.Right <= own.Left || own.Bottom <= own.Top)
                {
                    throw new InvalidOperationException("The window has no picture.");
                }

                var size = new Size(own.Right - own.Left, own.Bottom - own.Top);
                using (var bitmap = new ScreenBitmap(size))
                {
                    bitmap.CaptureWindow(handle);
                    var part = GetVisiblePart(Rectangle.FromLTRB(window.Left, window.Top, window.Right, window.Bottom),
                        Rectangle.FromLTRB(visible.Left, visible.Top, visible.Right, visible.Bottom), size);
                    var pictureSize = ScreenCameraImageSource.GetPictureSize(part.Size, maxWidth);
                    var frameSize = getFrameSize(pictureSize);
                    return bitmap.ToJpeg(part, Fit(pictureSize, frameSize), frameSize, quality);
                }
            }
        }

        /// <summary>The biggest size of the picture that fits into the frame, but not bigger than the picture.</summary>
        internal static Size Fit(Size picture, Size frame)
        {
            var scale = Math.Min(1, Math.Min((double)frame.Width / picture.Width, (double)frame.Height / picture.Height));
            return new Size(Math.Max(1, (int)(picture.Width * scale)), Math.Max(1, (int)(picture.Height * scale)));
        }

        /// <summary>The visible part of a window in its own picture, which has another size when Windows enlarges the program.</summary>
        internal static Rectangle GetVisiblePart(Rectangle window, Rectangle visible, Size picture)
        {
            var whole = new Rectangle(Point.Empty, picture);
            visible.Intersect(window);
            if (visible.IsEmpty || window.IsEmpty)
            {
                return whole;
            }

            var part = Rectangle.FromLTRB(
                (int)((long)(visible.Left - window.Left) * picture.Width / window.Width),
                (int)((long)(visible.Top - window.Top) * picture.Height / window.Height),
                (int)((long)(visible.Right - window.Left) * picture.Width / window.Width),
                (int)((long)(visible.Bottom - window.Top) * picture.Height / window.Height));
            return part.Width > 0 && part.Height > 0 ? part : whole;
        }
    }
}
