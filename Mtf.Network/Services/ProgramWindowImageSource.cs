using Mtf.Network.Interfaces;
using Mtf.Network.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Mtf.Network.Services
{
    /// <summary>
    /// The window of a program as the JPEG images of a camera (see <see cref="MjpegServer"/>), also when other windows cover it. When the program has several
    /// windows, it is the biggest one, and stays the same one until that is closed or minimized. While there is no such window, capturing it throws: an old
    /// picture is never sent instead. The mouse pointer is not in the picture, and protected videos are black.
    /// While the window is being resized the images keep their size (with black bars), and take the new one when the window has had it for two seconds:
    /// a recorder has to start a new video for every size.
    /// </summary>
    public class ProgramWindowImageSource : IImageSource
    {
        private static readonly TimeSpan ResizeDelay = TimeSpan.FromSeconds(2);

        private readonly Stopwatch stopwatch = Stopwatch.StartNew();
        private readonly string programName;
        private readonly int? processId;
        private readonly Func<IReadOnlyList<ProgramWindow>> getWindows;
        private IntPtr lastHandle;
        private Size frameSize;
        private Size newSize;
        private TimeSpan newSizeTime;

        /// <param name="programName">The name of the program with or without .exe, e.g. notepad. It may be started later, or again.</param>
        public ProgramWindowImageSource(string programName)
            : this(programName, null, ProgramWindows.GetAll)
        {
        }

        /// <param name="processId">The program that runs now with this process id. Another program that gets the same id later is not captured.</param>
        public ProgramWindowImageSource(int processId)
            : this(ProgramWindows.GetProgramName(processId) ?? throw new ArgumentException($"There is no process {processId}.", nameof(processId)), processId, ProgramWindows.GetAll)
        {
        }

        internal ProgramWindowImageSource(string programName, int? processId, Func<IReadOnlyList<ProgramWindow>> getWindows)
        {
            if (String.IsNullOrWhiteSpace(programName))
            {
                throw new ArgumentException("The name of the program is needed.", nameof(programName));
            }

            this.programName = ProgramWindows.RemoveExtension(programName);
            this.processId = processId;
            this.getWindows = getWindows;
        }

        /// <summary>The quality of the JPEG images (1..100).</summary>
        public int Quality { get; set; } = ImageUtils.DefaultJpegQuality;

        /// <summary>A wider picture is made smaller, in proportion. Zero: every picture keeps its size.</summary>
        public int MaxWidth { get; set; }

        public Task<byte[]> CaptureAsync(CancellationToken token)
        {
            return Task.Run(() => ProgramWindows.Capture(FindWindow().Handle, MaxWidth, Quality, size => GetFrameSize(size, stopwatch.Elapsed)), token);
        }

        /// <summary>The size of the image for the present size of the window.</summary>
        internal Size GetFrameSize(Size pictureSize, TimeSpan now)
        {
            if (!frameSize.IsEmpty && pictureSize != frameSize && (pictureSize != newSize || now - newSizeTime < ResizeDelay))
            {
                if (pictureSize != newSize)
                {
                    newSize = pictureSize;
                    newSizeTime = now;
                }
                return frameSize;
            }

            newSize = Size.Empty;
            frameSize = pictureSize;
            return frameSize;
        }

        internal ProgramWindow FindWindow()
        {
            var windows = getWindows().Where(window => window.ProgramName.Equals(programName, StringComparison.OrdinalIgnoreCase)
                && (!processId.HasValue || window.ProcessId == processId.Value)).ToList();
            var usable = windows.Where(window => !window.IsMinimized && !window.Size.IsEmpty).ToList();
            var result = usable.FirstOrDefault(window => window.Handle == lastHandle)
                ?? usable.OrderByDescending(window => (long)window.Size.Width * window.Size.Height).FirstOrDefault();
            if (result == null)
            {
                var program = processId.HasValue ? $"{programName} ({processId})" : programName;
                throw new InvalidOperationException(windows.Count > 0 ? $"The window of {program} is minimized." : $"{program} has no window.");
            }

            lastHandle = result.Handle;
            return result;
        }
    }
}
