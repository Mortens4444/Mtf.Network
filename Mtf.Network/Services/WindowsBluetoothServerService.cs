using Mtf.Network.EventArg;
using Mtf.Network.Interfaces;
using System;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Networking.Sockets;
using Windows.Storage.Streams;

namespace Mtf.Network.Services
{
    public sealed class WindowsBluetoothServerService : IBluetoothServerService, IAsyncDisposable
    {
        private RfcommServiceProvider provider;
        private StreamSocketListener listener;
        private StreamSocket socket;
        private DataReader reader;
        private DataWriter writer;
        private CancellationToken listenCancellationToken;

        public event EventHandler<BluetoothMessageReceivedEventArgs> MessageReceived;

        public async Task StartListeningAsync(CancellationToken cancellationToken = default)
        {
            listenCancellationToken = cancellationToken;

            provider = await RfcommServiceProvider.CreateAsync(RfcommServiceId.SerialPort)
                .AsTask(cancellationToken);

            listener = new StreamSocketListener();
            listener.ConnectionReceived += OnConnectionReceived;

            await listener.BindServiceNameAsync(
                provider.ServiceId.AsString(),
                SocketProtectionLevel.BluetoothEncryptionAllowNullAuthentication)
                .AsTask(cancellationToken);

            provider.StartAdvertising(listener);
        }

        private async void OnConnectionReceived(
            StreamSocketListener sender,
            StreamSocketListenerConnectionReceivedEventArgs args)
        {
            DisconnectClientInternal();

            socket = args.Socket;

            reader = new DataReader(socket.InputStream)
            {
                InputStreamOptions = InputStreamOptions.Partial
            };

            writer = new DataWriter(socket.OutputStream);

            try
            {
                await StartReadLoopAsync(listenCancellationToken);
            }
            catch (Exception)
            {
                // The remote peer dropped the connection, or listening was cancelled/stopped.
            }
            finally
            {
                DisconnectClientInternal();
            }
        }

        private async Task StartReadLoopAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var size = await reader.LoadAsync(1024).AsTask(cancellationToken);
                if (size == 0)
                    break;

                var buffer = new byte[size];
                reader.ReadBytes(buffer);

                MessageReceived?.Invoke(
                    this,
                    new BluetoothMessageReceivedEventArgs(buffer));
            }
        }

        public async Task SendAsync(byte[] data, CancellationToken cancellationToken = default)
        {
            if (writer == null)
                throw new InvalidOperationException("No active connection.");

            writer.WriteBytes(data);
            await writer.StoreAsync().AsTask(cancellationToken);
        }

        public Task StopAsync()
        {
            provider?.StopAdvertising();
            provider = null;

            DisconnectClientInternal();

            listener?.Dispose();
            listener = null;

            return Task.CompletedTask;
        }

        public Task DisconnectAsync()
        {
            DisconnectClientInternal();
            return Task.CompletedTask;
        }

        private void DisconnectClientInternal()
        {
            reader?.Dispose();
            writer?.Dispose();
            socket?.Dispose();

            reader = null;
            writer = null;
            socket = null;
        }

        public async ValueTask DisposeAsync()
        {
            await StopAsync();
        }
    }
}
