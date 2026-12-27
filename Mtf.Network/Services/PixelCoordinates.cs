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
        {
            try
            {
                previousContext = WinAPI.SetThreadDpiAwarenessContext(WinAPI.PerMonitorAwareV2);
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
