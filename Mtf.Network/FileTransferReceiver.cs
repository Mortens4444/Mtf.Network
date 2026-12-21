using Mtf.Network.EventArg;
using Mtf.Network.Services;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Security;
using System.Security.Cryptography;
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
        private readonly Dictionary<Guid, Challenge> challenges = new Dictionary<Guid, Challenge>();
        private readonly List<Guid> challengeOrder = new List<Guid>();
        private bool closed;

        // Used only by the thread that reads the connection.
        private byte[] pending;
        private bool pendingUndecided;
        private byte[] frameBody;
        private int frameBodyLength;
        private int frameBodyFilled;

        /// <summary>
        /// Enough for a data frame of 64 KB encrypted with a 2048-bit RSA key.
        /// </summary>
        private const int InitialFrameBodyCapacity = 128 * 1024;

        /// <summary>
        /// A challenge this side sent: signed files of the transfer must contain its nonce, and each file index may start once.
        /// </summary>
        private sealed class Challenge
        {
            public byte[] Nonce { get; set; }

            public HashSet<int> StartedFiles { get; } = new HashSet<int>();
        }

        private sealed class IncomingFile
        {
            public Guid TransferId { get; set; }

            public int FileIndex { get; set; }

            public int FileCount { get; set; }

            public string Name { get; set; }

            public string Directory { get; set; }

            public string SafeName { get; set; }

            /// <summary>
            /// Where the file is written until it has arrived completely (and its signature has been checked).
            /// </summary>
            public string TempPath { get; set; }

            public long Length { get; set; }

            public long Received { get; set; }

            public FileStream Stream { get; set; }

            public HashAlgorithm Hash { get; set; }

            /// <summary>
            /// The trusted key that signed the start of the file; the end must be signed with it too. Null when no signature is required.
            /// </summary>
            public RSAParameters? Signer { get; set; }

            public byte[] Nonce { get; set; }

            /// <summary>
            /// Deletes what has been received of the file.
            /// </summary>
            public void Discard()
            {
                Hash.Dispose();
                try
                {
                    Stream.Dispose();
                    File.Delete(TempPath);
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

        /// <summary>
        /// The thread that is passing on what has been read from the connection, 0 if none. Waiting for an answer of the
        /// peer on that thread would block the reading of the answer.
        /// </summary>
        public int ReadingThreadId { get; set; }

        public void Process(byte[] data)
        {
            if (data == null || data.Length == 0)
            {
                return;
            }

            if (pending != null)
            {
                var held = pending;
                pending = null;
                if (pendingUndecided)
                {
                    pendingUndecided = false;
                    var partial = PartialMagicLength(held, 0);
                    if (MagicContinues(partial, data))
                    {
                        // The data before the magic is passed on as its own piece, as it was read.
                        Deliver(held, 0, held.Length - partial);
                        data = Concat(Slice(held, held.Length - partial, partial), data);
                    }
                    else
                    {
                        // Ordinary data: passed on as it was read, not joined with the next read (each read may have
                        // been encrypted on its own).
                        Deliver(held, 0, held.Length);
                    }
                }
                else
                {
                    data = Concat(held, data);
                }
            }

            var magic = FileTransferProtocol.Magic;
            var offset = 0;
            while (offset < data.Length)
            {
                if (frameBody != null)
                {
                    var count = Math.Min(frameBodyLength - frameBodyFilled, data.Length - offset);
                    EnsureFrameBodyCapacity(frameBodyFilled + count);
                    Buffer.BlockCopy(data, offset, frameBody, frameBodyFilled, count);
                    frameBodyFilled += count;
                    offset += count;
                    if (frameBodyFilled == frameBodyLength)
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

                // The buffer grows with what arrives: a header alone must not make the receiver allocate the most a
                // body may be.
                frameBody = new byte[Math.Min(bodyLength, InitialFrameBodyCapacity)];
                frameBodyLength = bodyLength;
                frameBodyFilled = 0;
                offset = start + FileTransferProtocol.HeaderLength;
            }
        }

        private void EnsureFrameBodyCapacity(int needed)
        {
            if (needed > frameBody.Length)
            {
                Array.Resize(ref frameBody, Math.Min(frameBodyLength, Math.Max(needed, frameBody.Length * 2)));
            }
        }

        /// <summary>
        /// Whether <paramref name="data"/> goes on with the rest of the magic whose first <paramref name="partial"/> bytes
        /// ended the previous read (as far as <paramref name="data"/> reaches).
        /// </summary>
        private static bool MagicContinues(int partial, byte[] data)
        {
            if (partial == 0)
            {
                return false;
            }

            var magic = FileTransferProtocol.Magic;
            var length = Math.Min(magic.Length - partial, data.Length);
            for (var i = 0; i < length; i++)
            {
                if (data[i] != magic[partial + i])
                {
                    return false;
                }
            }
            return true;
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

                // Handlers of the data run on the reading thread here too.
                var readingThreadId = ReadingThreadId;
                ReadingThreadId = Environment.CurrentManagedThreadId;
                try
                {
                    Deliver(data, 0, data.Length);
                }
                finally
                {
                    ReadingThreadId = readingThreadId;
                }
            }
        }

        /// <summary>
        /// Deletes the files that have not arrived completely and forgets the challenges. Frames processed afterwards are ignored.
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
                challenges.Clear();
                challengeOrder.Clear();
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
        /// Creates a new random challenge for a transfer: signed files of that transfer are accepted only if they were signed
        /// together with it. The oldest challenge is forgotten when there would be too many.
        /// </summary>
        internal byte[] IssueChallenge(Guid transferId)
        {
            var nonce = new byte[FileTransferProtocol.NonceLength];
            using (var random = RandomNumberGenerator.Create())
            {
                random.GetBytes(nonce);
            }

            lock (filesLock)
            {
                RemoveChallenge(transferId);
                while (challengeOrder.Count >= FileTransferProtocol.MaxPendingChallenges)
                {
                    RemoveChallenge(challengeOrder[0]);
                }
                challenges.Add(transferId, new Challenge { Nonce = nonce });
                challengeOrder.Add(transferId);
            }
            return nonce;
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
                case FileFrameKind.Abort:
                    AbortFile(frame);
                    break;
                case FileFrameKind.ChallengeRequest:
                    AnswerChallengeRequest(frame);
                    break;
                default:
                    owner.OnChallengeArrived(frame.TransferId, FileTransferProtocol.GetData(frame));
                    break;
            }
        }

        private void AnswerChallengeRequest(FileFrame frame)
        {
            // A side that does not receive files does not answer: the sender's SendFiles times out and says why.
            if (owner.ReceivedFilesDirectory == null)
            {
                return;
            }

            var nonce = IssueChallenge(frame.TransferId);
            try
            {
                owner.SendChallenge(socket, frame.TransferId, nonce);
            }
            catch (Exception ex) when (ex is SocketException || ex is ObjectDisposedException)
            {
                owner.ReportError(ex);
            }
        }

        private void StartFile(FileFrame frame)
        {
            var start = FileTransferProtocol.ReadStart(frame);
            if (start.FileCount < 1 || frame.FileIndex < 0 || frame.FileIndex >= start.FileCount || start.FileLength < 0)
            {
                owner.ReportError(new InvalidDataException($"Invalid file transfer start frame for '{start.FileName}'."));
                return;
            }

            var directory = owner.ReceivedFilesDirectory;
            if (String.IsNullOrEmpty(directory))
            {
                owner.ReportError(new InvalidOperationException($"'{start.FileName}' arrived, but {nameof(Communicator.ReceivedFilesDirectory)} is not set."));
                return;
            }

            var trustedSigners = owner.TrustedFileSigners;
            Exception error = null;
            lock (filesLock)
            {
                if (closed)
                {
                    return;
                }

                RSAParameters? signer = null;
                byte[] nonce = null;
                if (trustedSigners != null && trustedSigners.Count > 0)
                {
                    error = CheckStartSignature(frame, start, trustedSigners, out signer, out nonce);
                }

                if (error == null && !incomingFiles.ContainsKey(frame.Key) && incomingFiles.Count >= FileTransferProtocol.MaxIncomingFiles)
                {
                    // SendFiles sends one file at a time: so many files in progress at once is an attack on the file handles.
                    error = new InvalidDataException($"'{start.FileName}' was rejected: {FileTransferProtocol.MaxIncomingFiles} files are being received on this connection already.");
                }

                if (error == null)
                {
                    if (incomingFiles.TryGetValue(frame.Key, out var previous))
                    {
                        _ = incomingFiles.Remove(frame.Key);
                        previous.Discard();
                    }

                    HashAlgorithm hash = null;
                    try
                    {
                        _ = System.IO.Directory.CreateDirectory(directory);
                        var safeName = ToSafeFileName(start.FileName);
                        hash = SHA256.Create();
                        var stream = CreateTempFile(directory, safeName, out var tempPath);
                        incomingFiles.Add(frame.Key, new IncomingFile
                        {
                            TransferId = frame.TransferId,
                            FileIndex = frame.FileIndex,
                            FileCount = start.FileCount,
                            Name = start.FileName,
                            Directory = directory,
                            SafeName = safeName,
                            TempPath = tempPath,
                            Length = start.FileLength,
                            Stream = stream,
                            Hash = hash,
                            Signer = signer,
                            Nonce = nonce
                        });
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
                    {
                        hash?.Dispose();
                        error = ex;
                    }
                }
            }

            if (error != null)
            {
                owner.ReportError(error);
            }
        }

        /// <summary>
        /// Checks that the start of the file was signed by a trusted key together with this connection's challenge for the
        /// transfer, and that this file of the transfer has not started before. Must be called under the files lock.
        /// </summary>
        private SecurityException CheckStartSignature(FileFrame frame, FileStartInfo start, IReadOnlyCollection<RSAParameters> trustedSigners, out RSAParameters? signer, out byte[] nonce)
        {
            signer = null;
            nonce = null;
            if (!challenges.TryGetValue(frame.TransferId, out var challenge))
            {
                return new SecurityException($"'{start.FileName}' was rejected: it does not answer a challenge of this connection (unsigned, or sent again).");
            }
            if (challenge.StartedFiles.Contains(frame.FileIndex))
            {
                return new SecurityException($"'{start.FileName}' was rejected: this file of the transfer has already been sent once.");
            }

            var signedData = FileTransferProtocol.GetStartSignedData(challenge.Nonce, frame.TransferId, frame.FileIndex, start.FileCount, start.FileLength, start.FileName);
            signer = FileTransferProtocol.FindSigner(trustedSigners, signedData, start.Signature);
            if (!signer.HasValue)
            {
                return new SecurityException($"'{start.FileName}' was rejected: it is not signed by a trusted key.");
            }

            nonce = challenge.Nonce;
            _ = challenge.StartedFiles.Add(frame.FileIndex);
            if (challenge.StartedFiles.Count >= start.FileCount)
            {
                RemoveChallenge(frame.TransferId);
            }
            return null;
        }

        private void RemoveChallenge(Guid transferId)
        {
            if (challenges.Remove(transferId))
            {
                _ = challengeOrder.Remove(transferId);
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
                    _ = file.Hash.TransformBlock(frame.Data, frame.DataOffset, frame.DataLength, null, 0);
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

                    _ = file.Hash.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                    if (file.Signer.HasValue)
                    {
                        var signedData = FileTransferProtocol.GetEndSignedData(file.Nonce, file.TransferId, file.FileIndex, file.FileCount, file.Length, file.Name, file.Hash.Hash);
                        if (!FileTransferProtocol.Verify(file.Signer.Value, signedData, FileTransferProtocol.GetData(frame)))
                        {
                            throw new SecurityException($"'{file.Name}' was rejected: its content is not what the trusted key signed.");
                        }
                    }

                    file.Stream.Dispose();
                    file.Hash.Dispose();
                    var path = MoveToUniqueFile(file.TempPath, file.Directory, file.SafeName);
                    received = new FileReceivedEventArgs(socket, file.TransferId, file.FileIndex, file.FileCount, file.Name, path, file.Length);
                }
                catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException || ex is SecurityException)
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
            owner.ReportError(new IOException($"The sender stopped sending '{file.Name}': {FileTransferProtocol.GetText(frame)}"));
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

        private static FileStream CreateTempFile(string directory, string fileName, out string path)
        {
            for (var i = 0; ; i++)
            {
                var suffix = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture).Substring(0, 8);
                path = Path.Combine(directory, $"{fileName}.{suffix}.part");
                try
                {
                    return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                }
                catch (IOException) when (i < 100 && File.Exists(path))
                {
                    // Taken: try another suffix.
                }
            }
        }

        /// <summary>
        /// Gives the received file its name; a file that already exists is never overwritten: "name (1).ext" is tried next.
        /// </summary>
        private static string MoveToUniqueFile(string tempPath, string directory, string fileName)
        {
            var stem = Path.GetFileNameWithoutExtension(fileName);
            var extension = Path.GetExtension(fileName);
            for (var i = 0; ; i++)
            {
                var path = Path.Combine(directory, i == 0 ? fileName : $"{stem} ({i}){extension}");
                try
                {
                    File.Move(tempPath, path);
                    return path;
                }
                catch (IOException) when (i < 10000 && (File.Exists(path) || System.IO.Directory.Exists(path)))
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
