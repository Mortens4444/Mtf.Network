using Mtf.Cryptography.Interfaces;
using Mtf.Network.EventArg;
using Mtf.Network.Services;
using System;
using System.IO;
using System.Net.Sockets;
using System.Threading;

namespace Mtf.Network
{
    /// <summary>
    /// Receives the frame stream sent by <see cref="ImageCaptureServer"/> and raises <see cref="FrameArrived"/> for each
    /// complete image. PNG frames are delimited by their signature and IEND chunk; WebP frames are self-delimiting
    /// (the RIFF header carries the payload length) so no end-marker scan is needed for them.
    /// </summary>
    public class VideoCaptureClient : IDisposable
    {
        public int BufferSize { get; set; } = Constants.ImageBufferSize;

        /// <summary>
        /// Upper bound for a single frame. A RIFF header announcing more than this is treated as a false match and skipped.
        /// </summary>
        public int MaxFrameLength { get; set; } = 64 * 1024 * 1024;

        private readonly string serverIp;
        private readonly ushort serverPort;
        private readonly AddressFamily addressFamily;
        private readonly SocketType socketType;
        private readonly ProtocolType protocolType;
        private readonly ICipher[] ciphers;

        /// <summary>
        /// How much one read from the connection may return. Larger reads mean fewer, cheaper rounds of frame parsing.
        /// </summary>
        internal const int ReadSize = 64 * 1024;

        private MemoryStream receiveBuffer;
        private long processedPosition;

        /// <summary>
        /// Where the search for the end of an incomplete PNG frame goes on, so that every read does not search the
        /// whole frame again. Zero: from the beginning of the frame.
        /// </summary>
        private long pngEndSearchPosition;
        private Client client;
        private int started;
        private bool disposed;

        public event EventHandler<FrameArrivedEventArgs> FrameArrived;
        public event EventHandler<ExceptionEventArgs> ErrorOccurred;

        private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        private static readonly byte[] PngEndMarker = { 0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82 }; // IEND chunk type + CRC
        private static readonly byte[] RiffSignature = { (byte)'R', (byte)'I', (byte)'F', (byte)'F' };

        private enum FrameKind
        {
            None,
            Png,
            WebP
        }

        public VideoCaptureClient(string serverIp, int serverPort, AddressFamily addressFamily = AddressFamily.InterNetwork,
            SocketType socketType = SocketType.Stream, ProtocolType protocolType = ProtocolType.Tcp, params ICipher[] ciphers)
        {
            if (String.IsNullOrWhiteSpace(serverIp))
            {
                throw new ArgumentException("Server IP cannot be null or empty.", nameof(serverIp));
            }

            if (serverPort < 1 || serverPort > 65535)
            {
                throw new ArgumentOutOfRangeException(nameof(serverPort), "Server port must be between 1 and 65535.");
            }

            this.serverIp = serverIp == "0.0.0.0" ? "localhost" : serverIp;
            this.serverPort = (ushort)serverPort;
            this.addressFamily = addressFamily;
            this.socketType = socketType;
            this.protocolType = protocolType;
            this.ciphers = ciphers;

            receiveBuffer = new MemoryStream(BufferSize);
        }

        public void Start(int timeout = Constants.SocketConnectionTimeout)
        {
            if (Interlocked.Exchange(ref started, 1) == 0)
            {
                client = new Client(serverIp, serverPort, addressFamily, socketType, protocolType, ciphers)
                {
                    Timeout = timeout,
                    BufferSize = ReadSize
                };
                client.DataArrived += ClientDataArrivedEventHandler;
                SocketConfigurator.SetBufferSize(client.Socket, BufferSize);
                try
                {
                    client.Connect();
                }
                catch
                {
                    // Not started: a later Start() tries again.
                    client.DataArrived -= ClientDataArrivedEventHandler;
                    client.Dispose();
                    client = null;
                    _ = Interlocked.Exchange(ref started, 0);
                    throw;
                }
            }
        }

        public void Stop()
        {
            if (client != null && Interlocked.Exchange(ref started, 0) == 1)
            {
                client.DataArrived -= ClientDataArrivedEventHandler;
                client.Disconnect();
                client.Dispose();
                client = null;
            }

            receiveBuffer?.Dispose();
            receiveBuffer = new MemoryStream(BufferSize);
            processedPosition = 0;
            pngEndSearchPosition = 0;
        }

        private void ClientDataArrivedEventHandler(object sender, DataArrivedEventArgs e)
        {
            ProcessReceivedBytes(e.Data);
        }

        /// <summary>
        /// Appends what the connection delivered and raises <see cref="FrameArrived"/> for every frame completed by it.
        /// </summary>
        internal void ProcessReceivedBytes(byte[] data)
        {
            if (data == null || data.Length == 0)
            {
                return;
            }

            try
            {
                var originalPosition = receiveBuffer.Position;
                _ = receiveBuffer.Seek(0, SeekOrigin.End);
                receiveBuffer.Write(data, 0, data.Length);
                receiveBuffer.Position = originalPosition;

                ProcessBuffer();
            }
            catch (Exception ex)
            {
                OnErrorOccurred(ex);
                CompactBuffer(receiveBuffer.Length);
            }
        }

        private void ProcessBuffer()
        {
            var buffer = receiveBuffer.GetBuffer();
            var bufferLength = receiveBuffer.Length;

            while (true)
            {
                var start = FindFrameStart(buffer, bufferLength, processedPosition, out var kind);
                if (start == -1)
                {
                    break;
                }

                // What came before the frame (e.g. a text message of the server) is not needed any more.
                processedPosition = start;

                long frameEnd;
                if (kind == FrameKind.WebP)
                {
                    if (start + FrameDecoder.WebPHeaderSize > bufferLength)
                    {
                        break; // header not complete yet
                    }

                    var frameLength = FrameDecoder.GetWebPLength(buffer, (int)start, (int)(bufferLength - start));
                    if (frameLength < FrameDecoder.WebPHeaderSize || frameLength > MaxFrameLength)
                    {
                        OnErrorOccurred(new InvalidDataException($"Invalid WebP frame length {frameLength} at position {start}."));
                        processedPosition = start + RiffSignature.Length;
                        continue;
                    }

                    frameEnd = start + frameLength;
                    if (frameEnd > bufferLength)
                    {
                        break; // wait for the rest of the frame
                    }
                }
                else
                {
                    var searchFrom = Math.Max(start + PngSignature.Length, pngEndSearchPosition);
                    var end = FindSequence(buffer, bufferLength, searchFrom, PngEndMarker);
                    if (end == -1)
                    {
                        if (bufferLength - start > MaxFrameLength)
                        {
                            OnErrorOccurred(new InvalidDataException($"The PNG frame at position {start} has no end within {MaxFrameLength} bytes."));
                            processedPosition = start + PngSignature.Length;
                            pngEndSearchPosition = 0;
                            continue;
                        }

                        // The end marker may begin in the last bytes and go on in the next read.
                        pngEndSearchPosition = Math.Max(searchFrom, bufferLength - PngEndMarker.Length + 1);
                        break;
                    }

                    pngEndSearchPosition = 0;
                    frameEnd = end + PngEndMarker.Length;
                }

                var length = frameEnd - start;
                var frameData = new byte[length];
                Buffer.BlockCopy(buffer, (int)start, frameData, 0, (int)length);
                processedPosition = frameEnd;
                OnFrameArrived(frameData);
            }

            CompactBuffer(processedPosition);
        }

        /// <summary>
        /// Finds the earliest PNG or RIFF/WEBP signature at or after <paramref name="offset"/>, in one pass over the buffer.
        /// A "RIFF" whose form type is not yet in the buffer is reported as a (possible) WebP start so the caller waits for more data.
        /// </summary>
        private static long FindFrameStart(byte[] buffer, long length, long offset, out FrameKind kind)
        {
            for (var i = offset; i < length; i++)
            {
                var b = buffer[i];
                if (b == PngSignature[0])
                {
                    if (Matches(buffer, length, i, PngSignature))
                    {
                        kind = FrameKind.Png;
                        return i;
                    }
                }
                else if (b == RiffSignature[0] && Matches(buffer, length, i, RiffSignature)
                    && (i + FrameDecoder.WebPHeaderSize > length || FrameDecoder.IsWebP(buffer, (int)i, FrameDecoder.WebPHeaderSize)))
                {
                    kind = FrameKind.WebP;
                    return i;
                }
            }

            kind = FrameKind.None;
            return -1;
        }

        private static bool Matches(byte[] buffer, long length, long offset, byte[] pattern)
        {
            if (offset + pattern.Length > length)
            {
                return false;
            }

            for (var j = 0; j < pattern.Length; j++)
            {
                if (buffer[offset + j] != pattern[j])
                {
                    return false;
                }
            }
            return true;
        }

        private void CompactBuffer(long bytesToRemove)
        {
            if (bytesToRemove <= 0)
            {
                return;
            }

            var buffer = receiveBuffer.GetBuffer();
            var bufferLength = receiveBuffer.Length;
            var remainingLength = bufferLength - bytesToRemove;

            if (remainingLength > 0)
            {
                Buffer.BlockCopy(buffer, (int)bytesToRemove, buffer, 0, (int)remainingLength);
            }

            receiveBuffer.SetLength(remainingLength);
            receiveBuffer.Position = remainingLength;
            processedPosition = 0;
            pngEndSearchPosition = Math.Max(0, pngEndSearchPosition - bytesToRemove);
        }

        private static int FindSequence(byte[] buffer, long length, long offset, byte[] pattern)
        {
            if (pattern == null || pattern.Length == 0 || buffer == null || length == 0 || offset >= length)
            {
                return -1;
            }

            var maxIndex = length - pattern.Length;
            for (var i = offset; i <= maxIndex; i++)
            {
                if (buffer[i] != pattern[0])
                {
                    continue;
                }

                var match = true;
                for (var j = 1; j < pattern.Length; j++)
                {
                    if (buffer[i + j] != pattern[j])
                    {
                        match = false;
                        break;
                    }
                }

                if (match)
                {
                    return (int)i;
                }
            }
            return -1;
        }

        protected void OnErrorOccurred(Exception exception)
        {
            ErrorOccurred?.Invoke(this, new ExceptionEventArgs(exception));
        }

        protected virtual void OnFrameArrived(byte[] fullImageData)
        {
            try
            {
                var image = FrameDecoder.Decode(fullImageData);
                FrameArrived?.Invoke(this, new FrameArrivedEventArgs(image));
            }
            catch (ArgumentException ex)
            {
                OnErrorOccurred(new InvalidDataException("Failed to load image from received data.", ex));
            }
            catch (Exception ex)
            {
                OnErrorOccurred(ex);
            }
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (!disposed)
            {
                if (disposing)
                {
                    Stop();
                    receiveBuffer?.Dispose();
                }
                disposed = true;
            }
        }

        ~VideoCaptureClient()
        {
            Dispose(false);
        }
    }
}
