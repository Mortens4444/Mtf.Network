using Mtf.Network.EventArg;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Mtf.Network.Interfaces
{
    public interface IBluetoothServerService
    {
        event EventHandler<BluetoothMessageReceivedEventArgs> MessageReceived;

        Task StartListeningAsync(CancellationToken cancellationToken = default);

        Task SendAsync(byte[] data, CancellationToken cancellationToken = default);

        Task DisconnectAsync();

        Task StopAsync();
    }
}
