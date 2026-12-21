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
        /// Clients whose TLS handshake is still running: they are not in <see cref="ConnectedClients"/> yet.
        /// </summary>
        private readonly ConcurrentDictionary<Socket, byte> clientsInTlsHandshake = new ConcurrentDictionary<Socket, byte>();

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
            var socket = Socket;
            socket.BeginAccept(ar => AcceptCallback(ar, socket, cts), null);
        }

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
                catch (Exception ex)
                {
                    var value = RemoveClient(clientSocket);
                    if (Logger != null)
                    {
                        LogErrorAction(Logger, this, $"Sending public key failed to {value}", ex);
                    }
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

        private void AcceptCallback(IAsyncResult ar, Socket socket, CancellationTokenSource cts)
        {
            try
            {
                var clientSocket = socket.EndAccept(ar);

                var certificate = TlsCertificate;
                if (certificate != null)
                {
                    _ = ServeTlsClientAsync(clientSocket, certificate, cts);
                }
                else
                {
                    var state = new StateObject
                    {
                        Socket = clientSocket
                    };

                    fileReceivers[clientSocket] = new FileTransferReceiver(this, clientSocket);
                    ConnectedClients.TryAdd(clientSocket, clientSocket.RemoteEndPoint.ToString());

                    state.ReadFromSocket(readAr => ServerReadCallback(readAr, cts));
                }
            }
            catch (Exception ex) when (cts.IsCancellationRequested && (ex is ObjectDisposedException || ex is SocketException))
            {
                // This generation's listener was stopped while an accept was pending (.NET Framework throws
                // ObjectDisposedException, .NET 8 SocketException(OperationAborted)); do not re-arm.
                return;
            }
            catch (Exception ex)
            {
                OnErrorOccurred(ex);
            }

            if (!cts.IsCancellationRequested)
            {
                try
                {
                    socket.BeginAccept(nextAr => AcceptCallback(nextAr, socket, cts), null);
                }
                catch (ObjectDisposedException) when (cts.IsCancellationRequested)
                {
                    // Stop() closed the listener between the cancellation check and BeginAccept.
                }
                catch (Exception ex)
                {
                    OnErrorOccurred(ex);
                }
            }
        }

        private void ServerReadCallback(IAsyncResult ar, CancellationTokenSource cts)
        {
            if (ar == null)
            {
                return;
            }
            var state = (StateObject)ar.AsyncState;
            if (state == null)
            {
                return;
            }

            var clientSocket = state.Socket;
            _ = fileReceivers.TryGetValue(clientSocket, out var fileReceiver);
            try
            {
                if (clientSocket.IsSocketConnected())
                {
                    var read = clientSocket.EndReceive(ar);
                    if (read > 0)
                    {
                        var bytes = new byte[read];
                        Array.Copy(state.Buffer, 0, bytes, 0, read);

                        HandleReceivedBytes(clientSocket, fileReceiver, bytes);
                        CompleteUndecidedTail(clientSocket, fileReceiver);
                        state.ReadFromSocket(readAr => ServerReadCallback(readAr, cts));
                    }
                    else
                    {
                        fileReceiver?.Flush();
                        Console.WriteLine($"{nameof(Server)} {nameof(ServerReadCallback)} - Client {clientSocket?.RemoteEndPoint} disconnected gracefully.");
                        RemoveClient(clientSocket);
                        clientSocket.CloseSocket();
                    }
                }
                else
                {
                    fileReceiver?.Flush();
                    Console.Error.WriteLine($"{nameof(Server)} {nameof(ServerReadCallback)} - Client {clientSocket?.RemoteEndPoint} detected as disconnected before EndReceive.");
                    RemoveClient(clientSocket);
                    clientSocket.CloseSocket();
                }
            }
            catch (SocketException ex)
                when (ex.SocketErrorCode == SocketError.ConnectionReset || // WSAECONNRESET
                    ex.SocketErrorCode == SocketError.ConnectionAborted || // WSAECONNABORTED
                    ex.SocketErrorCode == SocketError.Shutdown) // WSANOTINITIALISED
            {
                Console.Error.WriteLine($"{nameof(Server)} {nameof(ServerReadCallback)} - Client {clientSocket?.RemoteEndPoint} disconnected abruptly (Error: {ex.SocketErrorCode}).");
                RemoveClient(clientSocket);
                clientSocket.CloseSocket();
                OnErrorOccurred(ex);
            }
            catch (ObjectDisposedException ex)
            {
                RemoveClient(clientSocket);
                if (!cts.IsCancellationRequested)
                {
                    Console.Error.WriteLine($"{nameof(Server)} {nameof(ServerReadCallback)} - A client socket was already disposed.");
                    OnErrorOccurred(ex);
                }
            }
            catch (Exception ex) 
            {
                Console.Error.WriteLine($"Error reading from client {clientSocket?.RemoteEndPoint}: {ex.Message}");
                RemoveClient(clientSocket);
                clientSocket.CloseSocket();
                OnErrorOccurred(ex);
            }
        }

        /// <summary>
        /// Runs a command the bytes carry, or passes them on as data.
        /// </summary>
        private void HandleReceivedBytes(Socket clientSocket, FileTransferReceiver fileReceiver, byte[] bytes)
        {
            // The inside of a file transfer frame is never a command, even if it looks like one.
            if (fileReceiver == null || fileReceiver.IsIdle)
            {
                var message = Encoding.GetString(bytes);
                foreach (var command in RegisteredCommands)
                {
                    if (command.CanHandle(message))
                    {
                        command.Execute(message, clientSocket, this);
                        return;
                    }
                }
            }

            ProcessReceivedData(clientSocket, fileReceiver, bytes);
        }

        /// <summary>
        /// Runs the TLS handshake with a client, then reads from it until it disconnects.
        /// </summary>
        private async Task ServeTlsClientAsync(Socket clientSocket, X509Certificate2 certificate, CancellationTokenSource cts)
        {
            SslStream tls = null;
            clientsInTlsHandshake[clientSocket] = 0;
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
                    throw new TimeoutException($"The TLS handshake with {clientSocket.RemoteEndPoint} did not complete within {TlsSupport.HandshakeTimeoutMilliseconds} ms.");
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
                _ = clientsInTlsHandshake.TryRemove(clientSocket, out _);
            }

            var fileReceiver = new FileTransferReceiver(this, clientSocket);
            RegisterTlsStream(clientSocket, tls);
            fileReceivers[clientSocket] = fileReceiver;
            ConnectedClients.TryAdd(clientSocket, clientSocket.RemoteEndPoint.ToString());

            var buffer = new byte[Constants.MaxBufferSize];
            var connectionLost = true;
            try
            {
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

                    var bytes = new byte[count];
                    Array.Copy(buffer, 0, bytes, 0, count);
                    HandleReceivedBytes(clientSocket, fileReceiver, bytes);
                }
            }
            catch (Exception ex)
            {
                // Dispose() closes the connections; that is not an error.
                connectionLost = !cts.IsCancellationRequested || !(ex is IOException || ex is ObjectDisposedException || ex is SocketException);
                if (connectionLost)
                {
                    OnErrorOccurred(ex);
                }
            }
            finally
            {
                _ = RemoveClient(clientSocket);
                clientSocket.CloseSocket();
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
            foreach (var client in clientsInTlsHandshake.Keys.Concat(ConnectedClients.Keys).ToList())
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
                    result &= Send(clientSocket, data, appendNewLine);
                }
                catch (Exception ex)
                {
                    var value = RemoveClient(clientSocket);
                    if (Logger != null)
                    {
                        LogErrorAction(Logger, this, $"Sending data failed to {value}", ex);
                    }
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
                    result &= SendFiles(clientSocket, filePaths);
                }
                catch (Exception ex) when (ex is SocketException || ex is ObjectDisposedException)
                {
                    result = false;
                    var value = RemoveClient(clientSocket);
                    clientSocket.CloseSocket();
                    if (Logger != null)
                    {
                        LogErrorAction(Logger, this, $"Sending files failed to {value}", ex);
                    }
                    OnErrorOccurred(ex);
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
