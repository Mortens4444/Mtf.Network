using Microsoft.Extensions.Logging;
using Mtf.Cryptography.Interfaces;
using Mtf.Extensions;
using Mtf.Network.Commands;
using Mtf.Network.EventArg;
using Mtf.Network.Interfaces;
using Mtf.Network.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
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

        protected int BufferSize { get; set; } = Constants.MaxBufferSize;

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
                if (Send(Socket, bytes))
                {
                    if (appendNewLine)
                    {
                        Socket.Send(Encoding.GetBytes(Environment.NewLine));
                    }
                    return true;
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        public Task<bool> SendAsync(byte[] bytes, bool appendNewLine = false)
        {
            return SocketSendHelper.SendAsync(Socket, bytes, appendNewLine, Encoding, GetEncryptionHandler(Socket));
        }

        public bool Send(Socket socket, string message, bool appendNewLine = false)
        {
            return Send(socket, ConvertMessageToData(message, appendNewLine));
        }

        public Task<bool> SendAsync(Socket socket, string message, bool appendNewLine = false)
        {
            return SocketSendHelper.SendAsync(socket, ConvertMessageToData(message, appendNewLine), appendNewLine, Encoding, GetEncryptionHandler(socket));
        }

        public bool Send(Socket socket, byte[] bytes, bool appendNewLine = false, bool encryptData = true)
        {
            return SocketSendHelper.Send(socket, bytes, socket, appendNewLine, encryptData, Encoding, GetEncryptionHandler(socket));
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
            if (fileReceiver == null || (ReceivedFilesDirectory == null && fileReceiver.IsIdle))
            {
                OnDataArrived(socket, data);
            }
            else
            {
                fileReceiver.Process(data);
            }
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
        /// Other data sent on the connection before, after or between the files reaches the peer's DataArrived as usual,
        /// but do not send on the same socket from another thread while this runs: a concurrent Send may cut into a chunk.
        /// </summary>
        /// <returns>False if the connection is not open.</returns>
        /// <exception cref="FileNotFoundException">A file does not exist; nothing has been sent.</exception>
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

            var transferId = Guid.NewGuid();
            var encryptionHandler = GetEncryptionHandler(socket);
            for (var i = 0; i < files.Count; i++)
            {
                if (!SendFile(socket, encryptionHandler, transferId, i, files.Count, files[i]))
                {
                    return false;
                }
            }
            return true;
        }

        private bool SendFile(Socket socket, MultiCipherEncryptionHandler encryptionHandler, Guid transferId, int fileIndex, int fileCount, string filePath)
        {
            using (var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var length = stream.Length;
                if (!SendFileFrame(socket, FileTransferProtocol.CreateStartFrame(transferId, fileIndex, fileCount, length, Path.GetFileName(filePath), encryptionHandler)))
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
                        sent += read;
                    }
                }
                catch (IOException ex)
                {
                    // Let the peer delete the part it has received.
                    _ = SendFileFrame(socket, FileTransferProtocol.CreateAbortFrame(transferId, fileIndex, ex.Message, encryptionHandler));
                    throw;
                }

                return SendFileFrame(socket, FileTransferProtocol.CreateFrame(FileFrameKind.End, transferId, fileIndex, Array.Empty<byte>(), 0, 0, encryptionHandler));
            }
        }

        /// <summary>
        /// Sends a whole frame with one Send call.
        /// </summary>
        private bool SendFileFrame(Socket socket, byte[] frame)
        {
            return SocketSendHelper.Send(socket, frame, socket, false, false, Encoding, null);
        }

        protected override void DisposeManagedResources()
        {
            // Close even when no longer connected (e.g. after Disconnect()), or the handle leaks.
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

            Send(targetSocket, payload, false, false);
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
