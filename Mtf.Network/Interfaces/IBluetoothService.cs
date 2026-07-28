using Mtf.Network.Models;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Mtf.Network.Interfaces
{
    public interface IBluetoothService
    {
        event EventHandler<BluetoothMessage> MessageReceived;

        Task<IReadOnlyList<BluetoothDeviceInfo>> GetPairedDevicesAsync();

        Task ConnectAsync(string deviceId, CancellationToken cancellationToken);

        Task SendAsync(byte[] data, CancellationToken cancellationToken);

        Task DisconnectAsync();
    }
}
