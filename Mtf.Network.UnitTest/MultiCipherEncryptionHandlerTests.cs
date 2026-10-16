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
        public void Constructor_CopiesCallerArray()
        {
            var ciphers = new ICipher[] { new CaesarCipher(1) };
            var handler = new MultiCipherEncryptionHandler(ciphers);

            ciphers[0] = new CaesarCipher(5);

            Assert.That(handler.Encrypt(new byte[] { 10 }), Is.EqualTo(new byte[] { 11 }));
            Assert.That(handler.Decrypt(new byte[] { 11 }), Is.EqualTo(new byte[] { 10 }));
        }
    }
}
