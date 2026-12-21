using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Mtf.Network.Services
{
    internal enum FileFrameKind : byte
    {
        Start = 1,
        Data = 2,
        End = 3,
        Abort = 4,
        ChallengeRequest = 5,
        Challenge = 6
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
    /// The parts of a start frame.
    /// </summary>
    internal sealed class FileStartInfo
    {
        public int FileCount { get; set; }

        public long FileLength { get; set; }

        public string FileName { get; set; }

        public byte[] Signature { get; set; }
    }

    /// <summary>
    /// Frames that carry files over a connection that also carries ordinary data.
    /// <para>A frame is <see cref="Magic"/>, the length of the body (Int32) and the body. The body is one or more blocks
    /// (Int32 length + bytes), each encrypted on its own, because an RSA cipher can encrypt only a few hundred bytes at
    /// once. The decrypted blocks joined are the payload: kind (byte), transfer id (16 bytes), file index (Int32) and
    /// the data of the kind:</para>
    /// <list type="bullet">
    /// <item><description>ChallengeRequest (sender to receiver, before signed files): nothing.</description></item>
    /// <item><description>Challenge (the answer): <see cref="NonceLength"/> random bytes, valid for this transfer on this connection only.</description></item>
    /// <item><description>Start: file count (Int32), file length (Int64), length of the name (Int32), file name (UTF-8), signature (the rest; empty if unsigned).</description></item>
    /// <item><description>Data: the next part of the file.</description></item>
    /// <item><description>End: signature (empty if unsigned).</description></item>
    /// <item><description>Abort: the reason (UTF-8); the receiver deletes what it got of the file.</description></item>
    /// </list>
    /// All numbers are little-endian. A signature is RSA PKCS#1 v1.5 with SHA-256 over <see cref="GetStartSignedData"/>
    /// or <see cref="GetEndSignedData"/>; both contain the challenge, so a recorded transfer cannot be played again.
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
        public const int MaxBodyLength = 4 * 1024 * 1024;

        /// <summary>
        /// Files one connection may be receiving at the same time; SendFiles sends them one after the other.
        /// </summary>
        public const int MaxIncomingFiles = 16;

        /// <summary>
        /// How long the receiver waits for the rest of a magic whose beginning ended a read, before it passes the bytes on
        /// as ordinary data. The sender writes a frame with one Send call, so its rest is normally already on the way.
        /// </summary>
        public const int UndecidedTailWaitMilliseconds = 100;

        public const int UndecidedTailWaitMicroseconds = UndecidedTailWaitMilliseconds * 1000;

        public const int NonceLength = 32;

        /// <summary>
        /// How long a sender of signed files waits for the receiver's challenge.
        /// </summary>
        public const int ChallengeTimeoutMilliseconds = 10 * 1000;

        /// <summary>
        /// Challenges a receiver keeps per connection; the oldest is dropped when a new one would exceed it.
        /// </summary>
        public const int MaxPendingChallenges = 16;

        private const int PayloadHeaderLength = 1 + 16 + sizeof(int);
        private const int StartDataHeaderLength = sizeof(int) + sizeof(long) + sizeof(int);

        private static readonly byte[] StartSignatureLabel = Encoding.ASCII.GetBytes("Mtf.Network file start v1");
        private static readonly byte[] EndSignatureLabel = Encoding.ASCII.GetBytes("Mtf.Network file end v1");

        public static string GetKey(Guid transferId, int fileIndex)
        {
            return transferId.ToString("N", CultureInfo.InvariantCulture) + ":" + fileIndex.ToString(CultureInfo.InvariantCulture);
        }

        public static byte[] CreateStartFrame(Guid transferId, int fileIndex, int fileCount, long fileLength, string fileName, byte[] signature, MultiCipherEncryptionHandler encryptionHandler)
        {
            var name = Encoding.UTF8.GetBytes(fileName ?? String.Empty);
            signature = signature ?? Array.Empty<byte>();
            var data = new byte[StartDataHeaderLength + name.Length + signature.Length];
            WriteInt32(data, 0, fileCount);
            WriteInt64(data, sizeof(int), fileLength);
            WriteInt32(data, sizeof(int) + sizeof(long), name.Length);
            Buffer.BlockCopy(name, 0, data, StartDataHeaderLength, name.Length);
            Buffer.BlockCopy(signature, 0, data, StartDataHeaderLength + name.Length, signature.Length);
            return CreateFrame(FileFrameKind.Start, transferId, fileIndex, data, 0, data.Length, encryptionHandler);
        }

        public static byte[] CreateEndFrame(Guid transferId, int fileIndex, byte[] signature, MultiCipherEncryptionHandler encryptionHandler)
        {
            signature = signature ?? Array.Empty<byte>();
            return CreateFrame(FileFrameKind.End, transferId, fileIndex, signature, 0, signature.Length, encryptionHandler);
        }

        public static byte[] CreateAbortFrame(Guid transferId, int fileIndex, string reason, MultiCipherEncryptionHandler encryptionHandler)
        {
            var data = Encoding.UTF8.GetBytes(reason ?? String.Empty);
            return CreateFrame(FileFrameKind.Abort, transferId, fileIndex, data, 0, data.Length, encryptionHandler);
        }

        public static byte[] CreateChallengeRequestFrame(Guid transferId, MultiCipherEncryptionHandler encryptionHandler)
        {
            return CreateFrame(FileFrameKind.ChallengeRequest, transferId, 0, Array.Empty<byte>(), 0, 0, encryptionHandler);
        }

        public static byte[] CreateChallengeFrame(Guid transferId, byte[] nonce, MultiCipherEncryptionHandler encryptionHandler)
        {
            return CreateFrame(FileFrameKind.Challenge, transferId, 0, nonce, 0, nonce.Length, encryptionHandler);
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
            if (payload.Length < PayloadHeaderLength || payload[0] < (byte)FileFrameKind.Start || payload[0] > (byte)FileFrameKind.Challenge)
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

            if (frame.Kind == FileFrameKind.Start)
            {
                var nameLength = frame.DataLength < StartDataHeaderLength ? -1 : ReadInt32(payload, frame.DataOffset + sizeof(int) + sizeof(long));
                if (nameLength < 0 || nameLength > frame.DataLength - StartDataHeaderLength)
                {
                    throw new InvalidDataException("Invalid file transfer start frame.");
                }
            }
            else if (frame.Kind == FileFrameKind.Challenge && frame.DataLength != NonceLength)
            {
                throw new InvalidDataException("Invalid file transfer challenge.");
            }
            return frame;
        }

        public static FileStartInfo ReadStart(FileFrame startFrame)
        {
            var offset = startFrame.DataOffset;
            var nameLength = ReadInt32(startFrame.Data, offset + sizeof(int) + sizeof(long));
            var nameOffset = offset + StartDataHeaderLength;
            var signatureOffset = nameOffset + nameLength;
            return new FileStartInfo
            {
                FileCount = ReadInt32(startFrame.Data, offset),
                FileLength = ReadInt64(startFrame.Data, offset + sizeof(int)),
                FileName = Encoding.UTF8.GetString(startFrame.Data, nameOffset, nameLength),
                Signature = Slice(startFrame.Data, signatureOffset, startFrame.Data.Length - signatureOffset)
            };
        }

        /// <summary>
        /// The kind specific data of the frame: the signature of an end frame, the nonce of a challenge.
        /// </summary>
        public static byte[] GetData(FileFrame frame)
        {
            return Slice(frame.Data, frame.DataOffset, frame.DataLength);
        }

        public static string GetText(FileFrame frame)
        {
            return Encoding.UTF8.GetString(frame.Data, frame.DataOffset, frame.DataLength);
        }

        public static byte[] GetStartSignedData(byte[] nonce, Guid transferId, int fileIndex, int fileCount, long fileLength, string fileName)
        {
            return GetSignedData(StartSignatureLabel, nonce, transferId, fileIndex, fileCount, fileLength, fileName, Array.Empty<byte>());
        }

        public static byte[] GetEndSignedData(byte[] nonce, Guid transferId, int fileIndex, int fileCount, long fileLength, string fileName, byte[] contentHash)
        {
            return GetSignedData(EndSignatureLabel, nonce, transferId, fileIndex, fileCount, fileLength, fileName, contentHash);
        }

        public static byte[] Sign(RSAParameters privateKey, byte[] data)
        {
            using (var rsa = CreateRsa(privateKey))
            {
                return rsa.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            }
        }

        /// <summary>
        /// Returns the key among <paramref name="publicKeys"/> that made <paramref name="signature"/>, or null.
        /// </summary>
        public static RSAParameters? FindSigner(IEnumerable<RSAParameters> publicKeys, byte[] data, byte[] signature)
        {
            if (signature == null || signature.Length == 0)
            {
                return null;
            }

            foreach (var publicKey in publicKeys)
            {
                if (Verify(publicKey, data, signature))
                {
                    return publicKey;
                }
            }
            return null;
        }

        public static bool Verify(RSAParameters publicKey, byte[] data, byte[] signature)
        {
            try
            {
                using (var rsa = CreateRsa(new RSAParameters { Modulus = publicKey.Modulus, Exponent = publicKey.Exponent }))
                {
                    return rsa.VerifyData(data, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                }
            }
            catch (CryptographicException)
            {
                return false;
            }
        }

        public static int ReadInt32(byte[] data, int offset)
        {
            return data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24);
        }

        private static RSA CreateRsa(RSAParameters parameters)
        {
#if NET462
            // RSA.Create() is an RSACryptoServiceProvider there, whose default provider may not sign with SHA-256.
            var rsa = new RSACng();
#else
            var rsa = RSA.Create();
#endif
            try
            {
                rsa.ImportParameters(parameters);
                return rsa;
            }
            catch
            {
                rsa.Dispose();
                throw;
            }
        }

        private static byte[] GetSignedData(byte[] label, byte[] nonce, Guid transferId, int fileIndex, int fileCount, long fileLength, string fileName, byte[] contentHash)
        {
            var name = Encoding.UTF8.GetBytes(fileName ?? String.Empty);
            using (var data = new MemoryStream())
            {
                var number = new byte[sizeof(long)];
                data.Write(label, 0, label.Length);
                data.Write(nonce, 0, nonce.Length);
                var id = transferId.ToByteArray();
                data.Write(id, 0, id.Length);
                WriteInt32(number, 0, fileIndex);
                data.Write(number, 0, sizeof(int));
                WriteInt32(number, 0, fileCount);
                data.Write(number, 0, sizeof(int));
                WriteInt64(number, 0, fileLength);
                data.Write(number, 0, sizeof(long));
                WriteInt32(number, 0, name.Length);
                data.Write(number, 0, sizeof(int));
                data.Write(name, 0, name.Length);
                data.Write(contentHash, 0, contentHash.Length);
                return data.ToArray();
            }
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

                    var block = Slice(body, position, blockLength);
                    position += blockLength;

                    var decrypted = decryptionHandler == null ? block : decryptionHandler.Decrypt(block);
                    payload.Write(decrypted, 0, decrypted.Length);
                }
                return payload.ToArray();
            }
        }

        private static byte[] Slice(byte[] data, int offset, int count)
        {
            var result = new byte[count];
            Buffer.BlockCopy(data, offset, result, 0, count);
            return result;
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
