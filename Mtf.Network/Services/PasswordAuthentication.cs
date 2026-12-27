using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace Mtf.Network.Services
{
    /// <summary>
    /// The password check of a connection (<see cref="Server.Password"/>, <see cref="Client.Password"/>), before anything
    /// else is sent on it. The password itself never goes over the network: the server sends a random challenge, the
    /// client answers with an HMAC of it under a key derived from the password, and the server checks that.
    /// </summary>
    /// <remarks>
    /// Without TLS somebody who records a check can still try to guess the password offline (the key derivation makes
    /// every guess slow, but a short password falls), and somebody between the two sides can take over the connection
    /// after the check. Use TLS as well where that matters.
    /// </remarks>
    internal sealed class PasswordAuthentication
    {
        /// <summary>
        /// How long the answer to a message of the check may take.
        /// </summary>
        internal const int DefaultTimeoutMilliseconds = 10 * 1000;

        /// <summary>
        /// The server answers a wrong password only after this, so that passwords cannot be tried quickly one after the other.
        /// </summary>
        internal const int FailureDelayMilliseconds = 1000;

        internal const int Iterations = 100 * 1000;

        /// <summary>
        /// A server may ask for more iterations, but not so many that the key derivation would hold up the client for long.
        /// </summary>
        internal const int MaxIterations = 2 * 1000 * 1000;

        private const int SaltLength = 16;
        private const int NonceLength = 32;
        private const int KeyLength = 32;
        private const int MaxLineLength = 512;

        private const string ChallengeHeader = "MTF-AUTH-CHALLENGE";
        private const string ResponseHeader = "MTF-AUTH-RESPONSE";
        private const string AcceptedLine = "MTF-AUTH-OK";
        private const string RejectedLine = "MTF-AUTH-FAILED";

        private readonly byte[] salt;
        private readonly byte[] key;

        /// <summary>
        /// Derives the key once: every check of the server uses it, so a check costs the server no key derivation.
        /// </summary>
        public PasswordAuthentication(string password)
        {
            if (String.IsNullOrEmpty(password))
            {
                throw new ArgumentException("The password cannot be empty.", nameof(password));
            }

            salt = CreateRandomBytes(SaltLength);
            key = DeriveKey(password, salt, Iterations);
        }

        public static byte[] Accepted => ToLine(AcceptedLine);

        public static byte[] Rejected => ToLine(RejectedLine);

        public static byte[] CreateNonce()
        {
            return CreateRandomBytes(NonceLength);
        }

        public byte[] CreateChallenge(byte[] nonce)
        {
            return ToLine(String.Join(" ", ChallengeHeader, Convert.ToBase64String(salt), Iterations.ToString(CultureInfo.InvariantCulture), Convert.ToBase64String(nonce)));
        }

        /// <summary>
        /// Whether the client's answer to the challenge with <paramref name="nonce"/> proves that it knows the password.
        /// </summary>
        public bool Verify(byte[] nonce, string responseLine)
        {
            var parts = responseLine?.Split(' ');
            if (parts == null || parts.Length != 2 || parts[0] != ResponseHeader)
            {
                return false;
            }

            byte[] mac;
            try
            {
                mac = Convert.FromBase64String(parts[1]);
            }
            catch (FormatException)
            {
                return false;
            }
            return FixedTimeEquals(ComputeMac(key, nonce), mac);
        }

        /// <summary>
        /// The client's answer to the server's challenge.
        /// </summary>
        /// <exception cref="InvalidDataException">The server did not send a challenge, e.g. because it has no password.</exception>
        public static byte[] CreateResponse(string password, string challengeLine)
        {
            var parts = challengeLine?.Split(' ');
            if (parts == null || parts.Length != 4 || parts[0] != ChallengeHeader)
            {
                throw new InvalidDataException("The server did not ask for the password; it may have none set.");
            }

            byte[] serverSalt;
            byte[] nonce;
            try
            {
                serverSalt = Convert.FromBase64String(parts[1]);
                nonce = Convert.FromBase64String(parts[3]);
            }
            catch (FormatException ex)
            {
                throw new InvalidDataException("The password challenge of the server is invalid.", ex);
            }
            if (!Int32.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var iterations) || iterations < 1 || iterations > MaxIterations)
            {
                throw new InvalidDataException($"The password challenge of the server asks for an invalid number of iterations ({parts[2]}).");
            }

            var clientKey = DeriveKey(password, serverSalt, iterations);
            return ToLine(String.Join(" ", ResponseHeader, Convert.ToBase64String(ComputeMac(clientKey, nonce))));
        }

        /// <exception cref="AuthenticationException">The server rejected the password.</exception>
        public static void CheckAnswer(string answerLine)
        {
            if (answerLine == AcceptedLine)
            {
                return;
            }

            throw answerLine == RejectedLine
                ? new AuthenticationException("The server rejected the password.")
                : (Exception)new InvalidDataException("The server answered the password check with something unexpected.");
        }

        /// <summary>
        /// Reads one line of the check. One byte at a time: what the other side sends after the line (e.g. the first
        /// frames of an image stream right after the check) must stay unread for the reading of the connection.
        /// </summary>
        /// <param name="read">Reads into the one-byte buffer; returns the count read, zero when the connection closed.</param>
        public static string ReadLine(Func<byte[], int> read)
        {
            var line = new List<byte>();
            var buffer = new byte[1];
            while (true)
            {
                if (read(buffer) == 0)
                {
                    throw new IOException("The connection closed during the password check.");
                }
                if (AddToLine(line, buffer[0]))
                {
                    return Encoding.ASCII.GetString(line.ToArray());
                }
            }
        }

        /// <inheritdoc cref="ReadLine(Func{byte[], int})"/>
        public static async Task<string> ReadLineAsync(Func<byte[], Task<int>> read)
        {
            var line = new List<byte>();
            var buffer = new byte[1];
            while (true)
            {
                if (await read(buffer).ConfigureAwait(false) == 0)
                {
                    throw new IOException("The connection closed during the password check.");
                }
                if (AddToLine(line, buffer[0]))
                {
                    return Encoding.ASCII.GetString(line.ToArray());
                }
            }
        }

        /// <summary>
        /// Returns true at the end of the line.
        /// </summary>
        private static bool AddToLine(List<byte> line, byte value)
        {
            if (value == '\n')
            {
                return true;
            }
            if (line.Count >= MaxLineLength)
            {
                throw new InvalidDataException("A message of the password check is too long.");
            }
            line.Add(value);
            return false;
        }

        private static byte[] ToLine(string text)
        {
            return Encoding.ASCII.GetBytes(text + "\n");
        }

        private static byte[] CreateRandomBytes(int length)
        {
            var bytes = new byte[length];
            using (var random = RandomNumberGenerator.Create())
            {
                random.GetBytes(bytes);
            }
            return bytes;
        }

        /// <summary>
        /// PBKDF2 with HMAC-SHA1: the only one .NET Framework 4.6.2 has, and both sides must use the same.
        /// </summary>
        private static byte[] DeriveKey(string password, byte[] salt, int iterations)
        {
#pragma warning disable CA5379 // SHA1 as the PRF of PBKDF2 is not weak; it is what every target framework supports.
#if NET5_0_OR_GREATER
            return Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA1, KeyLength);
#else
            using (var pbkdf2 = new Rfc2898DeriveBytes(password, salt, iterations))
            {
                return pbkdf2.GetBytes(KeyLength);
            }
#endif
#pragma warning restore CA5379
        }

        private static byte[] ComputeMac(byte[] macKey, byte[] nonce)
        {
            using (var hmac = new HMACSHA256(macKey))
            {
                return hmac.ComputeHash(nonce);
            }
        }

        internal static bool FixedTimeEquals(byte[] left, byte[] right)
        {
            if (left.Length != right.Length)
            {
                return false;
            }

            var difference = 0;
            for (var i = 0; i < left.Length; i++)
            {
                difference |= left[i] ^ right[i];
            }
            return difference == 0;
        }
    }
}
