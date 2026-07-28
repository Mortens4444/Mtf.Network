using System.Text;

namespace Mtf.Network.Models
{
    public sealed class BluetoothMessage
    {
        public byte[] Data { get; set; }

        public override string ToString()
        {
            return Data == null ? string.Empty : Encoding.UTF8.GetString(Data);
        }
    }
}
