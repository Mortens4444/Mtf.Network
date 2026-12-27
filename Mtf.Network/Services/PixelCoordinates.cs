using System;

namespace Mtf.Network.Services
{
    /// <summary>
    /// While it exists, the current thread gets the coordinates of the screens in real pixels, whatever the DPI awareness of the program is. Otherwise
    /// Windows scales them (e.g. at 150%), and only a part of the screen would be captured. Use it on one thread, without await.
    /// </summary>
    internal sealed class PixelCoordinates : IDisposable
    {
        private readonly IntPtr previousContext;

        public PixelCoordinates()
            : this(() => WinAPI.PerMonitorAwareV2)
        {
        }

        /// <summary>The coordinates the program of this window works with. Windows enlarges the picture of a program that does not know about scaling.</summary>
        public PixelCoordinates(IntPtr window)
            : this(() => WinAPI.GetWindowDpiAwarenessContext(window))
        {
        }

        private PixelCoordinates(Func<IntPtr> getContext)
        {
            try
            {
                previousContext = WinAPI.SetThreadDpiAwarenessContext(getContext());
            }
            catch (EntryPointNotFoundException)
            {
                // Before Windows 10 1607.
            }
        }

        public void Dispose()
        {
            if (previousContext != IntPtr.Zero)
            {
                _ = WinAPI.SetThreadDpiAwarenessContext(previousContext);
            }
        }
    }
}
