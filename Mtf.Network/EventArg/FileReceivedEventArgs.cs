using System;
using System.Net.Sockets;

namespace Mtf.Network.EventArg
{
    /// <summary>
    /// A file sent with <see cref="Communicator.SendFiles(Socket, System.Collections.Generic.IEnumerable{string})"/>
    /// has arrived completely and has been saved to <see cref="FilePath"/>.
    /// </summary>
    public class FileReceivedEventArgs : EventArgs
    {
        public FileReceivedEventArgs(Socket socket, Guid transferId, int fileIndex, int fileCount, string fileName, string filePath, long length)
        {
            Socket = socket;
            TransferId = transferId;
            FileIndex = fileIndex;
            FileCount = fileCount;
            FileName = fileName;
            FilePath = filePath;
            Length = length;
        }

        /// <summary>
        /// The connection the file arrived on.
        /// </summary>
        public Socket Socket { get; }

        /// <summary>
        /// Identifies one SendFiles call: every file sent by the same call has the same id.
        /// </summary>
        public Guid TransferId { get; }

        /// <summary>
        /// Zero-based position of this file among the files sent by the same SendFiles call.
        /// </summary>
        public int FileIndex { get; }

        /// <summary>
        /// Number of files sent by the same SendFiles call.
        /// </summary>
        public int FileCount { get; }

        /// <summary>
        /// The name the sender gave the file.
        /// </summary>
        public string FileName { get; }

        /// <summary>
        /// Where the file has been saved. It differs from <see cref="FileName"/> when the name had to be made safe or a file
        /// with that name already existed.
        /// </summary>
        public string FilePath { get; }

        public long Length { get; }

        /// <summary>
        /// True for the last file of the SendFiles call that sent it.
        /// </summary>
        public bool IsLastFile => FileIndex == FileCount - 1;
    }
}
