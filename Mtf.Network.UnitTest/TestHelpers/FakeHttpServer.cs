using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Mtf.Network.UnitTest.TestHelpers
{
    // Minimal raw-socket HTTP/1.1 server used to test HTTP-based clients without HttpListener's
    // URL-ACL/administrator requirements.
    internal sealed class FakeHttpServer : IDisposable
    {
        private readonly TcpListener listener;

        public FakeHttpServer()
        {
            listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
        }

        public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

        public Uri BaseUri => new Uri($"http://127.0.0.1:{Port}/soap");

        public string LastRequestHeaders { get; private set; }

        public string LastRequestBody { get; private set; }

        // Blocks until a client connects, reads exactly one request, and writes back the given response.
        public void HandleOneRequest(string responseBody, string statusLine = "HTTP/1.1 200 OK", string contentType = "text/xml")
        {
            using (var client = listener.AcceptTcpClient())
            using (var stream = client.GetStream())
            {
                ReadRequest(stream, out var headers, out var body);
                LastRequestHeaders = headers;
                LastRequestBody = body;

                var bodyBytes = Encoding.UTF8.GetBytes(responseBody ?? string.Empty);
                var responseHeader = $"{statusLine}\r\nContent-Type: {contentType}\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n";
                var headerBytes = Encoding.ASCII.GetBytes(responseHeader);
                stream.Write(headerBytes, 0, headerBytes.Length);
                stream.Write(bodyBytes, 0, bodyBytes.Length);
                stream.Flush();
            }
        }

        private static void ReadRequest(NetworkStream stream, out string headers, out string body)
        {
            var raw = new List<byte>();
            var singleByte = new byte[1];
            while (true)
            {
                var read = stream.Read(singleByte, 0, 1);
                if (read == 0)
                {
                    break;
                }
                raw.Add(singleByte[0]);
                var count = raw.Count;
                if (count >= 4 && raw[count - 4] == '\r' && raw[count - 3] == '\n' && raw[count - 2] == '\r' && raw[count - 1] == '\n')
                {
                    break;
                }
            }

            headers = Encoding.ASCII.GetString(raw.ToArray());

            var contentLength = 0;
            foreach (var line in headers.Split(new[] { "\r\n" }, StringSplitOptions.None))
            {
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                {
                    _ = int.TryParse(line.Substring("Content-Length:".Length).Trim(), out contentLength);
                }
            }

            var bodyBytes = new byte[contentLength];
            var totalRead = 0;
            while (totalRead < contentLength)
            {
                var read = stream.Read(bodyBytes, totalRead, contentLength - totalRead);
                if (read == 0)
                {
                    break;
                }
                totalRead += read;
            }
            body = Encoding.UTF8.GetString(bodyBytes);
        }

        public void Dispose()
        {
            listener.Stop();
        }
    }
}
