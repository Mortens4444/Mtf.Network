using Mtf.Network.EventArg;
using Mtf.Network.Interfaces;
using Mtf.Network.Services;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Mtf.Network
{
    /// <summary>
    /// Serves image sources (e.g. the screens of this computer, <see cref="ScreenCameraImageSource"/>) as IP cameras: <c>GET /name</c> answers with an
    /// MJPEG stream (multipart/x-mixed-replace), which browsers, VLC, FFmpeg, OpenCV and video recorders can read.
    /// <list type="bullet">
    /// <item>HTTP Basic authentication; without the user name and the password a client gets 401 and no image.</item>
    /// <item>The connection is not encrypted, like the one of most IP cameras: others who see the network traffic can see the images and the password.
    /// So by default only the programs of this computer can connect. Do not use a password that protects something else too.</item>
    /// <item>A source is captured only while somebody watches it, and once for all of its viewers. A slow viewer skips images instead of falling behind.</item>
    /// <item>It can serve other contents without an end too, with the same password (<see cref="AddContent"/>), e.g. a sound.</item>
    /// </list>
    /// </summary>
    public sealed class MjpegServer : IDisposable
    {
        private const string Boundary = "frame";
        private const int MaxRequestSize = 8192;
        private const int RequestTimeout = 10 * 1000;
        private const int DefaultFps = 5;

        /// <summary>The wait after a failed capture (ms).</summary>
        private const int FailureDelay = 1000;

        private readonly byte[] expectedCredentials;
        private readonly TcpListener listener;
        private readonly ConcurrentDictionary<string, Feed> feeds = new ConcurrentDictionary<string, Feed>(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, Content> contents = new ConcurrentDictionary<string, Content>(StringComparer.OrdinalIgnoreCase);
        private readonly CancellationTokenSource cancellationTokenSource = new CancellationTokenSource();
        private int started;
        private int disposed;

        /// <param name="ipAddress">The address it listens on. Null: 127.0.0.1, only the programs of this computer can connect. <see cref="IPAddress.Any"/>: every computer that reaches this one.</param>
        /// <param name="listenerPort">Zero: a free port, see <see cref="ListenerPort"/>.</param>
        public MjpegServer(string userName, string password, IPAddress ipAddress = null, ushort listenerPort = 0)
        {
            if (String.IsNullOrEmpty(userName) || userName.Contains(":"))
            {
                throw new ArgumentException("A user name without a colon is needed.", nameof(userName));
            }
            if (String.IsNullOrEmpty(password))
            {
                throw new ArgumentException("A password is needed: without one anybody who can connect would see the images.", nameof(password));
            }

            expectedCredentials = Encoding.UTF8.GetBytes($"{userName}:{password}");
            listener = new TcpListener(ipAddress ?? IPAddress.Loopback, listenerPort);
        }

        /// <summary>A source could not be captured (reported once until the reason changes), or the server failed.</summary>
        public event EventHandler<ExceptionEventArgs> ErrorOccurred;

        /// <summary>Images per second of every source. A source that is slower than this gives as many as it can.</summary>
        public int FPS { get; set; } = DefaultFps;

        /// <summary>
        /// Gives the image source of a name that was not added (null: there is none, the client gets 404), so sources can be made when somebody asks for them.
        /// The source is forgotten when its last viewer leaves. The name comes from the client: it can hold any characters.
        /// </summary>
        public Func<string, IImageSource> SourceResolver { get; set; }

        /// <summary>The port it listens on, after <see cref="Start"/>.</summary>
        public int ListenerPort => ((IPEndPoint)listener.LocalEndpoint).Port;

        /// <summary>The names of the added sources.</summary>
        public IReadOnlyCollection<string> SourceNames => feeds.Where(feed => !feed.Value.IsTemporary).Select(feed => feed.Key).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList();

        /// <param name="name">Its path in the URL, e.g. "screen/1": letters, digits, and the characters / - _ . are allowed.</param>
        /// <param name="imageSource">Images that are not JPEG are converted.</param>
        public void AddSource(string name, IImageSource imageSource)
        {
            if (!IsName(name))
            {
                throw new ArgumentException($"'{name}' cannot be the name of an image source.", nameof(name));
            }
            if (imageSource == null)
            {
                throw new ArgumentNullException(nameof(imageSource));
            }
            if (contents.ContainsKey(name) || !feeds.TryAdd(name, new Feed(imageSource)))
            {
                throw new ArgumentException($"There is an image source named '{name}' already.", nameof(name));
            }
        }

        /// <summary>Serves something else than images: <c>GET /name</c> answers with the pieces of a new reader until the client leaves or the reader ends.</summary>
        /// <param name="name">Its path in the URL, like the one of an image source.</param>
        /// <param name="contentType">For example "audio/wav".</param>
        /// <param name="open">Called for every client; its reader is disposed when the client leaves.</param>
        public void AddContent(string name, string contentType, Func<IContentReader> open)
        {
            if (!IsName(name))
            {
                throw new ArgumentException($"'{name}' cannot be the name of a content.", nameof(name));
            }
            if (String.IsNullOrEmpty(contentType) || contentType.Any(Char.IsControl))
            {
                throw new ArgumentException("A content type is needed.", nameof(contentType));
            }
            if (open == null)
            {
                throw new ArgumentNullException(nameof(open));
            }
            if (feeds.ContainsKey(name) || !contents.TryAdd(name, new Content(contentType, open)))
            {
                throw new ArgumentException($"'{name}' is served already.", nameof(name));
            }
        }

        public int GetViewerCount(string name)
        {
            return feeds.TryGetValue(name, out var feed) ? feed.Viewers : 0;
        }

        public void Start()
        {
            if (Interlocked.Exchange(ref started, 1) != 0)
            {
                throw new InvalidOperationException("The server was started already.");
            }

            listener.Start();
            _ = Task.Run(AcceptAsync);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0)
            {
                return;
            }

            // The token source is not disposed: the connections that are just ending still use it. It holds nothing that has to be released.
            cancellationTokenSource.Cancel();
            listener.Stop();
        }

        private static bool IsName(string name)
        {
            return !String.IsNullOrEmpty(name) && name.All(IsNameCharacter) && name[0] != '/';
        }

        private static bool IsNameCharacter(char character)
        {
            return (character >= 'a' && character <= 'z') || (character >= 'A' && character <= 'Z') || (character >= '0' && character <= '9')
                || character == '/' || character == '-' || character == '_' || character == '.';
        }

        private async Task AcceptAsync()
        {
            var token = cancellationTokenSource.Token;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    _ = Task.Run(() => ServeAsync(client, token));
                }
                catch (Exception ex) when (ex is SocketException || ex is ObjectDisposedException || ex is InvalidOperationException)
                {
                    if (token.IsCancellationRequested)
                    {
                        return;
                    }

                    OnErrorOccurred(ex);
                    await Task.Delay(FailureDelay).ConfigureAwait(false);
                }
            }
        }

        private async Task ServeAsync(TcpClient client, CancellationToken token)
        {
            using (client)
            {
                try
                {
                    client.NoDelay = true;
                    var stream = client.GetStream();
                    var reading = ReadRequestAsync(stream);
                    if (!await CompletesInTimeAsync(reading, RequestTimeout, token).ConfigureAwait(false))
                    {
                        return;
                    }

                    var request = reading.Result;
                    if (request == null)
                    {
                        return;
                    }

                    var credentials = GetCredentials(request);
                    if (credentials == null || !PasswordAuthentication.FixedTimeEquals(credentials, expectedCredentials))
                    {
                        // The first request of most programs has no password: it is answered at once. A wrong one waits, against guessing.
                        if (credentials != null)
                        {
                            await Task.Delay(PasswordAuthentication.FailureDelayMilliseconds, token).ConfigureAwait(false);
                        }
                        await AnswerAsync(stream, "401 Unauthorized", "WWW-Authenticate: Basic realm=\"Camera\", charset=\"UTF-8\"\r\n", token).ConfigureAwait(false);
                        return;
                    }

                    var requestLine = request[0].Split(' ');
                    if (requestLine.Length < 2 || requestLine[0] != "GET")
                    {
                        await AnswerAsync(stream, "405 Method Not Allowed", "Allow: GET\r\n", token).ConfigureAwait(false);
                        return;
                    }

                    var name = Uri.UnescapeDataString(requestLine[1].Split('?')[0]).TrimStart('/');
                    if (contents.TryGetValue(name, out var content))
                    {
                        await ServeContentAsync(stream, content, token).ConfigureAwait(false);
                        return;
                    }

                    var feed = GetFeed(name);
                    if (feed == null)
                    {
                        await AnswerAsync(stream, "404 Not Found", String.Empty, token).ConfigureAwait(false);
                        return;
                    }

                    try
                    {
                        await ServeFeedAsync(stream, feed, token).ConfigureAwait(false);
                    }
                    finally
                    {
                        if (feed.IsTemporary && feed.Viewers == 0)
                        {
                            _ = ((ICollection<KeyValuePair<string, Feed>>)feeds).Remove(new KeyValuePair<string, Feed>(name, feed));
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is SocketException || ex is ObjectDisposedException || ex is OperationCanceledException)
                {
                    // The client closed the connection, or the server stops.
                }
                catch (Exception ex)
                {
                    OnErrorOccurred(ex);
                }
            }
        }

        private Feed GetFeed(string name)
        {
            if (feeds.TryGetValue(name, out var feed))
            {
                return feed;
            }

            var source = SourceResolver?.Invoke(name);
            return source == null ? null : feeds.GetOrAdd(name, new Feed(source, true));
        }

        private static async Task ServeContentAsync(NetworkStream stream, Content content, CancellationToken token)
        {
            using (var leaving = CancellationTokenSource.CreateLinkedTokenSource(token))
            using (var reader = content.Open())
            {
                if (!await WriteAsync(stream, Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: {content.ContentType}\r\nCache-Control: no-cache\r\nConnection: close\r\n\r\n"), token).ConfigureAwait(false))
                {
                    return;
                }

                // The client sends nothing more: a completed read means that it closed the connection.
                var closed = stream.ReadAsync(new byte[1], 0, 1, token);
                while (true)
                {
                    var reading = reader.ReadAsync(leaving.Token);
                    if (await Task.WhenAny(reading, closed).ConfigureAwait(false) == closed)
                    {
                        // The reader is not disposed while it reads.
                        leaving.Cancel();
                        await reading.ConfigureAwait(false);
                        return;
                    }

                    var piece = await reading.ConfigureAwait(false);
                    if (piece == null || piece.Length == 0 || !await WriteAsync(stream, piece, token).ConfigureAwait(false))
                    {
                        return;
                    }
                }
            }
        }

        private async Task ServeFeedAsync(NetworkStream stream, Feed feed, CancellationToken token)
        {
            if (!await WriteAsync(stream, Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: multipart/x-mixed-replace; boundary={Boundary}\r\nCache-Control: no-cache\r\nConnection: close\r\n\r\n"), token).ConfigureAwait(false))
            {
                return;
            }

            if (feed.AddViewer())
            {
                _ = Task.Run(() => CaptureAsync(feed, token));
            }
            try
            {
                // The viewer sends nothing more: a completed read means that it closed the connection.
                var closed = stream.ReadAsync(new byte[1], 0, 1, token);
                var stopped = Task.Delay(Timeout.Infinite, token);
                byte[] sent = null;
                while (!token.IsCancellationRequested)
                {
                    var frame = feed.GetFrame(out var changed);
                    if (frame != null && !ReferenceEquals(frame, sent))
                    {
                        if (!await WriteAsync(stream, CreatePart(frame), token).ConfigureAwait(false))
                        {
                            return;
                        }
                        sent = frame;
                    }

                    if (await Task.WhenAny(changed, closed, stopped).ConfigureAwait(false) != changed)
                    {
                        return;
                    }
                }
            }
            finally
            {
                feed.RemoveViewer();
            }
        }

        /// <summary>Captures the source until its last viewer leaves.</summary>
        private async Task CaptureAsync(Feed feed, CancellationToken token)
        {
            string lastError = null;
            while (feed.GoesOn(token))
            {
                var started = DateTime.UtcNow;
                var delay = TimeSpan.FromSeconds(1.0 / Math.Max(1, FPS));
                try
                {
                    var image = ImageUtils.ToJpeg(await feed.Source.CaptureAsync(token).ConfigureAwait(false));
                    if (image != null)
                    {
                        feed.Publish(image);
                        lastError = null;
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    continue;
                }
                catch (Exception ex)
                {
                    // E.g. the screen of a locked computer. The last image is not repeated, so the viewers notice that there is no picture.
                    feed.Clear();
                    delay = TimeSpan.FromMilliseconds(FailureDelay);
                    if (lastError != ex.Message)
                    {
                        lastError = ex.Message;
                        OnErrorOccurred(ex);
                    }
                }

                // The time of the capture is a part of the interval. After a change of the clock it is at most one interval.
                var elapsed = DateTime.UtcNow - started;
                var wait = elapsed < TimeSpan.Zero ? delay : delay - elapsed;
                if (wait > TimeSpan.Zero)
                {
                    try
                    {
                        await Task.Delay(wait, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        // The server stops.
                    }
                }
            }
        }

        private static byte[] CreatePart(byte[] jpeg)
        {
            var header = Encoding.ASCII.GetBytes($"--{Boundary}\r\nContent-Type: image/jpeg\r\nContent-Length: {jpeg.Length.ToString(CultureInfo.InvariantCulture)}\r\n\r\n");
            var part = new byte[header.Length + jpeg.Length + 2];
            Buffer.BlockCopy(header, 0, part, 0, header.Length);
            Buffer.BlockCopy(jpeg, 0, part, header.Length, jpeg.Length);
            part[part.Length - 2] = (byte)'\r';
            part[part.Length - 1] = (byte)'\n';
            return part;
        }

        private static async Task AnswerAsync(NetworkStream stream, string status, string headers, CancellationToken token)
        {
            _ = await WriteAsync(stream, Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\n{headers}Content-Length: 0\r\nConnection: close\r\n\r\n"), token).ConfigureAwait(false);
        }

        /// <summary>False when the client did not take the data in time: it is disconnected then.</summary>
        private static Task<bool> WriteAsync(NetworkStream stream, byte[] data, CancellationToken token)
        {
            return CompletesInTimeAsync(stream.WriteAsync(data, 0, data.Length, token), Constants.ClientSendTimeout, token);
        }

        /// <summary>
        /// Waits for the task, but not longer than the time. The network streams of .NET Framework do not end a read or a write when it is cancelled,
        /// only when the connection is closed.
        /// </summary>
        private static async Task<bool> CompletesInTimeAsync(Task task, int milliseconds, CancellationToken token)
        {
            using (var waiting = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                var first = await Task.WhenAny(task, Task.Delay(milliseconds, waiting.Token)).ConfigureAwait(false);
                waiting.Cancel();
                if (first != task)
                {
                    return false;
                }

                await task.ConfigureAwait(false);
                return true;
            }
        }

        /// <summary>The lines of the request until the empty line; null when the client closed the connection or sent too much.</summary>
        private static async Task<string[]> ReadRequestAsync(NetworkStream stream)
        {
            var buffer = new byte[MaxRequestSize];
            var count = 0;
            while (count < buffer.Length)
            {
                var read = await stream.ReadAsync(buffer, count, buffer.Length - count).ConfigureAwait(false);
                if (read == 0)
                {
                    return null;
                }

                count += read;
                var text = Encoding.ASCII.GetString(buffer, 0, count);
                var end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (end >= 0)
                {
                    return text.Substring(0, end).Split(new[] { "\r\n" }, StringSplitOptions.None);
                }
            }
            return null;
        }

        private static byte[] GetCredentials(string[] request)
        {
            const string header = "Authorization:";
            const string scheme = "Basic ";
            var value = request.Skip(1).FirstOrDefault(line => line.StartsWith(header, StringComparison.OrdinalIgnoreCase))?.Substring(header.Length).Trim();
            if (value == null || !value.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            try
            {
                return Convert.FromBase64String(value.Substring(scheme.Length).Trim());
            }
            catch (FormatException)
            {
                return Array.Empty<byte>();
            }
        }

        private void OnErrorOccurred(Exception exception)
        {
            ErrorOccurred?.Invoke(this, new ExceptionEventArgs(exception));
        }

        private sealed class Content
        {
            public Content(string contentType, Func<IContentReader> open)
            {
                ContentType = contentType;
                Open = open;
            }

            public string ContentType { get; }

            public Func<IContentReader> Open { get; }
        }

        /// <summary>The newest image of a source, and the number of its viewers.</summary>
        private sealed class Feed
        {
            private readonly object sync = new object();
            private TaskCompletionSource<bool> changed = CreateSignal();
            private byte[] frame;
            private bool capturing;

            public Feed(IImageSource source, bool isTemporary = false)
            {
                Source = source;
                IsTemporary = isTemporary;
            }

            public IImageSource Source { get; }

            /// <summary>Made by <see cref="SourceResolver"/>.</summary>
            public bool IsTemporary { get; }

            public int Viewers { get; private set; }

            /// <summary>True when the capture has to be started.</summary>
            public bool AddViewer()
            {
                lock (sync)
                {
                    Viewers++;
                    if (capturing)
                    {
                        return false;
                    }
                    capturing = true;
                    return true;
                }
            }

            public void RemoveViewer()
            {
                lock (sync)
                {
                    Viewers--;
                }
            }

            /// <summary>False when the capture has to stop; the next viewer starts it again then.</summary>
            public bool GoesOn(CancellationToken token)
            {
                lock (sync)
                {
                    if (Viewers > 0 && !token.IsCancellationRequested)
                    {
                        return true;
                    }

                    capturing = false;
                    frame = null;
                    return false;
                }
            }

            /// <summary>The newest image (null: there is none now), and the task that completes when there is a newer one.</summary>
            public byte[] GetFrame(out Task change)
            {
                lock (sync)
                {
                    change = changed.Task;
                    return frame;
                }
            }

            public void Publish(byte[] image)
            {
                TaskCompletionSource<bool> signal;
                lock (sync)
                {
                    frame = image;
                    signal = changed;
                    changed = CreateSignal();
                }
                signal.SetResult(true);
            }

            /// <summary>A viewer that connects now does not get the last, outdated image.</summary>
            public void Clear()
            {
                lock (sync)
                {
                    frame = null;
                }
            }

            private static TaskCompletionSource<bool> CreateSignal()
            {
                return new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }
    }
}
