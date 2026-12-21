using Mtf.Cryptography.AsymmetricCiphers;
using Mtf.Cryptography.Interfaces;
using Mtf.Network.Interfaces;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Security.Cryptography;

namespace Mtf.Network
{
    public class MultiCipherEncryptionHandler : IEncryptionHandler
    {
        private static readonly FieldInfo RsaPaddingField = typeof(RsaCipher).GetField("padding", BindingFlags.Instance | BindingFlags.NonPublic);

        private readonly ICipher[] decryptCiphers;
        private readonly ICipher[] encryptCiphers;

        // True where encryptCiphers holds a peer cipher this handler created (SetPeerPublicKey) and so owns.
        private readonly bool[] ownedPeerCiphers;

        public MultiCipherEncryptionHandler(ICipher[] ciphers)
        {
            // Both arrays are fresh ICipher[] copies: the caller's array may be a covariant one (e.g. an
            // RsaCipher-derived[]) that rejects storing a plain RsaCipher, and later writes to it must not
            // change what this handler encrypts or decrypts with.
            decryptCiphers = Copy(ciphers ?? Array.Empty<ICipher>());
            encryptCiphers = Copy(decryptCiphers);
            ownedPeerCiphers = new bool[decryptCiphers.Length];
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
        // The cipher stays the caller's: this handler never disposes it, and ResetPeerEncryptionKeys keeps it.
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
                    ReplaceEncryptCipher(i, encryptOnlyCipher, false);
                    found = true;
                }
            }
            return found;
        }

        /// <summary>
        /// Encrypts with the peer's RSA public key from now on, using the same padding as this side's own
        /// RSA cipher (the peer is expected to be configured alike). Returns false if there is no RSA
        /// cipher with the given header.
        /// </summary>
        public bool SetPeerPublicKey(string header, RSAParameters publicKey)
        {
            var found = false;
            for (int i = 0; i < decryptCiphers.Length; i++)
            {
                if (decryptCiphers[i] is RsaCipher ownCipher && ownCipher.Header == header)
                {
                    ReplaceEncryptCipher(i, new RsaCipher(publicKey, UsesOaepPadding(ownCipher)), true);
                    found = true;
                }
            }
            return found;
        }

        /// <summary>
        /// Drops the peer ciphers created by SetPeerPublicKey and encrypts with this side's own ciphers in their place
        /// again. Ciphers passed to SetPeerEncryptionKey are left as they are.
        /// </summary>
        public void ResetPeerEncryptionKeys()
        {
            for (int i = 0; i < encryptCiphers.Length; i++)
            {
                if (ownedPeerCiphers[i])
                {
                    ReplaceEncryptCipher(i, decryptCiphers[i], false);
                }
            }
        }

        /// <summary>
        /// Returns the longest data <see cref="Encrypt"/> can take at once: an RSA cipher encrypts only a little less
        /// than its key length, and the ciphers before it (e.g. AES padding) may make the data longer on its way there.
        /// Int32.MaxValue when no cipher limits it.
        /// </summary>
        internal int GetMaxEncryptBlockSize()
        {
            var ciphers = (ICipher[])encryptCiphers.Clone();
            var limit = Int32.MaxValue;
            foreach (var cipher in ciphers)
            {
                if (cipher is RsaCipher rsaCipher && rsaCipher.PublicKeyParameters.Modulus != null)
                {
                    limit = GetMaxRsaInput(rsaCipher);
                    break;
                }
            }
            if (limit == Int32.MaxValue || Fits(ciphers, limit))
            {
                return limit;
            }

            // The ciphers before the RSA one grow the data: find the longest block that still fits.
            var low = 1;
            var high = limit - 1;
            while (low < high)
            {
                var middle = low + ((high - low + 1) / 2);
                if (Fits(ciphers, middle))
                {
                    low = middle;
                }
                else
                {
                    high = middle - 1;
                }
            }
            return low;
        }

        /// <summary>
        /// Whether data of the given length gets through every cipher: each RSA cipher must get at most what its key
        /// can encrypt. The other ciphers are run on dummy data to see how long their output is.
        /// </summary>
        private static bool Fits(ICipher[] ciphers, int length)
        {
            var data = new byte[length];
            foreach (var cipher in ciphers)
            {
                if (cipher is RsaCipher rsaCipher && rsaCipher.PublicKeyParameters.Modulus != null)
                {
                    if (data.Length > GetMaxRsaInput(rsaCipher))
                    {
                        return false;
                    }
                    data = new byte[rsaCipher.PublicKeyParameters.Modulus.Length];
                }
                else
                {
                    data = cipher.Encrypt(data) ?? data;
                }
            }
            return true;
        }

        private static int GetMaxRsaInput(RsaCipher rsaCipher)
        {
            // OAEP with SHA-256 needs 2 * 32 + 2 bytes of the block, PKCS#1 v1.5 needs 11.
            var overhead = UsesOaepPadding(rsaCipher) ? 66 : 11;
            return Math.Max(1, rsaCipher.PublicKeyParameters.Modulus.Length - overhead);
        }

        private void ReplaceEncryptCipher(int index, ICipher cipher, bool owned)
        {
            // The replaced peer cipher is not disposed: another thread may be encrypting with it right now (e.g. a send to
            // all clients while one of them disconnects). The garbage collector frees it.
            encryptCiphers[index] = cipher;
            ownedPeerCiphers[index] = owned;
        }

        // RsaCipher does not expose its padding mode; fall back to its default (OAEP) if it cannot be read.
        private static bool UsesOaepPadding(RsaCipher cipher)
        {
            return !(RsaPaddingField?.GetValue(cipher) is RSAEncryptionPadding padding) || padding.Mode == RSAEncryptionPaddingMode.Oaep;
        }

        private static ICipher[] Copy(ICipher[] source)
        {
            var copy = new ICipher[source.Length];
            Array.Copy(source, copy, source.Length);
            return copy;
        }
    }
}
