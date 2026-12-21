using System;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Tasks;

namespace Mtf.Network.Services
{
    /// <summary>
    /// Helpers for connections wrapped in TLS.
    /// </summary>
    public static class TlsSupport
    {
        /// <summary>
        /// How long a TLS handshake may take.
        /// </summary>
        public const int HandshakeTimeoutMilliseconds = 10 * 1000;

        /// <summary>
        /// The protocols asked for where the runtime cannot choose: TLS 1.2. On .NET 5 and later the operating system
        /// chooses (TLS 1.2 or 1.3).
        /// </summary>
        internal const SslProtocols LegacyProtocols = SslProtocols.Tls12;

        /// <summary>
        /// Returns the SHA-256 hash of the certificate as upper case hex digits: what a client pins in
        /// <see cref="Client.TlsServerCertificateHash"/>.
        /// </summary>
        public static string GetCertificateHash(X509Certificate certificate)
        {
            if (certificate == null)
            {
                throw new ArgumentNullException(nameof(certificate));
            }

            using (var sha256 = SHA256.Create())
            {
                var hash = sha256.ComputeHash(certificate.GetRawCertData());
                var builder = new StringBuilder(hash.Length * 2);
                foreach (var b in hash)
                {
                    _ = builder.Append(b.ToString("X2", CultureInfo.InvariantCulture));
                }
                return builder.ToString();
            }
        }

        /// <summary>
        /// Compares a hash given by the user (upper or lower case, colons, spaces or dashes allowed between the digits) with the certificate's.
        /// </summary>
        internal static bool HashMatches(string expectedHash, X509Certificate certificate)
        {
            if (certificate == null || String.IsNullOrWhiteSpace(expectedHash))
            {
                return false;
            }

            var normalized = new StringBuilder(expectedHash.Length);
            foreach (var c in expectedHash)
            {
                if (c != ':' && c != ' ' && c != '-')
                {
                    _ = normalized.Append(c);
                }
            }
            return String.Equals(normalized.ToString(), GetCertificateHash(certificate), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Waits for a handshake and throws its own exception (e.g. <see cref="AuthenticationException"/>) if it failed.
        /// </summary>
        internal static void Complete(Task handshake)
        {
            try
            {
                if (!handshake.Wait(HandshakeTimeoutMilliseconds))
                {
                    // Closing the connection ends the handshake; its failure then needs no observer.
                    _ = handshake.ContinueWith(t => t.Exception, TaskScheduler.Default);
                    throw new TimeoutException($"The TLS handshake did not complete within {HandshakeTimeoutMilliseconds} ms.");
                }
            }
            catch (AggregateException ex) when (ex.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }
    }
}
