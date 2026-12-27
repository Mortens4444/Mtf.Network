using System;
using System.Drawing;

namespace Mtf.Network.Models
{
    /// <summary>A window of a running program, see <see cref="Services.ProgramWindows"/>.</summary>
    public sealed class ProgramWindow
    {
        public ProgramWindow(IntPtr handle, int processId, string programName, Size size, bool isMinimized)
        {
            Handle = handle;
            ProcessId = processId;
            ProgramName = programName ?? throw new ArgumentNullException(nameof(programName));
            Size = size;
            IsMinimized = isMinimized;
        }

        public IntPtr Handle { get; }

        public int ProcessId { get; }

        /// <summary>The name of the process without .exe, e.g. notepad.</summary>
        public string ProgramName { get; }

        public Size Size { get; }

        public bool IsMinimized { get; }
    }
}
