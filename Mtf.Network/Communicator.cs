using Microsoft.Extensions.Logging;
using Mtf.Cryptography.Interfaces;
using Mtf.Extensions;
using Mtf.Network.Commands;
using Mtf.Network.EventArg;
using Mtf.Network.Interfaces;
using Mtf.Network.Services;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Mtf.Network
{
    public partial class Communicator : Disposable, ICommunicator
    {
        public event EventHandler<DataArrivedEventArgs> DataArrived;
        public event EventHandler<ExceptionEventArgs> ErrorOccurred;
        public event EventHandler<MessageEventArgs> MessageSent;

        /// <summary>
        /// A file sent by the peer with SendFiles has been saved into <see cref="ReceivedFilesDirectory"/>.
        /// </summary>
        public event EventHandler<FileReceivedEventArgs> FileReceived;

        protected Action<ILogger, Communicator, string, Exception> LogErrorAction { get; }
        public MultiCipherEncryptionHandler MultiCipherEncryptionHandler { get; }

        public ILogger Logger { get; set; }
        public AddressFamily AddressFamily { get; private set; }
        public SocketType SocketType { get; private set; }
        public ProtocolType ProtocolType { get; private set; }
        public Socket Socket { get; set; }
        public Encoding Encoding { get; set; } = Encoding.UTF8;
        public ushort ListenerPortOfServer { get; set; }

        /// <summary>
        /// The folder where files sent by the peer with SendFiles are saved; <see cref="FileReceived"/> is raised for each
        /// of them. Receiving files is off while it is null: what the peer sends then arrives through
        /// <see cref="DataArrived"/>, file transfers included.
        /// </summary>
        public string ReceivedFilesDirectory { get; set; }

        /// <summary>
        /// The RSA key (with its private part) SendFiles signs the files with. The peer accepts them only if this key's
        /// public part is in its <see cref="TrustedFileSigners"/>. Null: files are sent unsigned.
        /// </summary>
        public RSAParameters? FileSigningKey { get; set; }

        /// <summary>
        /// The public keys of the senders whose files are accepted. When there is at least one, only files signed with one of
        /// them for this very connection and transfer are saved: unsigned files, files signed with another key, changed
        /// files and recorded transfers sent again are rejected through <see cref="ErrorOccurred"/> before anything of them
        /// is written under its own name. Null or empty: files are accepted unsigned.
        /// </summary>
        public IReadOnlyCollection<RSAParameters> TrustedFileSigners { get; set; }

        /// <summary>
        /// How much one read from the connection may return.
        /// </summary>
        protected internal int BufferSize { get; set; } = Constants.MaxBufferSize;

        private readonly ConcurrentDictionary<Guid, TaskCompletionSource<byte[]>> pendingChallenges = new ConcurrentDictionary<Guid, TaskCompletionSource<byte[]>>();

        /// <summary>
        /// The TLS streams of the connections wrapped in TLS; everything sent to such a socket goes through its stream.
        /// </summary>
        private readonly ConcurrentDictionary<Socket, TlsChannel> tlsChannels = new ConcurrentDictionary<Socket, TlsChannel>();

        /// <summary>
        /// Keeps the sends of several threads to one plain socket apart: a blocking send may go out in parts, and the
        /// library itself sends from the reading thread (challenge answers, keys) while a SendFiles may be running.
        /// A semaphore and not a lock: <see cref="SendNonBlockingAsync"/> waits for it without holding a thread.
        /// </summary>
        private readonly ConditionalWeakTable<Socket, SemaphoreSlim> sendLocks = new ConditionalWeakTable<Socket, SemaphoreSlim>();

        /// <summary>
        /// A TLS stream and the lock that keeps the writes of several threads apart (TLS cannot write twice at the same time).
        /// </summary>
        private sealed class TlsChannel
        {
            public TlsChannel(SslStream stream)
            {
                Stream = stream;
            }

            public SslStream Stream { get; }

            public SemaphoreSlim WriteLock { get; } = new SemaphoreSlim(1, 1);
        }

        public Communicator(AddressFamily addressFamily, SocketType socketType, ProtocolType protocolType, ushort listenerPortOfServer, params ICipher[] ciphers)
        {
            ListenerPortOfServer = listenerPortOfServer;
            AddressFamily = addressFamily;
            SocketType = socketType;
            ProtocolType = protocolType;
            MultiCipherEncryptionHandler = new MultiCipherEncryptionHandler(ciphers);
            LogErrorAction = LoggerMessage.Define<Communicator, string>(LogLevel.Error, new EventId(1, "SerialDevice"), "Error occurred in communicator: {Device}, {EventDetails}");
        }

        public bool Send(string message, bool appendNewLine = false)
        {
            var result = Send(Socket, message, appendNewLine);
            if (result)
            {
                OnMessageSent(message);
            }
            return result;
        }

        public async Task<bool> SendAsync(string message, bool appendNewLine = false)
        {
            var result = await SendAsync(Socket, message, appendNewLine).ConfigureAwait(false);
            if (result)
            {
                OnMessageSent(message);
            }
            return result;
        }

        public bool Send(byte[] bytes, bool appendNewLine = false)
        {
            try
            {
                // One send: the data and its line break are not split by a send of another thread.
                return Send(Socket, bytes, appendNewLine);
            }
            catch
            {
                return false;
            }
        }

        public Task<bool> SendAsync(byte[] bytes, bool appendNewLine = false)
        {
            return SendInBackground(Socket, bytes, appendNewLine);
        }

        public bool Send(Socket socket, string message, bool appendNewLine = false)
        {
            return Send(socket, ConvertMessageToData(message, appendNewLine));
        }

        public Task<bool> SendAsync(Socket socket, string message, bool appendNewLine = false)
        {
            // The line break is part of the data already.
            return SendInBackground(socket, ConvertMessageToData(message, appendNewLine), false);
        }

        /// <summary>
        /// Sends the bytes as one piece: sends of other threads to the same socket come before or after them, never
        /// in between.
        /// </summary>
        public bool Send(Socket socket, byte[] bytes, bool appendNewLine = false, bool encryptData = true)
        {
            var tls = GetTlsChannel(socket);
            if (tls != null)
            {
                return SendTls(tls, socket, bytes, appendNewLine, encryptData, GetEncryptionHandler(socket));
            }
            if (socket == null)
            {
                return SocketSendHelper.Send(null, bytes, null, appendNewLine, encryptData, Encoding, GetEncryptionHandler(null));
            }

            var sendLock = GetSendLock(socket);
            sendLock.Wait();
            try
            {
                return SocketSendHelper.Send(socket, bytes, socket, appendNewLine, encryptData, Encoding, GetEncryptionHandler(socket));
            }
            finally
            {
                _ = sendLock.Release();
            }
        }

        private SemaphoreSlim GetSendLock(Socket socket)
        {
            return sendLocks.GetValue(socket, _ => new SemaphoreSlim(1, 1));
        }

        /// <summary>
        /// Sends the bytes (encrypted) as one piece like <see cref="Send(Socket, byte[], bool, bool)"/>, never mixed with
        /// the sends of other threads, but without holding a thread while the peer is slow to take them.
        /// Asynchronous sends ignore <see cref="Socket.SendTimeout"/>, so it is enforced here: a send that has not
        /// finished in time closes the connection, which a send cut in the middle has made unusable anyway.
        /// </summary>
        /// <returns>False if the connection is not open, broke or timed out.</returns>
        internal async Task<bool> SendNonBlockingAsync(Socket socket, byte[] bytes, bool appendNewLine = false, bool encryptData = true)
        {
            if (bytes == null)
            {
                throw new ArgumentNullException(nameof(bytes), "Data to send cannot be null.");
            }
            if (socket == null)
            {
                return false;
            }

            var tls = GetTlsChannel(socket);
            var sendLock = tls?.WriteLock ?? GetSendLock(socket);
            await sendLock.WaitAsync().ConfigureAwait(false);
            try
            {
                int timeout;
                try
                {
                    if (!socket.Connected)
                    {
                        return false;
                    }
                    timeout = socket.SendTimeout;
                }
                catch (Exception ex) when (ex is ObjectDisposedException || ex is SocketException)
                {
                    return false;
                }

                var encryptionHandler = GetEncryptionHandler(socket);
                if (encryptData && encryptionHandler != null)
                {
                    bytes = encryptionHandler.Transform(bytes, true);
                }
                if (appendNewLine)
                {
                    // After the encryption, as Send() does.
                    var newLine = Encoding.GetBytes(Environment.NewLine);
                    var joined = new byte[bytes.Length + newLine.Length];
                    Buffer.BlockCopy(bytes, 0, joined, 0, bytes.Length);
                    Buffer.BlockCopy(newLine, 0, joined, bytes.Length, newLine.Length);
                    bytes = joined;
                }

                var send = tls != null ? WriteTlsAsync(tls.Stream, bytes) : SocketSendHelper.SendInternalAsync(socket, bytes);
                return await WaitForSendAsync(send, timeout, socket).ConfigureAwait(false);
            }
            finally
            {
                _ = sendLock.Release();
            }
        }

        private static async Task<bool> WriteTlsAsync(SslStream stream, byte[] bytes)
        {
            try
            {
                await stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
            {
                return false;
            }
        }

        /// <summary>
        /// Waits for the send at most <paramref name="timeoutMilliseconds"/> (zero or less: no limit). On timeout it
        /// closes the connection, the only way to end a pending send on every framework, and waits until the send gave up,
        /// so that the next send to the socket cannot start while this one is still pending.
        /// </summary>
        private static async Task<bool> WaitForSendAsync(Task<bool> send, int timeoutMilliseconds, Socket socket)
        {
            if (timeoutMilliseconds <= 0 || send.IsCompleted)
            {
                return await send.ConfigureAwait(false);
            }

            using (var timer = new CancellationTokenSource())
            {
                if (await Task.WhenAny(send, Task.Delay(timeoutMilliseconds, timer.Token)).ConfigureAwait(false) == send)
                {
                    timer.Cancel();
                    return await send.ConfigureAwait(false);
                }
            }

            socket.CloseSocket();
            _ = await send.ConfigureAwait(false);
            return false;
        }

        /// <summary>
        /// Sends with the integrity guarantees of <see cref="Send(Socket, byte[], bool, bool)"/>, without holding a thread
        /// while the data goes out. A broken connection gives false.
        /// </summary>
        private Task<bool> SendInBackground(Socket socket, byte[] bytes, bool appendNewLine)
        {
            if (bytes == null)
            {
                throw new ArgumentNullException(nameof(bytes), "Data to send cannot be null.");
            }

            return SendNonBlockingAsync(socket, bytes, appendNewLine);
        }

        /// <summary>
        /// Sends through the TLS stream of the connection, as one write: writes from several threads are not mixed.
        /// Returns false if the connection is not open or the TLS stream failed.
        /// </summary>
        private bool SendTls(TlsChannel tls, Socket socket, byte[] bytes, bool appendNewLine, bool encryptData, MultiCipherEncryptionHandler encryptionHandler)
        {
            if (bytes == null)
            {
                throw new ArgumentNullException(nameof(bytes), "Data to send cannot be null.");
            }
            if (socket?.Connected != true)
            {
                return false;
            }

            if (encryptData && encryptionHandler != null)
            {
                bytes = encryptionHandler.Transform(bytes, true);
            }
            if (appendNewLine)
            {
                var newLine = Encoding.GetBytes(Environment.NewLine);
                var joined = new byte[bytes.Length + newLine.Length];
                Buffer.BlockCopy(bytes, 0, joined, 0, bytes.Length);
                Buffer.BlockCopy(newLine, 0, joined, bytes.Length, newLine.Length);
                bytes = joined;
            }

            try
            {
                tls.WriteLock.Wait();
                try
                {
                    tls.Stream.Write(bytes, 0, bytes.Length);
                }
                finally
                {
                    _ = tls.WriteLock.Release();
                }
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
            {
                return false;
            }
        }

        internal void RegisterTlsStream(Socket socket, SslStream tls)
        {
            tlsChannels[socket] = new TlsChannel(tls);
        }

        /// <summary>
        /// Returns the TLS stream of the connection on <paramref name="socket"/>, or null if it is not wrapped in TLS.
        /// </summary>
        internal SslStream GetTlsStream(Socket socket)
        {
            return GetTlsChannel(socket)?.Stream;
        }

        private TlsChannel GetTlsChannel(Socket socket)
        {
            return socket != null && tlsChannels.TryGetValue(socket, out var tls) ? tls : null;
        }

        internal void CloseTlsStream(Socket socket)
        {
            if (socket != null && tlsChannels.TryRemove(socket, out var tls))
            {
                tls.Stream.Dispose();
            }
        }

        internal void CloseTlsStreams()
        {
            foreach (var socket in tlsChannels.Keys.ToList())
            {
                CloseTlsStream(socket);
            }
        }

        /// <summary>
        /// Returns the handler that encrypts data sent to <paramref name="socket"/>.
        /// </summary>
        protected virtual MultiCipherEncryptionHandler GetEncryptionHandler(Socket socket)
        {
            return MultiCipherEncryptionHandler;
        }

        protected void OnDataArrived(Socket socket, byte[] data)
        {
            data = MultiCipherEncryptionHandler.Transform(data, false);
            DataArrived?.Invoke(this, new DataArrivedEventArgs(socket, data));
        }

        protected void OnErrorOccurred(Exception exception)
        {
            ErrorOccurred?.Invoke(this, new ExceptionEventArgs(exception));
        }

        protected void OnMessageSent(string message)
        {
            MessageSent?.Invoke(this, new MessageEventArgs(message));
        }

        protected void OnFileReceived(FileReceivedEventArgs e)
        {
            FileReceived?.Invoke(this, e);
        }

        internal void DeliverData(Socket socket, byte[] data)
        {
            OnDataArrived(socket, data);
        }

        internal void ReportError(Exception exception)
        {
            OnErrorOccurred(exception);
        }

        internal void RaiseFileReceived(FileReceivedEventArgs e)
        {
            OnFileReceived(e);
        }

        /// <summary>
        /// Passes bytes read from <paramref name="socket"/> on: through the connection's file transfer receiver while
        /// receiving files is on or a frame is still in progress, straight to <see cref="DataArrived"/> otherwise.
        /// </summary>
        internal void ProcessReceivedData(Socket socket, FileTransferReceiver fileReceiver, byte[] data)
        {
            if (fileReceiver == null)
            {
                OnDataArrived(socket, data);
                return;
            }

            fileReceiver.ReadingThreadId = Environment.CurrentManagedThreadId;
            try
            {
                // A sender of signed files waits for the peer's challenge even when it does not receive files itself.
                if (ReceivedFilesDirectory == null && fileReceiver.IsIdle && pendingChallenges.IsEmpty)
                {
                    OnDataArrived(socket, data);
                }
                else
                {
                    fileReceiver.Process(data);
                }
            }
            finally
            {
                fileReceiver.ReadingThreadId = 0;
            }
        }

        /// <summary>
        /// Returns the file transfer receiver of the connection on <paramref name="socket"/>, if there is one.
        /// </summary>
        internal virtual FileTransferReceiver GetFileReceiver(Socket socket)
        {
            return null;
        }

        internal void OnChallengeArrived(Guid transferId, byte[] nonce)
        {
            if (pendingChallenges.TryGetValue(transferId, out var challenge))
            {
                _ = challenge.TrySetResult(nonce);
            }
        }

        /// <summary>
        /// Called by the reading of the connection, which must not wait for the send: on a server that would hold a
        /// thread pool thread for as long as a client that does not read lets it. The sender waits for the challenge
        /// and gives up after its timeout if it does not arrive.
        /// </summary>
        internal void SendChallenge(Socket socket, Guid transferId, byte[] nonce)
        {
            _ = SendNonBlockingAsync(socket, FileTransferProtocol.CreateChallengeFrame(transferId, nonce, GetEncryptionHandler(socket)), false, false);
        }

        /// <summary>
        /// When the last read ended with what may be the beginning of a file transfer frame, waits briefly for the rest
        /// and passes the bytes on as ordinary data if nothing follows.
        /// </summary>
        internal static void CompleteUndecidedTail(Socket socket, FileTransferReceiver fileReceiver)
        {
            if (fileReceiver != null && fileReceiver.HasUndecidedTail && !socket.Poll(FileTransferProtocol.UndecidedTailWaitMicroseconds, SelectMode.SelectRead))
            {
                fileReceiver.Flush();
            }
        }

        public bool SendFiles(params string[] filePaths)
        {
            return SendFiles(Socket, filePaths);
        }

        /// <summary>
        /// Sends the files to the peer on <paramref name="socket"/>, one after the other, in chunks of 64 KB. The peer saves
        /// them into its <see cref="ReceivedFilesDirectory"/> and raises <see cref="FileReceived"/> for each of them.
        /// Other data sent on the connection before, after or between the files reaches the peer's DataArrived as usual;
        /// a Send of another thread may come between two chunks but never cuts into one.
        /// </summary>
        /// <remarks>
        /// With <see cref="FileSigningKey"/> set the files are signed: first the peer is asked for a challenge, so do not call
        /// this from a handler of an event raised by the reading of the same connection (DataArrived, FileReceived), as the
        /// answer could not be read while the handler runs.
        /// </remarks>
        /// <returns>False if the connection is not open.</returns>
        /// <exception cref="FileNotFoundException">A file does not exist; nothing has been sent.</exception>
        /// <exception cref="TimeoutException">Signing: the peer did not answer, e.g. because it does not receive files.</exception>
        public bool SendFiles(Socket socket, IEnumerable<string> filePaths)
        {
            if (filePaths == null)
            {
                throw new ArgumentNullException(nameof(filePaths));
            }

            var files = filePaths.ToList();
            if (files.Count == 0)
            {
                throw new ArgumentException("There is no file to send.", nameof(filePaths));
            }
            foreach (var file in files)
            {
                if (!File.Exists(file))
                {
                    throw new FileNotFoundException("The file to send does not exist.", file);
                }
            }

            var signingKey = FileSigningKey;
            if (signingKey.HasValue && signingKey.Value.D == null)
            {
                throw new InvalidOperationException($"{nameof(FileSigningKey)} has no private part; it cannot sign.");
            }

            var transferId = Guid.NewGuid();
            var encryptionHandler = GetEncryptionHandler(socket);
            byte[] nonce = null;
            if (signingKey.HasValue)
            {
                nonce = RequestChallenge(socket, transferId, encryptionHandler);
                if (nonce == null)
                {
                    return false;
                }
            }

            for (var i = 0; i < files.Count; i++)
            {
                if (!SendFile(socket, encryptionHandler, transferId, i, files.Count, files[i], signingKey, nonce))
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// Asks the peer for the challenge the signatures of this transfer must contain. Returns null if the connection is not open.
        /// </summary>
        private byte[] RequestChallenge(Socket socket, Guid transferId, MultiCipherEncryptionHandler encryptionHandler)
        {
            var fileReceiver = GetFileReceiver(socket);
            if (fileReceiver == null)
            {
                throw new InvalidOperationException("Signed files can be sent only on a connection whose answers this side reads.");
            }
            if (fileReceiver.ReadingThreadId == Environment.CurrentManagedThreadId)
            {
                throw new InvalidOperationException("Signed files cannot be sent from a handler of an event raised by the reading of the same connection: the peer's answer could not be read. Send them from another thread.");
            }

            var challenge = new TaskCompletionSource<byte[]>();
            pendingChallenges[transferId] = challenge;
            try
            {
                if (!SendFileFrame(socket, FileTransferProtocol.CreateChallengeRequestFrame(transferId, encryptionHandler)))
                {
                    return null;
                }
                if (!challenge.Task.Wait(FileTransferProtocol.ChallengeTimeoutMilliseconds))
                {
                    throw new TimeoutException($"The peer did not answer the file transfer challenge within {FileTransferProtocol.ChallengeTimeoutMilliseconds} ms: it may not receive files ({nameof(ReceivedFilesDirectory)} not set).");
                }
                return challenge.Task.Result;
            }
            finally
            {
                _ = pendingChallenges.TryRemove(transferId, out _);
            }
        }

        private bool SendFile(Socket socket, MultiCipherEncryptionHandler encryptionHandler, Guid transferId, int fileIndex, int fileCount, string filePath, RSAParameters? signingKey, byte[] nonce)
        {
            using (var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var hash = SHA256.Create())
            {
                var length = stream.Length;
                var name = Path.GetFileName(filePath);
                var startSignature = signingKey.HasValue
                    ? FileTransferProtocol.Sign(signingKey.Value, FileTransferProtocol.GetStartSignedData(nonce, transferId, fileIndex, fileCount, length, name))
                    : null;
                if (!SendFileFrame(socket, FileTransferProtocol.CreateStartFrame(transferId, fileIndex, fileCount, length, name, startSignature, encryptionHandler)))
                {
                    return false;
                }

                var buffer = new byte[FileTransferProtocol.ChunkSize];
                var sent = 0L;
                try
                {
                    while (sent < length)
                    {
                        var read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, length - sent));
                        if (read == 0)
                        {
                            throw new EndOfStreamException($"'{filePath}' got shorter while it was being sent.");
                        }

                        if (!SendFileFrame(socket, FileTransferProtocol.CreateFrame(FileFrameKind.Data, transferId, fileIndex, buffer, 0, read, encryptionHandler)))
                        {
                            return false;
                        }
                        _ = hash.TransformBlock(buffer, 0, read, null, 0);
                        sent += read;
                    }
                }
                catch (IOException ex)
                {
                    // Let the peer delete the part it has received.
                    _ = SendFileFrame(socket, FileTransferProtocol.CreateAbortFrame(transferId, fileIndex, ex.Message, encryptionHandler));
                    throw;
                }

                _ = hash.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                var endSignature = signingKey.HasValue
                    ? FileTransferProtocol.Sign(signingKey.Value, FileTransferProtocol.GetEndSignedData(nonce, transferId, fileIndex, fileCount, length, name, hash.Hash))
                    : null;
                return SendFileFrame(socket, FileTransferProtocol.CreateEndFrame(transferId, fileIndex, endSignature, encryptionHandler));
            }
        }

        /// <summary>
        /// Sends a whole frame with one Send call.
        /// </summary>
        private bool SendFileFrame(Socket socket, byte[] frame)
        {
            return Send(socket, frame, false, false);
        }

        protected override void DisposeManagedResources()
        {
            // Close even when no longer connected (e.g. after Disconnect()), or the handle leaks.
            CloseTlsStreams();
            Socket.CloseSocket();
            Socket = null;
        }

        protected static string TransformMessage(string message, bool appendNewLine)
        {
            return appendNewLine ? String.Concat(message, Environment.NewLine) : message;
        }

        protected byte[] ConvertMessageToData(string message, bool appendNewLine)
        {
            var messageToSend = TransformMessage(message, appendNewLine);
            return Encoding.GetBytes(messageToSend);
        }

        public virtual void SendAsymmetricCiphersPublicKeys()
        {
            SendAsymmetricCiphersPublicKeys(Socket);
        }

        public void SendAsymmetricCiphersPublicKeys(Socket targetSocket)
        {
            foreach (var cipher in MultiCipherEncryptionHandler.Ciphers)
            {
                if (cipher is IAsymmetricCipher asymmetricCipher)
                {
                    SendPublicKey(targetSocket, asymmetricCipher);
                }
            }
        }

        protected void SendPublicKey(Socket targetSocket, IAsymmetricCipher cipher)
        {
            Send(targetSocket, CreatePublicKeyFrame(cipher), false, false);
        }

        /// <summary>
        /// Sends the public keys like <see cref="SendAsymmetricCiphersPublicKeys(Socket)"/>, but does not wait for the
        /// sends: the server answers a client's key from the reading of that client, which must not hold a thread pool
        /// thread for as long as a client that does not read lets it.
        /// </summary>
        internal void QueueAsymmetricCiphersPublicKeys(Socket targetSocket)
        {
            foreach (var cipher in MultiCipherEncryptionHandler.Ciphers)
            {
                if (cipher is IAsymmetricCipher asymmetricCipher)
                {
                    _ = SendNonBlockingAsync(targetSocket, CreatePublicKeyFrame(asymmetricCipher), false, false);
                }
            }
        }

        private byte[] CreatePublicKeyFrame(IAsymmetricCipher cipher)
        {
            if (cipher == null)
            {
                throw new ArgumentNullException(nameof(cipher));
            }

            // The receiver cannot rely on one Send arriving as one read, so the frame ends with a terminator.
            var headerBytes = Encoding.GetBytes(cipher.Header);
            var keyBytes = Encoding.GetBytes(Convert.ToBase64String(cipher.PublicKey) + RsaKeyCommand.KeyTerminator);
            var payload = new byte[headerBytes.Length + keyBytes.Length];
            Buffer.BlockCopy(headerBytes, 0, payload, 0, headerBytes.Length);
            Buffer.BlockCopy(keyBytes, 0, payload, headerBytes.Length, keyBytes.Length);
            return payload;
        }

        public override string ToString()
        {
            if (Socket == null)
            {
                return "Not listening...";
            }

            var result = $"{Socket.LocalEndPoint}";
            if (result.StartsWith(SocketExtensions.IpAny, StringComparison.Ordinal))
            {
                result = result.Replace(SocketExtensions.IpAnyWithoutColon, Socket.GetLocalIPAddressesInfo(NetUtils.GetLocalIPAddresses, "|"));
            }
            return result;
        }
    }
}
