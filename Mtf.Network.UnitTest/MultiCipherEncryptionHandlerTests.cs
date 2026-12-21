using Mtf.Cryptography.AsymmetricCiphers;
using Mtf.Cryptography.Interfaces;
using Mtf.Cryptography.SymmetricCiphers;
using NUnit.Framework;
using System.Security.Cryptography;

namespace Mtf.Network.UnitTest
{
    [TestFixture]
    public class MultiCipherEncryptionHandlerTests
    {
        private sealed class DerivedRsaCipher : RsaCipher
        {
            public DerivedRsaCipher(RSAParameters parameters) : base(parameters) { }
        }

        private static RSAParameters CreateKey()
        {
            using (var rsa = new RSACng(2048))
            {
                return rsa.ExportParameters(true);
            }
        }

        [Test]
        public void SetPeerEncryptionKey_WithCovariantCipherArray_ReplacesEncryptCipher()
        {
            var ownCipher = new DerivedRsaCipher(CreateKey());
            var peerKey = CreateKey();
            // A DerivedRsaCipher[] binds directly to the ICipher[] parameter; storing a plain RsaCipher
            // into that array itself would throw ArrayTypeMismatchException.
            var handler = new MultiCipherEncryptionHandler(new[] { ownCipher });

            using (var peerCipher = new RsaCipher(peerKey))
            using (var peerDecryptor = new RsaCipher(peerKey))
            {
                Assert.That(handler.SetPeerEncryptionKey(RsaCipher.RsaKeyHeader, peerCipher), Is.True);

                var encrypted = handler.Encrypt(new byte[] { 1, 2, 3 });
                Assert.That(peerDecryptor.Decrypt(encrypted), Is.EqualTo(new byte[] { 1, 2, 3 }));
            }
            ownCipher.Dispose();
        }

        [Test]
        public void SetPeerPublicKey_UsesThePaddingOfTheOwnCipher()
        {
            var peerKey = CreateKey();
            using (var ownCipher = new RsaCipher(CreateKey(), useOaepPadding: false))
            using (var peerPkcs1Decryptor = new RsaCipher(peerKey, useOaepPadding: false))
            {
                var handler = new MultiCipherEncryptionHandler(new ICipher[] { ownCipher });

                Assert.That(handler.SetPeerPublicKey(RsaCipher.RsaKeyHeader, peerKey), Is.True);

                var encrypted = handler.Encrypt(new byte[] { 1, 2, 3 });
                Assert.That(peerPkcs1Decryptor.Decrypt(encrypted), Is.EqualTo(new byte[] { 1, 2, 3 }));
            }
        }

        [Test]
        public void SetPeerPublicKey_ReturnsFalse_WithoutRsaCipher()
        {
            var handler = new MultiCipherEncryptionHandler(new ICipher[] { new CaesarCipher(1) });

            Assert.That(handler.SetPeerPublicKey(RsaCipher.RsaKeyHeader, CreateKey()), Is.False);
        }

        [Test]
        public void SetPeerEncryptionKey_NeverDisposesTheCallersCipher()
        {
            using (var ownCipher = new RsaCipher(CreateKey()))
            using (var callerCipher = new RsaCipher(CreateKey()))
            {
                var handler = new MultiCipherEncryptionHandler(new ICipher[] { ownCipher });

                handler.SetPeerEncryptionKey(RsaCipher.RsaKeyHeader, callerCipher);
                handler.SetPeerPublicKey(RsaCipher.RsaKeyHeader, CreateKey());

                Assert.That(callerCipher.Encrypt(new byte[] { 1 }), Is.Not.Null);
            }
        }

        [Test]
        public void ResetPeerEncryptionKeys_RestoresOwnCipher_AfterSetPeerPublicKey()
        {
            using (var ownCipher = new RsaCipher(CreateKey()))
            {
                var handler = new MultiCipherEncryptionHandler(new ICipher[] { ownCipher });
                handler.SetPeerPublicKey(RsaCipher.RsaKeyHeader, CreateKey());

                handler.ResetPeerEncryptionKeys();

                Assert.That(ownCipher.Decrypt(handler.Encrypt(new byte[] { 1, 2, 3 })), Is.EqualTo(new byte[] { 1, 2, 3 }));
            }
        }

        [Test]
        public void ResetPeerEncryptionKeys_KeepsTheCallersCipher()
        {
            var peerKey = CreateKey();
            using (var ownCipher = new RsaCipher(CreateKey()))
            using (var callerCipher = new RsaCipher(peerKey))
            {
                var handler = new MultiCipherEncryptionHandler(new ICipher[] { ownCipher });
                handler.SetPeerEncryptionKey(RsaCipher.RsaKeyHeader, callerCipher);

                handler.ResetPeerEncryptionKeys();

                Assert.That(callerCipher.Decrypt(handler.Encrypt(new byte[] { 1, 2, 3 })), Is.EqualTo(new byte[] { 1, 2, 3 }));
            }
        }

        [Test]
        public void Constructor_CopiesCallerArray()
        {
            var ciphers = new ICipher[] { new CaesarCipher(1) };
            var handler = new MultiCipherEncryptionHandler(ciphers);

            ciphers[0] = new CaesarCipher(5);

            Assert.That(handler.Encrypt(new byte[] { 10 }), Is.EqualTo(new byte[] { 11 }));
            Assert.That(handler.Decrypt(new byte[] { 11 }), Is.EqualTo(new byte[] { 10 }));
        }

        [Test]
        public void MaxEncryptBlockSize_LeavesRoomForThePaddingOfACipherBeforeRsa()
        {
            using (var aes = new AesCipher(new byte[32], new byte[16]))
            using (var rsa = new RsaCipher(CreateKey()))
            {
                var handler = new MultiCipherEncryptionHandler(new ICipher[] { aes, rsa });

                var blockSize = handler.GetMaxEncryptBlockSize();

                Assert.That(() => handler.Encrypt(new byte[blockSize]), Throws.Nothing);
                Assert.That(() => handler.Encrypt(new byte[blockSize + 16]), Throws.InstanceOf<CryptographicException>());
            }
        }

        [Test]
        public void MaxEncryptBlockSize_IsTheRsaLimit_WhenNothingGrowsTheData()
        {
            using (var rsa = new RsaCipher(CreateKey()))
            {
                var handler = new MultiCipherEncryptionHandler(new ICipher[] { new CaesarCipher(3), rsa });

                // 2048-bit key with OAEP-SHA256: 256 - 66 bytes.
                Assert.That(handler.GetMaxEncryptBlockSize(), Is.EqualTo(190));
            }
        }

        [Test]
        public void ResetPeerEncryptionKeys_DoesNotBreakAnEncryptionInProgress()
        {
            // A send to all clients may be encrypting with a client's key while that client disconnects.
            var own = new RsaCipher(CreateKey());
            var handler = new MultiCipherEncryptionHandler(new ICipher[] { own });
            var peerKey = CreateKey();
            _ = handler.SetPeerPublicKey(RsaCipher.RsaKeyHeader, new RSAParameters { Modulus = peerKey.Modulus, Exponent = peerKey.Exponent });
            var peerCipher = GetEncryptCipher(handler);

            handler.ResetPeerEncryptionKeys();

            Assert.That(() => peerCipher.Encrypt(new byte[] { 1, 2, 3 }), Throws.Nothing);
        }

        private static ICipher GetEncryptCipher(MultiCipherEncryptionHandler handler)
        {
            var field = typeof(MultiCipherEncryptionHandler).GetField("encryptCiphers", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            return ((ICipher[])field.GetValue(handler))[0];
        }
    }
}
