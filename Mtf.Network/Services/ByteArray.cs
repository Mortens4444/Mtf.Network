using System;

namespace Mtf.Network.Services
{
    /// <summary>
    /// Small helpers for searching and cutting byte arrays.
    /// </summary>
    internal static class ByteArray
    {
        public static bool StartsWith(byte[] data, byte[] value)
        {
            return data.Length >= value.Length && Matches(data, 0, value, value.Length);
        }

        public static int IndexOf(byte[] data, byte[] value, int startIndex)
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

        public static bool Matches(byte[] data, int offset, byte[] value, int length)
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

        public static byte[] Slice(byte[] data, int offset, int count)
        {
            var result = new byte[count];
            Buffer.BlockCopy(data, offset, result, 0, count);
            return result;
        }

        public static byte[] Concat(byte[] first, byte[] second)
        {
            var result = new byte[first.Length + second.Length];
            Buffer.BlockCopy(first, 0, result, 0, first.Length);
            Buffer.BlockCopy(second, 0, result, first.Length, second.Length);
            return result;
        }
    }
}
