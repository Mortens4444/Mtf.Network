using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Threading.Tasks;

namespace Mtf.Network.Services
{
    public static class NetUtils
    {
        public static Socket CreateSocket(IPAddress ip, int port, AddressFamily addressFamily, SocketType socketType, ProtocolType protocolType, bool server)
        {
            var socket = new Socket(addressFamily, socketType, protocolType);
            if (server)
            {
                // Port 0: the system picks a free port while binding. Probing for one first took time and could lose the
                // port to another program before the bind.
                try
                {
                    socket.Bind(new IPEndPoint(ip, port));
                    socket.Listen(Constants.MaxPendingConnections);
                }
                catch
                {
                    socket.Close();
                    throw;
                }
            }
            else
            {
                if (port == 0)
                {
                    port = GetFreePort();
                }

                var result = socket.BeginConnect(ip, port, null, null);
                var connected = result.AsyncWaitHandle.WaitOne(Constants.SocketConnectionTimeout, true);
                if (!connected)
                {
                    socket.Close();
                    throw new SocketException((int)SocketError.TimedOut);
                }

                try
                {
                    socket.EndConnect(result);
                }
                catch
                {
                    socket.Close();
                    throw;
                }
            }

            return socket;
        }

        public static int GetFreePort()
        {
            int port;
            var rnd = new Random(Environment.TickCount);

            do
            {
                port = rnd.Next(1024, 65535);
            }
            while (!IsPortAvailable(port));

            return port;
        }

        public static bool IsPortAvailable(int port)
        {
            try
            {
                var listener = new TcpListener(IPAddress.Loopback, port);
                listener.Start();
                listener.Stop();
                return true;
            }
            catch (SocketException)
            {
                return false;
            }
        }

        public static string FormatIPEndPoint(IPEndPoint ipEndPoint)
        {
            if (ipEndPoint == null)
            {
                throw new ArgumentNullException(nameof(ipEndPoint));
            }

            var addressBytes = ipEndPoint.Address.GetAddressBytes();
            var h1 = addressBytes[0];
            var h2 = addressBytes[1];
            var h3 = addressBytes[2];
            var h4 = addressBytes[3];

            var portBytes = BitConverter.GetBytes((ushort)ipEndPoint.Port);
            if (BitConverter.IsLittleEndian)
            {
                Array.Reverse(portBytes);
            }
            var p1 = portBytes[0];
            var p2 = portBytes[1];

            return $"{h1},{h2},{h3},{h4},{p1},{p2}";
        }

        public static async Task<IPAddress> GetExternalIpAddressAsync()
        {
#if NET452 || NET462 || NETSTANDARD2_0
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;

            using (var httpClient = new System.Net.Http.HttpClient())
#else
            var handler = new SocketsHttpHandler
            {
                SslOptions = new()
                {
                    EnabledSslProtocols = SslProtocols.Tls12
                }
            };

            using (var httpClient = new System.Net.Http.HttpClient(handler))
#endif
            {
                try
                {
                    var response = await httpClient.GetStringAsync(new Uri("http://icanhazip.com")).ConfigureAwait(false);
                    if (IPAddress.TryParse(response.Trim(), out var ipAddress))
                    {
                        return ipAddress;
                    }
                }
                catch { }

                return null;
            }
        }

        public static bool AreTheSameIp(string serverIp1, string serverIp2)
        {
            if (serverIp1 == serverIp2)
            {
                return true;
            }

            var localIps = GetLocalIPAddresses(AddressFamily.InterNetwork);
            if ((localIps.Any(ip => ip == serverIp1) || serverIp1 == "0.0.0.0") && (localIps.Any(ip => ip == serverIp2) || serverIp2 == "0.0.0.0"))
            {
                return true;
            }

            return false;
        }

        public static IEnumerable<string> GetLocalIPAddresses(AddressFamily addressFamily)
        {
            return Dns.GetHostEntry(Dns.GetHostName())
                      .AddressList
                      .Where(ip => ip.AddressFamily == addressFamily)
                      .Select(ip => ip.ToString());
        }
    }
}
