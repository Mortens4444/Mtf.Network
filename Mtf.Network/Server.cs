using Mtf.Cryptography.AsymmetricCiphers;
using Mtf.Cryptography.Interfaces;
using Mtf.Extensions;
using Mtf.Network.Commands;
using Mtf.Network.Interfaces;
using Mtf.Network.Models;
using Mtf.Network.Services;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;

namespace Mtf.Network
{
    public class Server : Communicator, IServer
    {
        public ConcurrentDictionary<Socket, string> ConnectedClients { get; private set; } = new ConcurrentDictionary<Socket, string>();
        
        public ConcurrentDictionary<Socket, RSAParameters> ClientPublicKeys { get; private set; } = new ConcurrentDictionary<Socket, RSAParameters>();

        public IPAddress IpAddress { get; private set; }

        /// <summary>
        /// The certificate (with its private key) that wraps every client connection in TLS, so that nobody between the
        /// clients and the server can read or change what they send. The clients must set <see cref="Client.UseTls"/>.
        /// Null: no TLS. It applies to the connections accepted after it is set.
        /// </summary>
        public X509Certificate2 TlsCertificate { get; set; }

        /// <summary>
        /// The SHA-256 hash of <see cref="TlsCertificate"/>: give it to the clients as <see cref="Client.TlsServerCertificateHash"/>
        /// when the certificate is self-signed.
        /// </summary>
        public string TlsCertificateHash => TlsCertificate == null ? null : TlsSupport.GetCertificateHash(TlsCertificate);

        private readonly ConcurrentDictionary<Socket, MultiCipherEncryptionHandler> clientEncryptionHandlers = new ConcurrentDictionary<Socket, MultiCipherEncryptionHandler>();

        private readonly ConcurrentDictionary<Socket, FileTransferReceiver> fileReceivers = new ConcurrentDictionary<Socket, FileTransferReceiver>();

        /// <summary>
        /// The password every client must know: a client that does not prove it (see <see cref="Client.Password"/>) within
        /// <see cref="AuthenticationTimeout"/> is disconnected without ever getting into <see cref="ConnectedClients"/>, so
        /// nothing is sent to it and nothing it sends is processed. The password itself does not go over the network.
        /// Null or empty: no password. It applies to the connections accepted after it is set.
        /// </summary>
        public string Password
        {
            get => password;
            set
            {
                // The key is derived here, once, and not for every client.
                passwordAuthentication = String.IsNullOrEmpty(value) ? null : new PasswordAuthentication(value);
                password = value;
            }
        }

        /// <summary>
        /// How long (ms) a client may take to answer the password check of <see cref="Password"/>.
        /// </summary>
        public int AuthenticationTimeout { get; set; } = PasswordAuthentication.DefaultTimeoutMilliseconds;

        private string password;
        private volatile PasswordAuthentication passwordAuthentication;

        /// <summary>
        /// Clients whose TLS handshake or password check is still running: they are not in <see cref="ConnectedClients"/> yet.
        /// </summary>
        private readonly ConcurrentDictionary<Socket, byte> clientsInHandshake = new ConcurrentDictionary<Socket, byte>();

        /// <summary>
        /// The beginnings of public key frames whose end has not arrived yet.
        /// </summary>
        private readonly ConcurrentDictionary<Socket, byte[]> pendingKeyFrames = new ConcurrentDictionary<Socket, byte[]>();

        private const int MaxKeyFrameLength = 64 * 1024;

        private const int AcceptRetryDelayMilliseconds = 100;

        private const string UnknownEndPoint = "unknown";

        private readonly List<ICommand> RegisteredCommands = LoadCommands(typeof(RsaKeyCommand).Namespace);

        public Server(AddressFamily addressFamily = AddressFamily.InterNetwork,
            SocketType socketType = SocketType.Stream,
            ProtocolType protocolType = ProtocolType.Tcp,
            IPAddress ipAddress = null,
            ushort listenerPort = 0,
            params ICipher[] ciphers) : base(addressFamily, socketType, protocolType, listenerPort, ciphers)
        {
            IpAddress = ipAddress ?? IPAddress.Any;
        }

        /// <summary>
        /// Starts listening on ListenerPort
        /// </summary>
        public void Start()
        {
            Stop();
            Initialize();
            var cts = new CancellationTokenSource();
            CancellationTokenSource = cts;
            _ = AcceptClientsAsync(Socket, cts);
        }

        /// <summary>
        /// How long (ms) sending to one client may block before that client is disconnected, so that a client that
        /// stops reading cannot hold up the sends to the others. Zero or less: no limit. It applies to the clients that
        /// connect after it is set.
        /// </summary>
        public int ClientSendTimeout { get; set; } = Constants.ClientSendTimeout;

        /// <summary>
        /// Stops listening on ListenerPort
        /// </summary>
        public void Stop()
        {
            CancellationTokenSource?.Cancel();
            Socket.CloseSocket();
        }

        public override void SendAsymmetricCiphersPublicKeys()
        {
            foreach (var clientSocket in ConnectedClients.Keys.ToList())
            {
                try
                {
                    SendAsymmetricCiphersPublicKeys(clientSocket);
                }
                catch (Exception ex) when (IsConnectionError(ex))
                {
                    DropClient(clientSocket, "Sending public key", ex);
                }
                catch (Exception ex)
                {
                    OnErrorOccurred(ex);
                }
            }
        }

        /// <summary>
        /// Stores the public key a client sent and encrypts all further data to that client with it.
        /// </summary>
        internal void SetClientPublicKey(Socket clientSocket, RSAParameters publicKey)
        {
            ClientPublicKeys[clientSocket] = publicKey;

            // Each client gets its own handler: the server-wide one is shared by every connection, so
            // storing a client's key there would encrypt every client's traffic with the last key received.
            var handler = clientEncryptionHandlers.GetOrAdd(clientSocket, _ => new MultiCipherEncryptionHandler(MultiCipherEncryptionHandler.Ciphers.ToArray()));
            handler.SetPeerPublicKey(RsaCipher.RsaKeyHeader, publicKey);
        }

        internal override FileTransferReceiver GetFileReceiver(Socket socket)
        {
            return socket != null && fileReceivers.TryGetValue(socket, out var fileReceiver) ? fileReceiver : null;
        }

        protected override MultiCipherEncryptionHandler GetEncryptionHandler(Socket socket)
        {
            return socket != null && clientEncryptionHandlers.TryGetValue(socket, out var handler) ? handler : base.GetEncryptionHandler(socket);
        }

        public override bool Equals(object obj)
        {
            return obj is Server server && server.ListenerPortOfServer == ListenerPortOfServer;
        }

        public override int GetHashCode()
        {
            return base.GetHashCode();
        }

        private void Initialize()
        {
            Socket = NetUtils.CreateSocket(IpAddress, ListenerPortOfServer, AddressFamily, SocketType, ProtocolType, true);
            if (ListenerPortOfServer == 0)
            {
                ListenerPortOfServer = (ushort)((IPEndPoint)Socket.LocalEndPoint).Port;
            }

            SocketConfigurator.SetBufferSize(Socket);
        }

        /// <summary>
        /// Accepts clients until the listener is stopped. This is a loop and not a callback that starts the next accept,
        /// because an accept that completes at once runs its callback on the same stack: a flood of connections would
        /// overflow it.
        /// </summary>
        private async Task AcceptClientsAsync(Socket listener, CancellationTokenSource cts)
        {
            while (!cts.IsCancellationRequested)
            {
                Socket clientSocket;
                try
                {
                    clientSocket = await AcceptAsync(listener).ConfigureAwait(false);
                }
                catch (Exception ex) when (cts.IsCancellationRequested && (ex is ObjectDisposedException || ex is SocketException))
                {
                    // This generation's listener was stopped while an accept was pending (.NET Framework throws
                    // ObjectDisposedException, .NET SocketException(OperationAborted)).
                    return;
                }
                catch (ObjectDisposedException ex)
                {
                    OnErrorOccurred(ex);
                    return;
                }
                catch (Exception ex)
                {
                    // E.g. a client that reset the connection before it was accepted, or no more sockets for a moment.
                    OnErrorOccurred(ex);
                    if (!(ex is SocketException socketException) || (socketException.SocketErrorCode != SocketError.ConnectionReset && socketException.SocketErrorCode != SocketError.ConnectionAborted))
                    {
                        await Task.Delay(AcceptRetryDelayMilliseconds).ConfigureAwait(false);
                    }
                    continue;
                }

                ConfigureClientSocket(clientSocket);
                var certificate = TlsCertificate;
                _ = certificate != null
                    ? ServeTlsClientAsync(clientSocket, certificate, cts)
                    : ServePlainClientAsync(clientSocket, cts);
            }
        }

        private static Task<Socket> AcceptAsync(Socket listener)
        {
#if NET5_0_OR_GREATER
            return listener.AcceptAsync();
#else
            return Task<Socket>.Factory.FromAsync(listener.BeginAccept, listener.EndAccept, null);
#endif
        }

        private static Task<int> ReceiveAsync(Socket socket, byte[] buffer)
        {
#if NET5_0_OR_GREATER
            return socket.ReceiveAsync(new ArraySegment<byte>(buffer), SocketFlags.None);
#else
            return Task<int>.Factory.FromAsync((callback, state) => socket.BeginReceive(buffer, 0, buffer.Length, SocketFlags.None, callback, state), socket.EndReceive, null);
#endif
        }

        private void ConfigureClientSocket(Socket clientSocket)
        {
            try
            {
                if (ClientSendTimeout > 0)
                {
                    clientSocket.SendTimeout = ClientSendTimeout;
                }
            }
            catch (Exception ex) when (IsConnectionError(ex))
            {
                // The client is gone already; reading from it finds that out.
            }
        }

        /// <summary>
        /// Registers the client. Returns null if the server was disposed meanwhile: it has closed the clients it knew of.
        /// </summary>
        private FileTransferReceiver AddClient(Socket clientSocket, CancellationTokenSource cts)
        {
            var fileReceiver = new FileTransferReceiver(this, clientSocket);
            fileReceivers[clientSocket] = fileReceiver;
            ConnectedClients[clientSocket] = GetEndPointText(clientSocket);
            return cts.IsCancellationRequested ? null : fileReceiver;
        }

        private static string GetEndPointText(Socket socket)
        {
            try
            {
                return socket.RemoteEndPoint?.ToString() ?? UnknownEndPoint;
            }
            catch (Exception ex) when (IsConnectionError(ex))
            {
                return UnknownEndPoint;
            }
        }

        /// <summary>
        /// Reads from a client until it disconnects. A loop and not a callback that starts the next read: a read that
        /// completes at once (the data is already there, e.g. during an upload) would run its callback on the same stack
        /// and a long upload would overflow it.
        /// </summary>
        private async Task ServePlainClientAsync(Socket clientSocket, CancellationTokenSource cts)
        {
            try
            {
                if (!await AuthenticateClientAsync(clientSocket, null, cts).ConfigureAwait(false))
                {
                    return;
                }

                var fileReceiver = AddClient(clientSocket, cts);
                if (fileReceiver == null)
                {
                    return;
                }

                var buffer = new byte[Constants.MaxBufferSize];
                while (true)
                {
                    var read = ReceiveAsync(clientSocket, buffer);

                    // The last read may have ended with the beginning of a file transfer frame: it is passed on as data
                    // if the rest does not follow soon. Waiting with Socket.Poll() would hold a thread pool thread.
                    if (fileReceiver.HasUndecidedTail && await Task.WhenAny(read, Task.Delay(FileTransferProtocol.UndecidedTailWaitMilliseconds)).ConfigureAwait(false) != read)
                    {
                        fileReceiver.Flush();
                    }

                    var count = await read.ConfigureAwait(false);
                    if (count == 0)
                    {
                        // The client closed the connection.
                        fileReceiver.Flush();
                        break;
                    }

                    HandleReceivedBytes(clientSocket, fileReceiver, ByteArray.Slice(buffer, 0, count));
                }
            }
            catch (Exception ex)
            {
                ReportConnectionError(clientSocket, cts, ex);
            }
            finally
            {
                DisconnectClient(clientSocket);
            }
        }

        /// <summary>
        /// Runs the TLS handshake with a client, then reads from it until it disconnects.
        /// </summary>
        private async Task ServeTlsClientAsync(Socket clientSocket, X509Certificate2 certificate, CancellationTokenSource cts)
        {
            SslStream tls = null;
            clientsInHandshake[clientSocket] = 0;
            try
            {
                tls = new SslStream(new NetworkStream(clientSocket, false), false);
#if NET5_0_OR_GREATER
                var handshake = tls.AuthenticateAsServerAsync(certificate);
#else
                var handshake = tls.AuthenticateAsServerAsync(certificate, false, TlsSupport.LegacyProtocols, false);
#endif
                if (await Task.WhenAny(handshake, Task.Delay(TlsSupport.HandshakeTimeoutMilliseconds)).ConfigureAwait(false) != handshake)
                {
                    _ = handshake.ContinueWith(t => t.Exception, TaskScheduler.Default);
                    throw new TimeoutException($"The TLS handshake with {GetEndPointText(clientSocket)} did not complete within {TlsSupport.HandshakeTimeoutMilliseconds} ms.");
                }
                await handshake.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                tls?.Dispose();
                clientSocket.CloseSocket();
                if (!cts.IsCancellationRequested)
                {
                    OnErrorOccurred(ex);
                }
                return;
            }
            finally
            {
                _ = clientsInHandshake.TryRemove(clientSocket, out _);
            }

            try
            {
                RegisterTlsStream(clientSocket, tls);
                if (!await AuthenticateClientAsync(clientSocket, tls, cts).ConfigureAwait(false))
                {
                    return;
                }

                var fileReceiver = AddClient(clientSocket, cts);
                if (fileReceiver == null)
                {
                    return;
                }

                var buffer = new byte[Constants.MaxBufferSize];
                while (true)
                {
                    var read = tls.ReadAsync(buffer, 0, buffer.Length);

                    // TLS may have the rest of a frame buffered already, which the socket cannot tell.
                    if (fileReceiver.HasUndecidedTail && await Task.WhenAny(read, Task.Delay(FileTransferProtocol.UndecidedTailWaitMilliseconds)).ConfigureAwait(false) != read)
                    {
                        fileReceiver.Flush();
                    }

                    var count = await read.ConfigureAwait(false);
                    if (count == 0)
                    {
                        fileReceiver.Flush();
                        break;
                    }

                    HandleReceivedBytes(clientSocket, fileReceiver, ByteArray.Slice(buffer, 0, count));
                }
            }
            catch (Exception ex)
            {
                ReportConnectionError(clientSocket, cts, ex);
            }
            finally
            {
                // Closes the TLS stream too.
                DisconnectClient(clientSocket);
            }
        }

        /// <summary>
        /// Runs the password check of <see cref="Password"/> with a new client (over TLS when <paramref name="tls"/> is
        /// set). False: the client did not pass it and must be disconnected. A wrong password is reported through
        /// ErrorOccurred and answered only after a delay, so that passwords cannot be tried quickly.
        /// </summary>
        private async Task<bool> AuthenticateClientAsync(Socket clientSocket, SslStream tls, CancellationTokenSource cts)
        {
            var authentication = passwordAuthentication;
            if (authentication == null)
            {
                return true;
            }

            clientsInHandshake[clientSocket] = 0;
            try
            {
                var nonce = PasswordAuthentication.CreateNonce();
                if (!await SendNonBlockingAsync(clientSocket, authentication.CreateChallenge(nonce), false, false).ConfigureAwait(false))
                {
                    return false;
                }

                var readLine = PasswordAuthentication.ReadLineAsync(buffer => tls == null ? ReceiveAsync(clientSocket, buffer) : tls.ReadAsync(buffer, 0, buffer.Length));
                if (await Task.WhenAny(readLine, Task.Delay(AuthenticationTimeout)).ConfigureAwait(false) != readLine)
                {
                    // Closing the connection ends the read; its failure then needs no observer.
                    _ = readLine.ContinueWith(t => t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                    throw new TimeoutException($"{GetEndPointText(clientSocket)} did not answer the password check within {AuthenticationTimeout} ms.");
                }

                if (authentication.Verify(nonce, await readLine.ConfigureAwait(false)))
                {
                    return await SendNonBlockingAsync(clientSocket, PasswordAuthentication.Accepted, false, false).ConfigureAwait(false);
                }

                OnErrorOccurred(new AuthenticationException($"{GetEndPointText(clientSocket)} gave a wrong password."));
                await Task.Delay(PasswordAuthentication.FailureDelayMilliseconds).ConfigureAwait(false);
                _ = await SendNonBlockingAsync(clientSocket, PasswordAuthentication.Rejected, false, false).ConfigureAwait(false);
                return false;
            }
            catch (Exception ex)
            {
                if (!cts.IsCancellationRequested)
                {
                    OnErrorOccurred(ex);
                }
                return false;
            }
            finally
            {
                _ = clientsInHandshake.TryRemove(clientSocket, out _);
            }
        }

        /// <summary>
        /// Reports why reading from a client ended, unless this side closed the connection (Dispose, DisconnectClient).
        /// </summary>
        private void ReportConnectionError(Socket clientSocket, CancellationTokenSource cts, Exception exception)
        {
            if (!cts.IsCancellationRequested && ConnectedClients.ContainsKey(clientSocket))
            {
                OnErrorOccurred(exception);
            }
        }

        /// <summary>
        /// Runs a command the bytes carry, or passes them on as data. A failure (an invalid key, data that cannot be
        /// decrypted, a DataArrived handler that threw) is reported; the client stays connected.
        /// </summary>
        private void HandleReceivedBytes(Socket clientSocket, FileTransferReceiver fileReceiver, byte[] bytes)
        {
            try
            {
                HandleCommandsAndData(clientSocket, fileReceiver, bytes);
            }
            catch (Exception ex)
            {
                OnErrorOccurred(ex);
            }
        }

        private void HandleCommandsAndData(Socket clientSocket, FileTransferReceiver fileReceiver, byte[] bytes)
        {
            // The inside of a file transfer frame is never a command, even if it looks like one.
            if (fileReceiver != null && !fileReceiver.IsIdle)
            {
                ProcessReceivedData(clientSocket, fileReceiver, bytes);
                return;
            }

            // A key frame may arrive in several reads, and data may follow it in the same read.
            if (pendingKeyFrames.TryRemove(clientSocket, out var keyFrameStart))
            {
                bytes = ByteArray.Concat(keyFrameStart, bytes);
            }

            var keyHeader = Encoding.GetBytes(RsaCipher.RsaKeyHeader);
            if (ByteArray.StartsWith(bytes, keyHeader))
            {
                var terminator = Encoding.GetBytes(RsaKeyCommand.KeyTerminator);
                var end = ByteArray.IndexOf(bytes, terminator, keyHeader.Length);
                if (end < 0)
                {
                    if (bytes.Length > MaxKeyFrameLength)
                    {
                        throw new InvalidDataException($"The public key frame of {GetEndPointText(clientSocket)} is longer than {MaxKeyFrameLength} bytes.");
                    }

                    pendingKeyFrames[clientSocket] = bytes;
                    return;
                }

                var frameLength = end + terminator.Length;
                if (!RunCommand(clientSocket, Encoding.GetString(bytes, 0, frameLength)))
                {
                    ProcessReceivedData(clientSocket, fileReceiver, ByteArray.Slice(bytes, 0, frameLength));
                }
                if (frameLength < bytes.Length)
                {
                    HandleCommandsAndData(clientSocket, fileReceiver, ByteArray.Slice(bytes, frameLength, bytes.Length - frameLength));
                }
                return;
            }

            if (!RunCommand(clientSocket, Encoding.GetString(bytes)))
            {
                ProcessReceivedData(clientSocket, fileReceiver, bytes);
            }
        }

        private bool RunCommand(Socket clientSocket, string message)
        {
            foreach (var command in RegisteredCommands)
            {
                if (command.CanHandle(message))
                {
                    command.Execute(message, clientSocket, this);
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// A broken connection: the client cannot be sent to or read from any more.
        /// </summary>
        private static bool IsConnectionError(Exception exception)
        {
            return exception is SocketException || exception is ObjectDisposedException;
        }

        /// <summary>
        /// Forgets a client whose connection broke during a send to all clients, and closes the connection.
        /// </summary>
        private void DropClient(Socket clientSocket, string action, Exception exception)
        {
            var value = RemoveClient(clientSocket);
            clientSocket.CloseSocket();
            if (exception != null)
            {
                if (Logger != null)
                {
                    LogErrorAction(Logger, this, $"{action} failed to {value}", exception);
                }
                OnErrorOccurred(exception);
            }
        }

        protected override void DisposeManagedResources()
        {
            Stop();
            foreach (var fileReceiver in fileReceivers.Values)
            {
                fileReceiver.Close(false);
            }
            fileReceivers.Clear();
            CloseTlsStreams();
            foreach (var client in clientsInHandshake.Keys.Concat(ConnectedClients.Keys).ToList())
            {
                client.CloseSocket();
            }
            ConnectedClients.Clear();
            ClientPublicKeys.Clear();
            foreach (var handler in clientEncryptionHandlers.Values)
            {
                handler.ResetPeerEncryptionKeys();
            }
            clientEncryptionHandlers.Clear();
        }

        /// <summary>
        /// Forgets the client and closes its connection.
        /// </summary>
        internal void DisconnectClient(Socket clientSocket)
        {
            _ = RemoveClient(clientSocket);
            clientSocket.CloseSocket();
        }

        private string RemoveClient(Socket clientSocket)
        {
            if (fileReceivers.TryRemove(clientSocket, out var fileReceiver))
            {
                fileReceiver.Close(true);
            }
            CloseTlsStream(clientSocket);
            _ = pendingKeyFrames.TryRemove(clientSocket, out _);
            ClientPublicKeys.TryRemove(clientSocket, out _);
            if (clientEncryptionHandlers.TryRemove(clientSocket, out var handler))
            {
                handler.ResetPeerEncryptionKeys();
            }
            ConnectedClients.TryRemove(clientSocket, out var clientEndPoint);
            return clientEndPoint;
        }

        public bool SendBytesToAllClients(byte[] data, bool appendNewLine = false)
        {
            var result = true;
            foreach (var clientSocket in ConnectedClients.Keys.ToList())
            {
                try
                {
                    if (!Send(clientSocket, data, appendNewLine))
                    {
                        // Not connected any more, or the TLS stream broke (e.g. ClientSendTimeout).
                        result = false;
                        DropClient(clientSocket, "Sending data", null);
                    }
                }
                catch (Exception ex) when (IsConnectionError(ex))
                {
                    result = false;
                    DropClient(clientSocket, "Sending data", ex);
                }
                catch (Exception ex)
                {
                    // E.g. data the client's cipher cannot encrypt: the connection itself is fine.
                    result = false;
                    OnErrorOccurred(ex);
                }
            }
            return result;
        }

        /// <summary>
        /// Sends the files to every connected client; see <see cref="Communicator.SendFiles(Socket, IEnumerable{string})"/>.
        /// A client the files cannot be sent to is disconnected; one that does not answer the challenge of signed files
        /// (it does not receive files) is reported through ErrorOccurred and skipped.
        /// </summary>
        /// <returns>False if the files could not be sent to some client.</returns>
        public bool SendFilesToAllClients(params string[] filePaths)
        {
            var result = true;
            foreach (var clientSocket in ConnectedClients.Keys.ToList())
            {
                try
                {
                    if (!SendFiles(clientSocket, filePaths))
                    {
                        // A frame may have been cut: the connection cannot be used any more.
                        result = false;
                        DropClient(clientSocket, "Sending files", null);
                    }
                }
                catch (Exception ex) when (IsConnectionError(ex))
                {
                    result = false;
                    DropClient(clientSocket, "Sending files", ex);
                }
                catch (TimeoutException ex)
                {
                    result = false;
                    OnErrorOccurred(ex);
                }
            }
            return result;
        }

        public bool SendMessageToAllClients(string message, bool appendNewLine = false)
        {
            return SendBytesToAllClients(ConvertMessageToData(message, appendNewLine));
        }

        public bool SendMessageToClient(Socket clientSocket, string message, bool appendNewLine = false)
        {
            var data = Encoding.GetBytes(message);
            return Send(clientSocket, data, appendNewLine);
        }

        public void SendBytesInChunksToAllClients(byte[] header, byte[] data)
        {
            SendBytesInChunksToAllClients(header);
            SendBytesInChunksToAllClients(data);
        }

        public bool SendBytesInChunksToAllClients(byte[] data, int headerSize = 0)
        {
            if (data == null)
            {
                return false;
            }

            var result = true;
            var chunkSize = Socket.SendBufferSize - headerSize;
            var totalParts = (int)Math.Ceiling((double)data.Length / chunkSize);
            Debug.WriteLine($"{nameof(Server)} - Sending data in {totalParts} chunk(s).");
            for (int i = 0; i < totalParts; i++)
            {
                var offset = i * chunkSize;
                var partSize = Math.Min(chunkSize, data.Length - offset);
                var partBytes = new byte[partSize];
                Buffer.BlockCopy(data, offset, partBytes, 0, partSize);
                result &= SendBytesToAllClients(partBytes, true);
            }
            return result;
        }

        private static List<ICommand> LoadCommands(string targetNamespace)
        {
            var commandType = typeof(ICommand);
            var assembly = Assembly.GetExecutingAssembly();

            var types = assembly.GetTypes()
                .Where(t => t.IsClass && !t.IsAbstract)
                .Where(t => commandType.IsAssignableFrom(t))
                .Where(t => t.Namespace == targetNamespace);

            var instances = new List<ICommand>();
            foreach (var type in types)
            {
                if (type.GetConstructor(Type.EmptyTypes) != null)
                {
                    var instance = (ICommand)Activator.CreateInstance(type);
                    instances.Add(instance);
                }
            }

            return instances;
        }
    }
}
