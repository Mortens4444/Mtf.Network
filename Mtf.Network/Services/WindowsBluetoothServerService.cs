using Mtf.Network.EventArg;
using Mtf.Network.Interfaces;
using Mtf.Network;
using System;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Networking.Sockets;
using Windows.Storage.Streams;

namespace Mtf.Network.Services
{
    public sealed class WindowsBluetoothServerService : Disposable, IBluetoothServerService, IAsyncDisposable
    {
        private RfcommServiceProvider provider;
        private StreamSocketListener listener;
        private BluetoothConnection connection;
        private CancellationToken listenCancellationToken;

        public event EventHandler<BluetoothMessageReceivedEventArgs> MessageReceived;

        public async Task StartListeningAsync(CancellationToken cancellationToken = default)
        {
            StopInternal();
            listenCancellationToken = cancellationToken;

            provider = await RfcommServiceProvider.CreateAsync(RfcommServiceId.SerialPort)
                .AsTask(cancellationToken).ConfigureAwait(false);

            listener = new StreamSocketListener();
            listener.ConnectionReceived += OnConnectionReceived;

            await listener.BindServiceNameAsync(
                provider.ServiceId.AsString(),
                SocketProtectionLevel.BluetoothEncryptionAllowNullAuthentication)
                .AsTask(cancellationToken).ConfigureAwait(false);

            provider.StartAdvertising(listener);
        }

        private async void OnConnectionReceived(
            StreamSocketListener sender,
            StreamSocketListenerConnectionReceivedEventArgs args)
        {
            try
            {
                BluetoothConnection newConnection;
                try
                {
                    newConnection = new BluetoothConnection(args.Socket);
                }
                catch (Exception)
                {
                    args.Socket?.Dispose();
                    return;
                }

                Interlocked.Exchange(ref connection, newConnection)?.Dispose();

                try
                {
                    await StartReadLoopAsync(newConnection, listenCancellationToken).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // The remote peer dropped the connection, or listening was cancelled/stopped.
                }
                finally
                {
                    if (Interlocked.CompareExchange(ref connection, null, newConnection) == newConnection)
                    {
                        newConnection.Dispose();
                    }
                }
            }
            catch (Exception)
            {
                // An async void event handler must never let an exception escape.
            }
        }

        private async Task StartReadLoopAsync(BluetoothConnection activeConnection, CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var size = await activeConnection.Reader.LoadAsync(1024).AsTask(cancellationToken).ConfigureAwait(false);
                if (size == 0)
                    break;

                var buffer = new byte[size];
                activeConnection.Reader.ReadBytes(buffer);

                MessageReceived?.Invoke(
                    this,
                    new BluetoothMessageReceivedEventArgs(buffer));
            }
        }

        public async Task SendAsync(byte[] data, CancellationToken cancellationToken = default)
        {
            var current = connection ?? throw new InvalidOperationException("No active connection.");
            current.Writer.WriteBytes(data);
            await current.Writer.StoreAsync().AsTask(cancellationToken).ConfigureAwait(false);
        }

        public Task StopAsync()
        {
            StopInternal();
            return Task.CompletedTask;
        }

        public Task DisconnectAsync()
        {
            DisconnectClientInternal();
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return default;
        }

        protected override void DisposeManagedResources()
        {
            StopInternal();
        }

        private void StopInternal()
        {
            if (listener != null)
            {
                listener.ConnectionReceived -= OnConnectionReceived;
            }

            provider?.StopAdvertising();
            provider = null;

            DisconnectClientInternal();

            listener?.Dispose();
            listener = null;
        }

        private void DisconnectClientInternal()
        {
            Interlocked.Exchange(ref connection, null)?.Dispose();
        }

        private sealed class BluetoothConnection : IDisposable
        {
            public StreamSocket Socket { get; }

            public DataReader Reader { get; }

            public DataWriter Writer { get; }

            public BluetoothConnection(StreamSocket socket)
            {
                Socket = socket;
                Reader = new DataReader(socket.InputStream)
                {
                    InputStreamOptions = InputStreamOptions.Partial
                };
                Writer = new DataWriter(socket.OutputStream);
            }

            public void Dispose()
            {
                Reader.Dispose();
                Writer.Dispose();
                Socket.Dispose();
            }
        }
    }
}
