using Mtf.Cryptography.Interfaces;
using Mtf.Network.Interfaces;
using System;
using System.Collections.Generic;

namespace Mtf.Network
{
    public class MultiCipherEncryptionHandler : IEncryptionHandler
    {
        private readonly ICipher[] decryptCiphers;
        private readonly ICipher[] encryptCiphers;

        public MultiCipherEncryptionHandler(ICipher[] ciphers)
        {
            // Both arrays are fresh ICipher[] copies: the caller's array may be a covariant one (e.g. an
            // RsaCipher-derived[]) that rejects storing a plain RsaCipher, and later writes to it must not
            // change what this handler encrypts or decrypts with.
            decryptCiphers = Copy(ciphers ?? Array.Empty<ICipher>());
            encryptCiphers = Copy(decryptCiphers);
            Ciphers = Array.AsReadOnly(decryptCiphers);
        }

        public IReadOnlyList<ICipher> Ciphers { get; }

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

        private static ICipher[] Copy(ICipher[] source)
        {
            var copy = new ICipher[source.Length];
            Array.Copy(source, copy, source.Length);
            return copy;
        }
    }
}
