using Mtf.Cryptography.AsymmetricCiphers;
using Mtf.Cryptography.Interfaces;
using Mtf.Extensions;
using Mtf.Network.Commands;
using Mtf.Network.Services;
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;

namespace Mtf.Network
{
    public class Client : Communicator
    {
        private const int MaxPeerKeyFrameLength = 64 * 1024;

        private Task receiverTask;

        /// <summary>
        /// The thread of the latest receiver.
        /// </summary>
        private int receiverThreadId;

        private FileTransferReceiver currentFileReceiver;

        /// <summary>
        /// Whether Connect() has been called on the current socket: a socket that has connected (or failed to) cannot
        /// connect again, so the next Connect() needs a new one.
        /// </summary>
        private bool socketUsed;

        /// <summary>
        /// Set when the server closed the connection or it broke. Socket.Connected stays true after a graceful close.
        /// </summary>
        private volatile bool connectionEnded;

        /// <summary>
        /// State of one connection's key exchange. Every Connect() gets its own, so a receiver left over from an
        /// earlier connection can never end or feed the key exchange of a newer one.
        /// </summary>
        private sealed class PeerKeyExchange
        {
            public readonly ManualResetEventSlim Completed = new ManualResetEventSlim(false);
            public volatile bool Awaiting = true;
            public volatile bool KeyReceived;
            public byte[] PendingFrame;
        }

        public Client(Server server, AddressFamily addressFamily = AddressFamily.InterNetwork,
            SocketType socketType = SocketType.Stream,
            ProtocolType protocolType = ProtocolType.Tcp,
            params ICipher[] ciphers) : this(server.IpAddress.ToString(), server.ListenerPortOfServer,
                addressFamily, socketType, protocolType, ciphers)
        { }

        public Client(string serverHost,
            ushort listenerPort,
            AddressFamily addressFamily = AddressFamily.InterNetwork,
            SocketType socketType = SocketType.Stream,
            ProtocolType protocolType = ProtocolType.Tcp,
            params ICipher[] ciphers)
            : base(addressFamily, socketType, protocolType, listenerPort, ciphers)
        {
            ServerHostnameOrIPAddress = serverHost;
            CreateSocket();
        }

        public int Timeout { get; set; } = Constants.SocketConnectionTimeout;

        /// <summary>
        /// Whether Connect() sends this client's asymmetric public key and waits for the server's.
        /// Set it to false to talk to servers from Mtf.Network 2.0.17 or earlier, which stop reading from a
        /// client after it sent a key; both sides then have to use the same key pair, as before.
        /// </summary>
        public bool ExchangeAsymmetricKeys { get; set; } = true;

        public string ServerHostnameOrIPAddress { get; set; }

        /// <summary>
        /// The password of the server (<see cref="Server.Password"/>). Connect() proves that it knows it before anything
        /// else is sent; the password itself does not go over the network. Null or empty: the server has no password.
        /// </summary>
        public string Password { get; set; }

        /// <summary>
        /// Whether Connect() wraps the connection in TLS, so that nobody between the client and the server can read or
        /// change what they send. The server must have a <see cref="Server.TlsCertificate"/>.
        /// </summary>
        public bool UseTls { get; set; }

        /// <summary>
        /// The name the server's certificate must be issued for. Null: <see cref="ServerHostnameOrIPAddress"/>.
        /// </summary>
        public string TlsTargetHost { get; set; }

        /// <summary>
        /// The SHA-256 hash of the server's certificate (<see cref="Server.TlsCertificateHash"/>). When set, only that
        /// certificate is accepted, whoever issued it: this is how a self-signed certificate is trusted. Null: the operating
        /// system checks the certificate (a trusted issuer, the name of <see cref="TlsTargetHost"/>, the validity period).
        /// </summary>
        public string TlsServerCertificateHash { get; set; }

        public int ListenerPortOfClient => ((IPEndPoint)Socket.LocalEndPoint)?.Port ?? Constants.NotFound;

        /// <summary>
        /// Whether the connection is open: connected, and not closed by the server.
        /// </summary>
        public bool IsConnected => Socket.Connected && !connectionEnded;

        public void Connect()
        {
            if (!IsConnected)
            {
                if (socketUsed)
                {
                    // The previous connection failed or ended.
                    ReplaceSocket();
                }

                // A key received on a previous connection (possibly to another server) must not be reused.
                MultiCipherEncryptionHandler.ResetPeerEncryptionKeys();

                var exchangeKeys = ExchangeAsymmetricKeys && MultiCipherEncryptionHandler.Ciphers.Any(c => c is IAsymmetricCipher);
                var keyExchange = exchangeKeys ? new PeerKeyExchange() : null;

                CancellationTokenSource?.Dispose();
                CancellationTokenSource = new CancellationTokenSource();
                socketUsed = true;
                try
                {
                    Socket.Connect(ServerHostnameOrIPAddress, ListenerPortOfServer, Timeout, NetUtils.GetLocalIPAddresses);
                }
                catch
                {
                    // The failed socket may be closed already; the next Connect() starts on a new one.
                    ReplaceSocket();
                    throw;
                }

                if (UseTls)
                {
                    AuthenticateTls();
                }
                if (!String.IsNullOrEmpty(Password))
                {
                    AuthenticateWithPassword();
                }

                var socket = Socket;
                var fileReceiver = new FileTransferReceiver(this, socket);
                currentFileReceiver = fileReceiver;
                var cancellationToken = CancellationTokenSource.Token;

                // The receiver blocks in Receive() for the whole connection: a thread of its own, not one of the thread
                // pool, which would run out of threads with several connections.
                receiverTask = Task.Factory.StartNew(() => Receiver(socket, keyExchange, fileReceiver, cancellationToken), cancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);

                // Don't let the caller send data until the server's public key has been received;
                // otherwise every message would be encrypted with our own key, which the server cannot decrypt.
                if (keyExchange != null)
                {
                    SendAsymmetricCiphersPublicKeys();
                    WaitForPeerKey(keyExchange);
                }
            }
        }

        /// <summary>
        /// Runs the TLS handshake on the connected socket; everything sent and received afterwards goes through TLS.
        /// </summary>
        private void AuthenticateTls()
        {
            var socket = Socket;
            var tls = new SslStream(new NetworkStream(socket, false), false, ValidateServerCertificate);
            try
            {
                var targetHost = String.IsNullOrEmpty(TlsTargetHost) ? ServerHostnameOrIPAddress : TlsTargetHost;
#if NET5_0_OR_GREATER
                TlsSupport.Complete(tls.AuthenticateAsClientAsync(targetHost));
#else
                TlsSupport.Complete(tls.AuthenticateAsClientAsync(targetHost, null, TlsSupport.LegacyProtocols, false));
#endif
            }
            catch
            {
                tls.Dispose();
                AbortConnection();
                throw;
            }
            RegisterTlsStream(socket, tls);
        }

        /// <summary>
        /// Answers the password check of the server (<see cref="Server.Password"/>) before anything else is sent or read.
        /// </summary>
        private void AuthenticateWithPassword()
        {
            var socket = Socket;
            var tls = GetTlsStream(socket);
            try
            {
                // The server answers a wrong password only after a delay.
                socket.ReceiveTimeout = Timeout + PasswordAuthentication.FailureDelayMilliseconds;
                Func<byte[], int> read = buffer => tls == null ? socket.Receive(buffer, buffer.Length, SocketFlags.None) : tls.Read(buffer, 0, buffer.Length);

                var response = PasswordAuthentication.CreateResponse(Password, PasswordAuthentication.ReadLine(read));
                if (!Send(socket, response, false, false))
                {
                    throw new IOException("The connection closed during the password check.");
                }
                PasswordAuthentication.CheckAnswer(PasswordAuthentication.ReadLine(read));
                socket.ReceiveTimeout = 0;
            }
            catch
            {
                AbortConnection();
                throw;
            }
        }

        private bool ValidateServerCertificate(object sender, X509Certificate certificate, X509Chain chain, SslPolicyErrors sslPolicyErrors)
        {
            var pinnedHash = TlsServerCertificateHash;
            return String.IsNullOrWhiteSpace(pinnedHash)
                ? sslPolicyErrors == SslPolicyErrors.None
                : TlsSupport.HashMatches(pinnedHash, certificate);
        }

        internal override FileTransferReceiver GetFileReceiver(Socket socket)
        {
            return socket != null && socket == Socket ? currentFileReceiver : null;
        }

        private void WaitForPeerKey(PeerKeyExchange keyExchange)
        {
            using (keyExchange.Completed)
            {
                var signaled = keyExchange.Completed.Wait(Timeout);
                if (!keyExchange.KeyReceived)
                {
                    AbortConnection();
                    throw signaled
                        ? new IOException("Key exchange failed: the server closed the connection or sent an invalid public key.")
                        : (Exception)new TimeoutException($"The server did not send its public key within {Timeout} ms.");
                }
            }
        }

        private void AbortConnection()
        {
            ReplaceSocket();
        }

        public void Disconnect()
        {
            // Also after the server closed the connection or it broke: the socket must be closed then too.
            if (socketUsed)
            {
                ReplaceSocket();
            }
        }

        /// <summary>
        /// Ends the connection, if any, and starts the next Connect() on a fresh socket. Socket.Disconnect(true) would
        /// keep the local port, and reconnecting to the same server from it fails (WSAEADDRINUSE) while the old
        /// connection is in TIME_WAIT; it also blocked while a Receive() was pending.
        /// </summary>
        private void ReplaceSocket()
        {
            try
            {
                CancellationTokenSource?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            CloseTlsStream(Socket);
            Socket.CloseSocket();
            CreateSocket();
        }

        protected override void DisposeManagedResources()
        {
            // Close the socket first: that is what unblocks the receiver's pending Socket.Receive().
            base.DisposeManagedResources();

            // Disposed from a handler of an event the receiver raised (DataArrived, ErrorOccurred): the receiver cannot
            // end while it runs that handler, so waiting for it would only take the whole timeout.
            if (receiverTask != null && Environment.CurrentManagedThreadId != Volatile.Read(ref receiverThreadId))
            {
                var disposeTask = Task.WhenAny(receiverTask, Task.Delay(Constants.DisposeTimeout));
                disposeTask.Wait();
            }
            MultiCipherEncryptionHandler.ResetPeerEncryptionKeys();
        }

        private void CreateSocket()
        {
            socketUsed = false;
            connectionEnded = false;
            Socket = new Socket(AddressFamily, SocketType, ProtocolType)
            {
                DontFragment = true
            };
            SocketConfigurator.SetBufferSize(Socket);
            if (ProtocolType != ProtocolType.Udp)
            {
                Socket.NoDelay = true;
            }
        }

        private void Receiver(Socket socket, PeerKeyExchange keyExchange, FileTransferReceiver fileReceiver, CancellationToken cancellationToken)
        {
            if (socket == null)
            {
                throw new InvalidOperationException("Socket is not initialized.");
            }

            Volatile.Write(ref receiverThreadId, Environment.CurrentManagedThreadId);
            var tls = GetTlsStream(socket);
            var receiveBuffer = new byte[BufferSize];
            while (!cancellationToken.IsCancellationRequested && socket.IsSocketConnected())
            {
                var reading = true;
                try
                {
                    var num = tls == null ? socket.Receive(receiveBuffer, receiveBuffer.Length, SocketFlags.None) : ReadTls(tls, receiveBuffer, fileReceiver);
                    reading = false;
                    if (num > 0)
                    {
                        var receivedData = new byte[num];
                        Array.Copy(receiveBuffer, receivedData, num);

                        // Only a client that sent its own key expects one back; anything else is plain data,
                        // even if it happens to start with the key header. So is the inside of a file transfer frame.
                        if (keyExchange != null && keyExchange.Awaiting)
                        {
                            ReadPeerKeyFrame(socket, keyExchange, fileReceiver, receivedData);
                        }
                        else if (keyExchange == null || !fileReceiver.IsIdle || !TryReadRepeatedPeerKey(socket, fileReceiver, receivedData))
                        {
                            ProcessReceivedData(socket, fileReceiver, receivedData);
                        }
                        if (tls == null)
                        {
                            CompleteUndecidedTail(socket, fileReceiver);
                        }
                    }
                    else
                    {
                        // The peer closed the connection gracefully. Socket.Connected stays true, so
                        // without this the loop would spin on zero-byte reads forever.
                        break;
                    }
                }
                catch (Exception ex) when (ex is SocketException || ex is ObjectDisposedException || (reading && ex is IOException))
                {
                    // Dispose() closes the socket to unblock Receive(); that is not an error. A TLS stream reports a
                    // broken connection with an IOException.
                    if (!cancellationToken.IsCancellationRequested)
                    {
                        OnErrorOccurred(ex);
                    }
                    break;
                }
                catch (Exception ex)
                {
                    // E.g. data that cannot be decrypted, or an exception thrown by a DataArrived handler: report it
                    // and keep receiving instead of letting the receiver die unnoticed.
                    OnErrorOccurred(ex);
                }
            }

            // Wake a Connect() that is still waiting for the server's key.
            if (keyExchange != null && keyExchange.Awaiting)
            {
                EndPeerKeyExchange(keyExchange, false);
            }

            // Disconnect() and Dispose() end the connection on purpose: no data or errors after that.
            var connectionLost = !cancellationToken.IsCancellationRequested;
            if (connectionLost)
            {
                if (socket == Socket)
                {
                    connectionEnded = true;
                }
                fileReceiver.Flush();
            }
            fileReceiver.Close(connectionLost);
        }

        /// <summary>
        /// Reads from the TLS stream. A socket cannot tell whether TLS has more data buffered, so a beginning of a file
        /// transfer frame at the end of the previous read is passed on as data only if this read does not complete soon.
        /// </summary>
        private static int ReadTls(SslStream tls, byte[] buffer, FileTransferReceiver fileReceiver)
        {
            var read = tls.ReadAsync(buffer, 0, buffer.Length);
            if (fileReceiver.HasUndecidedTail && !((IAsyncResult)read).AsyncWaitHandle.WaitOne(FileTransferProtocol.UndecidedTailWaitMilliseconds))
            {
                fileReceiver.Flush();
            }
            return read.GetAwaiter().GetResult();
        }

        private static void EndPeerKeyExchange(PeerKeyExchange keyExchange, bool keyReceived)
        {
            keyExchange.KeyReceived = keyReceived;
            keyExchange.Awaiting = false;
            try
            {
                keyExchange.Completed.Set();
            }
            catch (ObjectDisposedException)
            {
                // Connect() stopped waiting already (timed out); nobody is waiting any more.
            }
        }

        /// <summary>
        /// Picks the server's key frame out of the received bytes and passes everything else on as data. TCP may
        /// split the frame across reads or join it with data the server sent before or after it (e.g. a
        /// broadcast to all clients while this one was still connecting).
        /// </summary>
        private void ReadPeerKeyFrame(Socket socket, PeerKeyExchange keyExchange, FileTransferReceiver fileReceiver, byte[] data)
        {
            var buffer = keyExchange.PendingFrame == null ? data : Concat(keyExchange.PendingFrame, data);
            keyExchange.PendingFrame = null;

            var header = Encoding.GetBytes(RsaCipher.RsaKeyHeader);
            var start = IndexOf(buffer, header, 0);
            if (start < 0)
            {
                // The end of the buffer may be the beginning of a header that continues in the next read.
                var dataLength = buffer.Length - PartialPrefixLength(buffer, header);
                DeliverData(socket, fileReceiver, buffer, 0, dataLength);
                if (dataLength < buffer.Length)
                {
                    keyExchange.PendingFrame = Slice(buffer, dataLength, buffer.Length - dataLength);
                }
                return;
            }

            DeliverData(socket, fileReceiver, buffer, 0, start);

            var terminator = Encoding.GetBytes(RsaKeyCommand.KeyTerminator);
            var end = IndexOf(buffer, terminator, start + header.Length);
            if (end < 0)
            {
                if (buffer.Length - start <= MaxPeerKeyFrameLength)
                {
                    keyExchange.PendingFrame = Slice(buffer, start, buffer.Length - start);
                    return;
                }

                OnErrorOccurred(new InvalidDataException($"The server's public key frame is longer than {MaxPeerKeyFrameLength} bytes."));
                EndPeerKeyExchange(keyExchange, false);
                return;
            }

            try
            {
                var rsaParams = RsaKeyCommand.ParsePublicKey(Encoding.GetString(buffer, start, end - start));
                MultiCipherEncryptionHandler.SetPeerPublicKey(RsaCipher.RsaKeyHeader, rsaParams);
                EndPeerKeyExchange(keyExchange, true);
            }
            catch (Exception ex) when (ex is FormatException || ex is ArgumentException || ex is IOException)
            {
                OnErrorOccurred(ex);
                EndPeerKeyExchange(keyExchange, false);
            }

            var restStart = end + terminator.Length;
            DeliverData(socket, fileReceiver, buffer, restStart, buffer.Length - restStart);
        }

        /// <summary>
        /// After the key exchange the server may send its key again: a broadcast to all clients, or the answer to a
        /// key this client sent again. Only a whole frame at the start of a read is taken as one, so ordinary
        /// data is never held back or split.
        /// </summary>
        private bool TryReadRepeatedPeerKey(Socket socket, FileTransferReceiver fileReceiver, byte[] data)
        {
            var header = Encoding.GetBytes(RsaCipher.RsaKeyHeader);
            if (data.Length < header.Length || !Matches(data, 0, header, header.Length))
            {
                return false;
            }

            var terminator = Encoding.GetBytes(RsaKeyCommand.KeyTerminator);
            var end = IndexOf(data, terminator, header.Length);
            if (end < 0)
            {
                return false;
            }

            try
            {
                var rsaParams = RsaKeyCommand.ParsePublicKey(Encoding.GetString(data, 0, end));
                MultiCipherEncryptionHandler.SetPeerPublicKey(RsaCipher.RsaKeyHeader, rsaParams);
            }
            catch (Exception ex) when (ex is FormatException || ex is ArgumentException || ex is IOException)
            {
                return false;
            }

            var restStart = end + terminator.Length;
            DeliverData(socket, fileReceiver, data, restStart, data.Length - restStart);
            return true;
        }

        private void DeliverData(Socket socket, FileTransferReceiver fileReceiver, byte[] buffer, int offset, int count)
        {
            if (count > 0)
            {
                ProcessReceivedData(socket, fileReceiver, Slice(buffer, offset, count));
            }
        }

        /// <summary>
        /// Returns the length of the longest end of <paramref name="data"/> that is a beginning of <paramref name="value"/>.
        /// </summary>
        private static int PartialPrefixLength(byte[] data, byte[] value)
        {
            for (var length = Math.Min(value.Length - 1, data.Length); length > 0; length--)
            {
                if (Matches(data, data.Length - length, value, length))
                {
                    return length;
                }
            }
            return 0;
        }

        private static byte[] Slice(byte[] data, int offset, int count)
        {
            var result = new byte[count];
            Array.Copy(data, offset, result, 0, count);
            return result;
        }

        private static byte[] Concat(byte[] first, byte[] second)
        {
            var result = new byte[first.Length + second.Length];
            Buffer.BlockCopy(first, 0, result, 0, first.Length);
            Buffer.BlockCopy(second, 0, result, first.Length, second.Length);
            return result;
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

        private static int IndexOf(byte[] data, byte[] value, int startIndex)
        {
            for (var i = startIndex; i <= data.Length - value.Length; i++)
            {
                if (Matches(data, i, value, value.Length))
                {
                    return i;
                }
            }
            return Constants.NotFound;
        }
    }
}
