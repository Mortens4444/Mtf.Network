using Mtf.Network.EventArg;
using Mtf.Network.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;

namespace Mtf.Network
{
    /// <summary>
    /// Picks the file transfer frames out of what one connection receives, saves the files they carry and passes every
    /// other byte on as ordinary data. TCP may split a frame across reads or join it with data sent before or after it.
    /// <para><see cref="Process"/> and <see cref="Flush"/> must be called by the thread that reads the connection;
    /// <see cref="Close"/> may be called from any thread.</para>
    /// </summary>
    internal sealed class FileTransferReceiver
    {
        private const int MaxFileNameLength = 200;

        private static readonly char[] DirectorySeparators = { '/', '\\' };

        private static readonly string[] ReservedFileNames =
        {
            "CON", "PRN", "AUX", "NUL",
            "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        private readonly Communicator owner;
        private readonly Socket socket;
        private readonly object filesLock = new object();
        private readonly Dictionary<string, IncomingFile> incomingFiles = new Dictionary<string, IncomingFile>(StringComparer.Ordinal);
        private bool closed;

        // Used only by the thread that reads the connection.
        private byte[] pending;
        private bool pendingUndecided;
        private byte[] frameBody;
        private int frameBodyFilled;

        private sealed class IncomingFile
        {
            public Guid TransferId { get; set; }

            public int FileIndex { get; set; }

            public int FileCount { get; set; }

            public string Name { get; set; }

            public string Path { get; set; }

            public long Length { get; set; }

            public long Received { get; set; }

            public FileStream Stream { get; set; }

            /// <summary>
            /// Deletes what has been received of the file.
            /// </summary>
            public void Discard()
            {
                try
                {
                    Stream.Dispose();
                    File.Delete(Path);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                }
            }
        }

        public FileTransferReceiver(Communicator owner, Socket socket)
        {
            this.owner = owner ?? throw new ArgumentNullException(nameof(owner));
            this.socket = socket;
        }

        /// <summary>
        /// True when no frame has been started, so the next read begins with ordinary data or with a new frame.
        /// </summary>
        public bool IsIdle => pending == null && frameBody == null;

        /// <summary>
        /// True when the last read ended with the beginning of the magic. The caller waits briefly for more data and calls
        /// <see cref="Flush"/> if none arrives.
        /// </summary>
        public bool HasUndecidedTail => pendingUndecided;

        public void Process(byte[] data)
        {
            if (data == null || data.Length == 0)
            {
                return;
            }

            if (pending != null)
            {
                data = Concat(pending, data);
                pending = null;
                pendingUndecided = false;
            }

            var magic = FileTransferProtocol.Magic;
            var offset = 0;
            while (offset < data.Length)
            {
                if (frameBody != null)
                {
                    var count = Math.Min(frameBody.Length - frameBodyFilled, data.Length - offset);
                    Buffer.BlockCopy(data, offset, frameBody, frameBodyFilled, count);
                    frameBodyFilled += count;
                    offset += count;
                    if (frameBodyFilled == frameBody.Length)
                    {
                        var body = frameBody;
                        frameBody = null;
                        HandleFrame(body);
                    }
                    continue;
                }

                var start = IndexOf(data, magic, offset);
                if (start < 0)
                {
                    if (PartialMagicLength(data, offset) > 0)
                    {
                        // Held back as a whole: if it is ordinary data, it is passed on in one piece, as it was read.
                        pending = Slice(data, offset, data.Length - offset);
                        pendingUndecided = true;
                    }
                    else
                    {
                        Deliver(data, offset, data.Length - offset);
                    }
                    return;
                }

                if (data.Length - start < FileTransferProtocol.HeaderLength)
                {
                    Deliver(data, offset, start - offset);
                    pending = Slice(data, start, data.Length - start);
                    return;
                }

                var bodyLength = FileTransferProtocol.ReadInt32(data, start + magic.Length);
                if (bodyLength <= 0 || bodyLength > FileTransferProtocol.MaxBodyLength)
                {
                    // Ordinary data that happens to contain the magic.
                    var end = start + magic.Length;
                    Deliver(data, offset, end - offset);
                    offset = end;
                    continue;
                }

                Deliver(data, offset, start - offset);
                frameBody = new byte[bodyLength];
                frameBodyFilled = 0;
                offset = start + FileTransferProtocol.HeaderLength;
            }
        }

        /// <summary>
        /// Passes a held back beginning of the magic on as ordinary data, because the rest of the magic did not follow.
        /// </summary>
        public void Flush()
        {
            if (pendingUndecided)
            {
                var data = pending;
                pending = null;
                pendingUndecided = false;
                Deliver(data, 0, data.Length);
            }
        }

        /// <summary>
        /// Deletes the files that have not arrived completely. Frames processed afterwards are ignored.
        /// </summary>
        public void Close(bool reportIncompleteFiles)
        {
            List<IncomingFile> files;
            lock (filesLock)
            {
                if (closed)
                {
                    return;
                }
                closed = true;
                files = incomingFiles.Values.ToList();
                incomingFiles.Clear();
            }

            foreach (var file in files)
            {
                file.Discard();
                if (reportIncompleteFiles)
                {
                    owner.ReportError(new IOException($"The connection closed before '{file.Name}' arrived completely."));
                }
            }
        }

        /// <summary>
        /// Turns a file name chosen by the peer into the name of a file in the receive directory: no directories, no
        /// characters the file system rejects and no device names.
        /// </summary>
        internal static string ToSafeFileName(string fileName)
        {
            var name = fileName ?? String.Empty;
            var lastSeparator = name.LastIndexOfAny(DirectorySeparators);
            if (lastSeparator >= 0)
            {
                name = name.Substring(lastSeparator + 1);
            }

            var invalidChars = Path.GetInvalidFileNameChars();
            var builder = new StringBuilder(name.Length);
            foreach (var c in name)
            {
                _ = builder.Append(c < ' ' || c == ':' || Array.IndexOf(invalidChars, c) >= 0 ? '_' : c);
            }

            // Windows drops trailing dots and spaces, which would turn "..." into the directory itself.
            name = builder.ToString().TrimStart(' ').TrimEnd('.', ' ');
            if (name.Length > MaxFileNameLength)
            {
                var extension = Path.GetExtension(name);
                if (extension.Length > MaxFileNameLength / 4)
                {
                    extension = String.Empty;
                }
                name = name.Substring(0, MaxFileNameLength - extension.Length) + extension;
            }

            if (name.Length == 0)
            {
                return "file";
            }

            var dot = name.IndexOf(".", StringComparison.Ordinal);
            var stem = (dot < 0 ? name : name.Substring(0, dot)).TrimEnd(' ');
            return ReservedFileNames.Contains(stem, StringComparer.OrdinalIgnoreCase) ? "_" + name : name;
        }

        private void HandleFrame(byte[] body)
        {
            FileFrame frame;
            try
            {
                frame = FileTransferProtocol.ParseBody(body, owner.MultiCipherEncryptionHandler);
            }
            catch (Exception ex)
            {
                owner.ReportError(new InvalidDataException("A file transfer frame could not be read.", ex));
                return;
            }

            switch (frame.Kind)
            {
                case FileFrameKind.Start:
                    StartFile(frame);
                    break;
                case FileFrameKind.Data:
                    WriteFileData(frame);
                    break;
                case FileFrameKind.End:
                    EndFile(frame);
                    break;
                default:
                    AbortFile(frame);
                    break;
            }
        }

        private void StartFile(FileFrame frame)
        {
            var fileCount = FileTransferProtocol.GetFileCount(frame);
            var length = FileTransferProtocol.GetFileLength(frame);
            var name = FileTransferProtocol.GetFileName(frame);
            if (fileCount < 1 || frame.FileIndex < 0 || frame.FileIndex >= fileCount || length < 0)
            {
                owner.ReportError(new InvalidDataException($"Invalid file transfer start frame for '{name}'."));
                return;
            }

            var directory = owner.ReceivedFilesDirectory;
            if (String.IsNullOrEmpty(directory))
            {
                owner.ReportError(new InvalidOperationException($"'{name}' arrived, but {nameof(Communicator.ReceivedFilesDirectory)} is not set."));
                return;
            }

            Exception error = null;
            lock (filesLock)
            {
                if (closed)
                {
                    return;
                }

                if (incomingFiles.TryGetValue(frame.Key, out var previous))
                {
                    _ = incomingFiles.Remove(frame.Key);
                    previous.Discard();
                }

                try
                {
                    _ = Directory.CreateDirectory(directory);
                    var stream = CreateUniqueFile(directory, ToSafeFileName(name), out var path);
                    incomingFiles.Add(frame.Key, new IncomingFile
                    {
                        TransferId = frame.TransferId,
                        FileIndex = frame.FileIndex,
                        FileCount = fileCount,
                        Name = name,
                        Path = path,
                        Length = length,
                        Stream = stream
                    });
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
                {
                    error = ex;
                }
            }

            if (error != null)
            {
                owner.ReportError(error);
            }
        }

        private void WriteFileData(FileFrame frame)
        {
            Exception error = null;
            lock (filesLock)
            {
                // A file whose start failed has been reported already.
                if (!incomingFiles.TryGetValue(frame.Key, out var file))
                {
                    return;
                }

                try
                {
                    if (file.Received + frame.DataLength > file.Length)
                    {
                        throw new InvalidDataException($"'{file.Name}' is longer than the {file.Length} bytes announced.");
                    }

                    file.Stream.Write(frame.Data, frame.DataOffset, frame.DataLength);
                    file.Received += frame.DataLength;
                }
                catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException || ex is NotSupportedException)
                {
                    _ = incomingFiles.Remove(frame.Key);
                    file.Discard();
                    error = ex;
                }
            }

            if (error != null)
            {
                owner.ReportError(error);
            }
        }

        private void EndFile(FileFrame frame)
        {
            Exception error = null;
            FileReceivedEventArgs received = null;
            lock (filesLock)
            {
                if (!incomingFiles.TryGetValue(frame.Key, out var file))
                {
                    return;
                }
                _ = incomingFiles.Remove(frame.Key);

                try
                {
                    if (file.Received != file.Length)
                    {
                        throw new InvalidDataException($"'{file.Name}' ended after {file.Received} of the {file.Length} bytes announced.");
                    }

                    file.Stream.Dispose();
                    received = new FileReceivedEventArgs(socket, file.TransferId, file.FileIndex, file.FileCount, file.Name, file.Path, file.Length);
                }
                catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException)
                {
                    file.Discard();
                    error = ex;
                }
            }

            if (error != null)
            {
                owner.ReportError(error);
            }
            else
            {
                try
                {
                    owner.RaiseFileReceived(received);
                }
                catch (Exception ex)
                {
                    owner.ReportError(ex);
                }
            }
        }

        private void AbortFile(FileFrame frame)
        {
            IncomingFile file;
            lock (filesLock)
            {
                if (!incomingFiles.TryGetValue(frame.Key, out file))
                {
                    return;
                }
                _ = incomingFiles.Remove(frame.Key);
            }

            file.Discard();
            owner.ReportError(new IOException($"The sender stopped sending '{file.Name}': {FileTransferProtocol.GetText(frame, 0)}"));
        }

        private void Deliver(byte[] data, int offset, int count)
        {
            if (count <= 0)
            {
                return;
            }

            try
            {
                owner.DeliverData(socket, offset == 0 && count == data.Length ? data : Slice(data, offset, count));
            }
            catch (Exception ex)
            {
                // E.g. data that cannot be decrypted, or a DataArrived handler that threw: the frames after it still count.
                owner.ReportError(ex);
            }
        }

        private static FileStream CreateUniqueFile(string directory, string fileName, out string path)
        {
            var stem = Path.GetFileNameWithoutExtension(fileName);
            var extension = Path.GetExtension(fileName);
            for (var i = 0; ; i++)
            {
                path = Path.Combine(directory, i == 0 ? fileName : $"{stem} ({i}){extension}");
                try
                {
                    return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                }
                catch (IOException) when (i < 10000 && (File.Exists(path) || Directory.Exists(path)))
                {
                    // Taken: try the next number.
                }
            }
        }

        /// <summary>
        /// Returns the length of the longest end of <paramref name="data"/> (from <paramref name="offset"/>) that is a beginning of the magic.
        /// </summary>
        private static int PartialMagicLength(byte[] data, int offset)
        {
            var magic = FileTransferProtocol.Magic;
            for (var length = Math.Min(magic.Length - 1, data.Length - offset); length > 0; length--)
            {
                if (Matches(data, data.Length - length, magic, length))
                {
                    return length;
                }
            }
            return 0;
        }

        private static int IndexOf(byte[] data, byte[] value, int startIndex)
        {
            var first = value[0];
            for (var i = Array.IndexOf(data, first, startIndex); i >= 0 && i <= data.Length - value.Length; i = Array.IndexOf(data, first, i + 1))
            {
                if (Matches(data, i, value, value.Length))
                {
                    return i;
                }
            }
            return Constants.NotFound;
        }

        private static bool Matches(byte[] data, int offset, byte[] value, int length)
        {
            for (var i = 0; i < length; i++)
            {
                if (data[offset + i] != value[i])
                {
                    return false;
                }
            }
            return true;
        }

        private static byte[] Slice(byte[] data, int offset, int count)
        {
            var result = new byte[count];
            Buffer.BlockCopy(data, offset, result, 0, count);
            return result;
        }

        private static byte[] Concat(byte[] first, byte[] second)
        {
            var result = new byte[first.Length + second.Length];
            Buffer.BlockCopy(first, 0, result, 0, first.Length);
            Buffer.BlockCopy(second, 0, result, first.Length, second.Length);
            return result;
        }
    }
}
