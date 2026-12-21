using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace Mtf.Network.Services
{
    internal enum FileFrameKind : byte
    {
        Start = 1,
        Data = 2,
        End = 3,
        Abort = 4
    }

    /// <summary>
    /// One decoded file transfer frame. <see cref="Data"/> holds the kind specific part of the payload, starting at
    /// <see cref="DataOffset"/>.
    /// </summary>
    internal sealed class FileFrame
    {
        public FileFrameKind Kind { get; set; }

        public Guid TransferId { get; set; }

        public int FileIndex { get; set; }

        public byte[] Data { get; set; }

        public int DataOffset { get; set; }

        public int DataLength => Data.Length - DataOffset;

        public string Key => FileTransferProtocol.GetKey(TransferId, FileIndex);
    }

    /// <summary>
    /// Frames that carry files over a connection that also carries ordinary data.
    /// <para>A frame is <see cref="Magic"/>, the length of the body (Int32) and the body. The body is one or more blocks
    /// (Int32 length + bytes), each encrypted on its own, because an RSA cipher can encrypt only a few hundred bytes at
    /// once. The decrypted blocks joined are the payload: kind (byte), transfer id (16 bytes), file index (Int32) and
    /// the data of the kind:</para>
    /// <list type="bullet">
    /// <item><description>Start: file count (Int32), file length (Int64), file name (UTF-8).</description></item>
    /// <item><description>Data: the next part of the file.</description></item>
    /// <item><description>End: nothing.</description></item>
    /// <item><description>Abort: the reason (UTF-8); the receiver deletes what it got of the file.</description></item>
    /// </list>
    /// All numbers are little-endian.
    /// </summary>
    internal static class FileTransferProtocol
    {
        /// <summary>
        /// Starts every frame. It contains 0xFE, which never occurs in UTF-8 text, so text messages cannot contain it.
        /// </summary>
        public static readonly byte[] Magic = { 0x01, 0xFE, (byte)'M', (byte)'T', (byte)'F', (byte)'-', (byte)'F', (byte)'I', (byte)'L', (byte)'E' };

        public static readonly int HeaderLength = Magic.Length + sizeof(int);

        /// <summary>
        /// The part of a file one frame carries.
        /// </summary>
        public const int ChunkSize = 64 * 1024;

        /// <summary>
        /// A header announcing a longer body is taken for ordinary data that happens to contain the magic.
        /// </summary>
        public const int MaxBodyLength = 16 * 1024 * 1024;

        /// <summary>
        /// How long the receiver waits for the rest of a magic whose beginning ended a read, before it passes the bytes on
        /// as ordinary data. The sender writes a frame with one Send call, so its rest is normally already on the way.
        /// </summary>
        public const int UndecidedTailWaitMicroseconds = 100 * 1000;

        private const int PayloadHeaderLength = 1 + 16 + sizeof(int);
        private const int StartDataHeaderLength = sizeof(int) + sizeof(long);

        public static string GetKey(Guid transferId, int fileIndex)
        {
            return transferId.ToString("N", CultureInfo.InvariantCulture) + ":" + fileIndex.ToString(CultureInfo.InvariantCulture);
        }

        public static byte[] CreateStartFrame(Guid transferId, int fileIndex, int fileCount, long fileLength, string fileName, MultiCipherEncryptionHandler encryptionHandler)
        {
            var name = Encoding.UTF8.GetBytes(fileName ?? String.Empty);
            var data = new byte[StartDataHeaderLength + name.Length];
            WriteInt32(data, 0, fileCount);
            WriteInt64(data, sizeof(int), fileLength);
            Buffer.BlockCopy(name, 0, data, StartDataHeaderLength, name.Length);
            return CreateFrame(FileFrameKind.Start, transferId, fileIndex, data, 0, data.Length, encryptionHandler);
        }

        public static byte[] CreateAbortFrame(Guid transferId, int fileIndex, string reason, MultiCipherEncryptionHandler encryptionHandler)
        {
            var data = Encoding.UTF8.GetBytes(reason ?? String.Empty);
            return CreateFrame(FileFrameKind.Abort, transferId, fileIndex, data, 0, data.Length, encryptionHandler);
        }

        public static byte[] CreateFrame(FileFrameKind kind, Guid transferId, int fileIndex, byte[] data, int offset, int count, MultiCipherEncryptionHandler encryptionHandler)
        {
            var payload = new byte[PayloadHeaderLength + count];
            payload[0] = (byte)kind;
            Buffer.BlockCopy(transferId.ToByteArray(), 0, payload, 1, 16);
            WriteInt32(payload, 17, fileIndex);
            if (count > 0)
            {
                Buffer.BlockCopy(data, offset, payload, PayloadHeaderLength, count);
            }

            var blockSize = encryptionHandler?.GetMaxEncryptBlockSize() ?? Int32.MaxValue;
            using (var frame = new MemoryStream())
            {
                frame.Write(Magic, 0, Magic.Length);
                frame.Write(new byte[sizeof(int)], 0, sizeof(int)); // body length, filled in below

                var lengthBytes = new byte[sizeof(int)];
                for (var position = 0; position < payload.Length; position += blockSize)
                {
                    var block = payload;
                    var blockLength = Math.Min(blockSize, payload.Length - position);
                    if (blockLength != payload.Length)
                    {
                        block = new byte[blockLength];
                        Buffer.BlockCopy(payload, position, block, 0, blockLength);
                    }

                    var encrypted = encryptionHandler == null ? block : encryptionHandler.Encrypt(block);
                    WriteInt32(lengthBytes, 0, encrypted.Length);
                    frame.Write(lengthBytes, 0, lengthBytes.Length);
                    frame.Write(encrypted, 0, encrypted.Length);
                }

                var bodyLength = frame.Length - HeaderLength;
                if (bodyLength > MaxBodyLength)
                {
                    throw new InvalidOperationException($"The encrypted file frame is longer than {MaxBodyLength} bytes.");
                }

                var result = frame.ToArray();
                WriteInt32(result, Magic.Length, (int)bodyLength);
                return result;
            }
        }

        /// <summary>
        /// Decrypts and decodes a frame body. Throws <see cref="InvalidDataException"/> if it is malformed.
        /// </summary>
        public static FileFrame ParseBody(byte[] body, MultiCipherEncryptionHandler decryptionHandler)
        {
            var payload = Decrypt(body, decryptionHandler);
            if (payload.Length < PayloadHeaderLength || payload[0] < (byte)FileFrameKind.Start || payload[0] > (byte)FileFrameKind.Abort)
            {
                throw new InvalidDataException("Invalid file transfer frame.");
            }

            var transferId = new byte[16];
            Buffer.BlockCopy(payload, 1, transferId, 0, transferId.Length);
            var frame = new FileFrame
            {
                Kind = (FileFrameKind)payload[0],
                TransferId = new Guid(transferId),
                FileIndex = ReadInt32(payload, 17),
                Data = payload,
                DataOffset = PayloadHeaderLength
            };

            if (frame.Kind == FileFrameKind.Start && frame.DataLength < StartDataHeaderLength)
            {
                throw new InvalidDataException("Invalid file transfer start frame.");
            }
            return frame;
        }

        public static int GetFileCount(FileFrame startFrame)
        {
            return ReadInt32(startFrame.Data, startFrame.DataOffset);
        }

        public static long GetFileLength(FileFrame startFrame)
        {
            return ReadInt64(startFrame.Data, startFrame.DataOffset + sizeof(int));
        }

        public static string GetText(FileFrame frame, int skip)
        {
            return Encoding.UTF8.GetString(frame.Data, frame.DataOffset + skip, frame.DataLength - skip);
        }

        public static string GetFileName(FileFrame startFrame)
        {
            return GetText(startFrame, StartDataHeaderLength);
        }

        public static int ReadInt32(byte[] data, int offset)
        {
            return data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24);
        }

        private static byte[] Decrypt(byte[] body, MultiCipherEncryptionHandler decryptionHandler)
        {
            using (var payload = new MemoryStream(body.Length))
            {
                var position = 0;
                while (position < body.Length)
                {
                    if (body.Length - position < sizeof(int))
                    {
                        throw new InvalidDataException("Truncated file transfer block.");
                    }

                    var blockLength = ReadInt32(body, position);
                    position += sizeof(int);
                    if (blockLength <= 0 || blockLength > body.Length - position)
                    {
                        throw new InvalidDataException("Invalid file transfer block length.");
                    }

                    var block = new byte[blockLength];
                    Buffer.BlockCopy(body, position, block, 0, blockLength);
                    position += blockLength;

                    var decrypted = decryptionHandler == null ? block : decryptionHandler.Decrypt(block);
                    payload.Write(decrypted, 0, decrypted.Length);
                }
                return payload.ToArray();
            }
        }

        private static long ReadInt64(byte[] data, int offset)
        {
            return (uint)ReadInt32(data, offset) | ((long)ReadInt32(data, offset + sizeof(int)) << 32);
        }

        private static void WriteInt32(byte[] data, int offset, int value)
        {
            data[offset] = (byte)value;
            data[offset + 1] = (byte)(value >> 8);
            data[offset + 2] = (byte)(value >> 16);
            data[offset + 3] = (byte)(value >> 24);
        }

        private static void WriteInt64(byte[] data, int offset, long value)
        {
            WriteInt32(data, offset, (int)value);
            WriteInt32(data, offset + sizeof(int), (int)(value >> 32));
        }
    }
}
