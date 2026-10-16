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
        public bool CanHandle(string message) => message?.StartsWith(RsaCipher.RsaKeyHeader, StringComparison.InvariantCulture) ?? false;

        public void Execute(string message, Socket client, IServer server)
        {
            var rsaParams = ParsePublicKey(message);

            if (server is Server concreteServer)
            {
                concreteServer.SetClientPublicKey(client, rsaParams);

                // Answer only the client that sent its key. This runs on that client's read callback, so
                // a slow or broken other client must not be able to stall or fail this handshake.
                concreteServer.SendAsymmetricCiphersPublicKeys(client);
            }
            else
            {
                server.ClientPublicKeys[client] = rsaParams;
                server.SendAsymmetricCiphersPublicKeys();
            }
        }

        internal static RSAParameters ParsePublicKey(string message)
        {
            var base64 = message.Substring(RsaCipher.RsaKeyHeader.Length).Trim();
            var keyBytes = Convert.FromBase64String(base64);
            return RsaParametersConverter.ToRSAParameters(keyBytes);
        }
    }
}
