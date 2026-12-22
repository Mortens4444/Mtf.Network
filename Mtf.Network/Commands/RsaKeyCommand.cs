using Mtf.Cryptography.AsymmetricCiphers;
using Mtf.Cryptography.Converters;
using Mtf.Network.Interfaces;
using System;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace Mtf.Network.Commands
{
    public class RsaKeyCommand : ICommand
    {
        /// <summary>
        /// Ends a public key frame ("RSA key:" + Base64 key + terminator), because TCP may split the frame
        /// across reads or join it with the data that follows it.
        /// </summary>
        internal const string KeyTerminator = "\n";

        public bool CanHandle(string message) => message?.StartsWith(RsaCipher.RsaKeyHeader, StringComparison.InvariantCulture) ?? false;

        public void Execute(string message, Socket client, IServer server)
        {
            var rsaParams = ParsePublicKey(message);

            if (server is Server concreteServer)
            {
                concreteServer.SetClientPublicKey(client, rsaParams);

                // Answer only the client that sent its key, without waiting for the send. This runs in that client's
                // read loop: neither a slow other client nor this one (if it does not read) may stall it.
                concreteServer.QueueAsymmetricCiphersPublicKeys(client);
            }
            else
            {
                server.ClientPublicKeys[client] = rsaParams;
                server.SendAsymmetricCiphersPublicKeys();
            }
        }

        internal static RSAParameters ParsePublicKey(string message)
        {
            var key = message.Substring(RsaCipher.RsaKeyHeader.Length);
            var end = key.IndexOf(KeyTerminator, StringComparison.Ordinal);
            var base64 = (end < 0 ? key : key.Substring(0, end)).Trim();
            var keyBytes = Convert.FromBase64String(base64);
            return RsaParametersConverter.ToRSAParameters(keyBytes);
        }
    }
}
