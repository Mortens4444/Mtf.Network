using Mtf.Cryptography.Interfaces;
using Mtf.Network.Interfaces;
using System;

namespace Mtf.Network
{
    public class MultiCipherEncryptionHandler : IEncryptionHandler
    {
        private readonly ICipher[] decryptCiphers;
        private readonly ICipher[] encryptCiphers;

        public MultiCipherEncryptionHandler(ICipher[] ciphers)
        {
            decryptCiphers = ciphers ?? Array.Empty<ICipher>();
            encryptCiphers = (ICipher[])decryptCiphers.Clone();
        }

        public ICipher[] Ciphers => decryptCiphers;

        public byte[] Transform(byte[] data, bool encrypt)
        {
            return encrypt ? Encrypt(data) : Decrypt(data);
        }

        public byte[] Encrypt(byte[] data)
        {
            if (data == null)
            {
                return null;
            }
            if (data.Length == 0)
            {
                return data;
            }

            foreach (var cipher in encryptCiphers)
            {
                data = cipher.Encrypt(data);
            }
            return data;
        }

        public byte[] Decrypt(byte[] data)
        {
            if (data == null)
            {
                return null;
            }
            if (data.Length == 0)
            {
                return data;
            }

            for (int i = decryptCiphers.Length - 1; i >= 0; i--)
            {
                data = decryptCiphers[i].Decrypt(data);
            }
            return data;
        }

        // Asymmetric ciphers must encrypt with the peer's public key so the peer can decrypt with
        // its own private key; this replaces this side's own-keyed instance once that key arrives.
        public bool SetPeerEncryptionKey(string header, ICipher encryptOnlyCipher)
        {
            if (encryptOnlyCipher == null)
            {
                throw new ArgumentNullException(nameof(encryptOnlyCipher));
            }

            var found = false;
            for (int i = 0; i < encryptCiphers.Length; i++)
            {
                if (encryptCiphers[i] is IAsymmetricCipher asymmetricCipher && asymmetricCipher.Header == header)
                {
                    encryptCiphers[i] = encryptOnlyCipher;
                    found = true;
                }
            }
            return found;
        }
    }
}
