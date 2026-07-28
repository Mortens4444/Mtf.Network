using System;

namespace Mtf.Network.EventArg
{
    public class BluetoothMessageReceivedEventArgs : EventArgs
    {
        public byte[] Data { get; }

        public BluetoothMessageReceivedEventArgs(byte[] data)
        {
            Data = data ?? throw new ArgumentNullException(nameof(data));
        }
    }
}
