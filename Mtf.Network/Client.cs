using Mtf.Cryptography.AsymmetricCiphers;
using Mtf.Cryptography.Interfaces;
using Mtf.Extensions;
using Mtf.Network.Commands;
using Mtf.Network.Services;
using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Mtf.Network
{
    public class Client : Communicator
    {
        private Task receiverTask;
        private readonly ManualResetEventSlim peerKeyExchangeCompleted = new ManualResetEventSlim(true);
        private volatile bool awaitingPeerKey;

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

        public string ServerHostnameOrIPAddress { get; set; }

        public int ListenerPortOfClient => ((IPEndPoint)Socket.LocalEndPoint)?.Port ?? Constants.NotFound;

        public void Connect()
        {
            if (!Socket.Connected)
            {
                var hasAsymmetricCipher = MultiCipherEncryptionHandler.Ciphers.Any(c => c is IAsymmetricCipher);
                if (hasAsymmetricCipher)
                {
                    awaitingPeerKey = true;
                    peerKeyExchangeCompleted.Reset();
                }

                CancellationTokenSource = new CancellationTokenSource();
                Socket.Connect(ServerHostnameOrIPAddress, ListenerPortOfServer, Timeout, NetUtils.GetLocalIPAddresses);

                var socket = Socket;
                var cancellationToken = CancellationTokenSource.Token;
                receiverTask = Task.Run(() => Receiver(socket, cancellationToken), cancellationToken);

                SendAsymmetricCiphersPublicKeys();

                // Don't let the caller send data until the server's public key has been received;
                // otherwise the very first message could still be encrypted with our own key.
                if (hasAsymmetricCipher)
                {
                    peerKeyExchangeCompleted.Wait(Timeout);
                }
            }
        }

        public void Disconnect()
        {
            if (Socket.Connected)
            {
                Socket.Disconnect(true);
            }
        }

        protected override void DisposeManagedResources()
        {
            // Close the socket first: that is what unblocks the receiver's pending Socket.Receive().
            base.DisposeManagedResources();
            if (receiverTask != null)
            {
                var disposeTask = Task.WhenAny(receiverTask, Task.Delay(Constants.DisposeTimeout));
                disposeTask.Wait();
            }
            peerKeyExchangeCompleted.Dispose();
            MultiCipherEncryptionHandler.ResetPeerEncryptionKeys();
        }

        private void CreateSocket()
        {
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

        private void Receiver(Socket socket, CancellationToken cancellationToken)
        {
            if (socket == null)
            {
                throw new InvalidOperationException("Socket is not initialized.");
            }

            var receiveBuffer = new byte[BufferSize];
            while (socket.IsSocketConnected())
            {
                try
                {
                    var num = socket.Receive(receiveBuffer, receiveBuffer.Length, SocketFlags.None);
                    if (num > 0)
                    {
                        var receivedData = new byte[num];
                        Array.Copy(receiveBuffer, receivedData, num);

                        // Only a client that sent its own key expects one back; anything else is plain data,
                        // even if it happens to start with the key header.
                        if (awaitingPeerKey && StartsWith(receivedData, Encoding.GetBytes(RsaCipher.RsaKeyHeader)))
                        {
                            var rsaParams = RsaKeyCommand.ParsePublicKey(Encoding.GetString(receivedData));
                            MultiCipherEncryptionHandler.SetPeerPublicKey(RsaCipher.RsaKeyHeader, rsaParams);
                            awaitingPeerKey = false;
                            peerKeyExchangeCompleted.Set();
                        }
                        else
                        {
                            OnDataArrived(socket, receivedData);
                        }
                    }
                    else
                    {
                        // The peer closed the connection gracefully. Socket.Connected stays true, so
                        // without this the loop would spin on zero-byte reads forever.
                        break;
                    }
                }
                catch (Exception ex) when (ex is SocketException || ex is ObjectDisposedException)
                {
                    // Dispose() closes the socket to unblock Receive(); that is not an error.
                    if (!cancellationToken.IsCancellationRequested)
                    {
                        OnErrorOccurred(ex);
                    }
                    break;
                }
            }
        }

        private static bool StartsWith(byte[] data, byte[] prefix)
        {
            if (data.Length < prefix.Length)
            {
                return false;
            }

            for (var i = 0; i < prefix.Length; i++)
            {
                if (data[i] != prefix[i])
                {
                    return false;
                }
            }
            return true;
        }
    }
}
