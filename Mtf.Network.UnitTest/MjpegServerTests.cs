using Mtf.Network.Interfaces;
using Mtf.Network.UnitTest.TestHelpers;
using NUnit.Framework;
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Mtf.Network.UnitTest
{
    [TestFixture]
    public class MjpegServerTests
    {
        private const int WaitMilliseconds = 10000;

        private TestSource source;
        private MjpegServer server;
        private ConcurrentQueue<Exception> errors;

        [SetUp]
        public void SetUp()
        {
            source = new TestSource();
            errors = new ConcurrentQueue<Exception>();
            server = new MjpegServer("camera", "secret", IPAddress.Loopback) { FPS = 50 };
            server.ErrorOccurred += (sender, e) => errors.Enqueue(e.Exception);
            server.AddSource("screen/1", source);
            server.Start();
        }

        [TearDown]
        public void TearDown()
        {
            server.Dispose();
        }

        [Test]
        public async Task AViewerGetsTheImagesAsAnMjpegStream()
        {
            using (var client = CreateClient("camera:secret"))
            using (var response = await OpenAsync(client, "Screen/1?time=1").ConfigureAwait(false))
            {
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                Assert.That(response.Content.Headers.ContentType.ToString(), Is.EqualTo("multipart/x-mixed-replace; boundary=frame"));
                using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                {
                    var expected = source.Image;
                    Assert.That(ReadPart(stream), Is.EqualTo(expected));
                    Assert.That(ReadPart(stream), Is.EqualTo(expected));
                }
            }
        }

        [TestCase(null)]
        [TestCase("camera:wrong")]
        [TestCase("other:secret")]
        public async Task WithoutThePasswordThereIsNoImage(string credentials)
        {
            using (var client = CreateClient(credentials))
            using (var response = await OpenAsync(client, "screen/1").ConfigureAwait(false))
            {
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
                Assert.That(response.Headers.WwwAuthenticate.ToString(), Does.StartWith("Basic"));
            }
            Assert.That(source.Captures, Is.Zero);
        }

        [Test]
        public async Task AnUnknownNameIsNotFound()
        {
            using (var client = CreateClient("camera:secret"))
            using (var response = await OpenAsync(client, "screen/2").ConfigureAwait(false))
            {
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            }
        }

        [Test]
        public async Task TheSourceIsCapturedOnlyWhileItIsWatched()
        {
            using (var client = CreateClient("camera:secret"))
            {
                Assert.That(source.Captures, Is.Zero);
                for (var i = 0; i < 2; i++)
                {
                    using (var response = await OpenAsync(client, "screen/1").ConfigureAwait(false))
                    using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    {
                        _ = ReadPart(stream);
                        Assert.That(server.GetViewerCount("screen/1"), Is.EqualTo(1));
                    }

                    Assert.That(() => server.GetViewerCount("screen/1"), Is.Zero.After(WaitMilliseconds, 20));
                    await Task.Delay(300).ConfigureAwait(false);
                    var captures = source.Captures;
                    await Task.Delay(300).ConfigureAwait(false);
                    Assert.That(source.Captures, Is.EqualTo(captures));
                }
            }
        }

        [Test]
        public async Task AFailureIsReportedOnceAndTheStreamGoesOnAfterIt()
        {
            source.Error = "Screen 1 is not connected.";
            using (var client = CreateClient("camera:secret"))
            using (var response = await OpenAsync(client, "screen/1").ConfigureAwait(false))
            using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
            {
                Assert.That(() => source.Captures, Is.GreaterThanOrEqualTo(2).After(WaitMilliseconds, 20));
                source.Error = null;

                Assert.That(ReadPart(stream), Is.EqualTo(source.Image));
                Assert.That(errors, Has.Count.EqualTo(1));
            }
        }

        [Test]
        public async Task AnImageThatIsNotJpegIsConverted()
        {
            source.Image = TestImages.WebP(40, 30);
            using (var client = CreateClient("camera:secret"))
            using (var response = await OpenAsync(client, "screen/1").ConfigureAwait(false))
            using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
            {
                var part = ReadPart(stream);

                Assert.That(part[0], Is.EqualTo(0xFF));
                Assert.That(part[1], Is.EqualTo(0xD8));
                using (var image = Mtf.Network.Services.ImageUtils.ByteArrayToImage(part))
                {
                    Assert.That((image.Width, image.Height), Is.EqualTo((40, 30)));
                }
            }
        }

        [Test]
        public async Task TheStreamsEndWhenTheServerStops()
        {
            using (var client = CreateClient("camera:secret"))
            using (var response = await OpenAsync(client, "screen/1").ConfigureAwait(false))
            using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
            {
                _ = ReadPart(stream);
                server.Dispose();

                var ended = Task.Run(() =>
                {
                    try
                    {
                        while (stream.Read(new byte[65536], 0, 65536) > 0)
                        {
                        }
                    }
                    catch (IOException)
                    {
                    }
                });
                Assert.That(ended.Wait(WaitMilliseconds), Is.True);
            }
        }

        [Test]
        public async Task ASourceCanBeMadeWhenItIsAskedFor()
        {
            var asked = new ConcurrentQueue<string>();
            server.SourceResolver = name =>
            {
                asked.Enqueue(name);
                return name == "program/notepad++" ? source : null;
            };
            using (var client = CreateClient("camera:secret"))
            {
                for (var i = 0; i < 2; i++)
                {
                    using (var response = await OpenAsync(client, "program/notepad%2B%2B").ConfigureAwait(false))
                    using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    {
                        Assert.That(ReadPart(stream), Is.EqualTo(source.Image));
                        Assert.That(server.SourceNames, Is.EqualTo(new[] { "screen/1" }));
                        Assert.That(server.GetViewerCount("program/notepad++"), Is.EqualTo(1));
                    }
                    Assert.That(() => server.GetViewerCount("program/notepad++"), Is.Zero.After(WaitMilliseconds, 20));
                    await Task.Delay(100).ConfigureAwait(false);
                }
                using (var response = await OpenAsync(client, "program/other").ConfigureAwait(false))
                {
                    Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
                }
            }
            Assert.That(asked, Is.EqualTo(new[] { "program/notepad++", "program/notepad++", "program/other" }));
        }

        [Test]
        public async Task ANameIsNotResolvedWithoutThePassword()
        {
            var asked = false;
            server.SourceResolver = name => { asked = true; return source; };
            using (var client = CreateClient("camera:wrong"))
            using (var response = await OpenAsync(client, "program/notepad").ConfigureAwait(false))
            {
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            }
            Assert.That(asked, Is.False);
        }

        [Test]
        public async Task AnotherContentIsServedUntilItsClientLeaves()
        {
            var readers = new ConcurrentQueue<TestReader>();
            server.AddContent("sound", "audio/wav", () =>
            {
                var reader = new TestReader(Int32.MaxValue);
                readers.Enqueue(reader);
                return reader;
            });

            using (var client = CreateClient("camera:wrong"))
            using (var response = await OpenAsync(client, "sound").ConfigureAwait(false))
            {
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
                Assert.That(readers, Is.Empty);
            }

            using (var client = CreateClient("camera:secret"))
            using (var response = await OpenAsync(client, "Sound").ConfigureAwait(false))
            {
                Assert.That(response.Content.Headers.ContentType.ToString(), Is.EqualTo("audio/wav"));
                using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                {
                    var bytes = new byte[6];
                    for (var count = 0; count < bytes.Length;)
                    {
                        count += await stream.ReadAsync(bytes, count, bytes.Length - count).ConfigureAwait(false);
                    }
                    Assert.That(bytes, Is.EqualTo(new byte[] { 1, 1, 2, 2, 3, 3 }));
                }
            }

            Assert.That(readers.TryDequeue(out var opened), Is.True);
            Assert.That(() => opened.IsDisposed, Is.True.After(WaitMilliseconds, 20));
            Assert.That(opened.WasReadingWhenDisposed, Is.False);
            Assert.That(errors, Is.Empty);
        }

        [Test]
        public async Task AContentThatEndsClosesTheConnection()
        {
            server.AddContent("sound", "audio/wav", () => new TestReader(2));

            using (var client = CreateClient("camera:secret"))
            {
                Assert.That(await client.GetByteArrayAsync($"http://127.0.0.1:{server.ListenerPort}/sound").ConfigureAwait(false), Is.EqualTo(new byte[] { 1, 1, 2, 2 }));
            }
        }

        [Test]
        public void ANameIsUsedOnlyOnce()
        {
            server.AddContent("sound", "audio/wav", () => new TestReader(1));

            Assert.That(() => server.AddContent("SOUND", "audio/wav", () => new TestReader(1)), Throws.ArgumentException);
            Assert.That(() => server.AddContent("screen/1", "audio/wav", () => new TestReader(1)), Throws.ArgumentException);
            Assert.That(() => server.AddSource("sound", source), Throws.ArgumentException);
            Assert.That(() => server.AddContent("other", "audio/wav\r\nX: 1", () => new TestReader(1)), Throws.ArgumentException);
        }

        [Test]
        public void TheSettingsAreChecked()
        {
            Assert.That(() => new MjpegServer("camera", String.Empty), Throws.ArgumentException);
            Assert.That(() => new MjpegServer("cam:era", "secret"), Throws.ArgumentException);
            Assert.That(() => server.AddSource("screen/1", source), Throws.ArgumentException, "there is one already");
            Assert.That(() => server.AddSource("screen 2", source), Throws.ArgumentException);
            Assert.That(() => server.AddSource("/screen", source), Throws.ArgumentException);
            Assert.That(server.SourceNames, Is.EqualTo(new[] { "screen/1" }));
        }

        private static System.Net.Http.HttpClient CreateClient(string credentials)
        {
            var client = new System.Net.Http.HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            if (credentials != null)
            {
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(credentials)));
            }
            return client;
        }

        private Task<HttpResponseMessage> OpenAsync(System.Net.Http.HttpClient client, string name)
        {
            return client.GetAsync($"http://127.0.0.1:{server.ListenerPort}/{name}", HttpCompletionOption.ResponseHeadersRead);
        }

        private static byte[] ReadPart(Stream stream)
        {
            Assert.That(ReadLine(stream), Is.EqualTo("--frame"));
            Assert.That(ReadLine(stream), Is.EqualTo("Content-Type: image/jpeg"));
            var length = ReadLine(stream);
            Assert.That(length, Does.StartWith("Content-Length: "));
            Assert.That(ReadLine(stream), Is.Empty);
            var image = new byte[Int32.Parse(length.Substring("Content-Length: ".Length))];
            for (var i = 0; i < image.Length;)
            {
                var read = stream.Read(image, i, image.Length - i);
                Assert.That(read, Is.GreaterThan(0));
                i += read;
            }
            Assert.That(ReadLine(stream), Is.Empty);
            return image;
        }

        private static string ReadLine(Stream stream)
        {
            var line = new StringBuilder();
            while (true)
            {
                var value = stream.ReadByte();
                Assert.That(value, Is.GreaterThanOrEqualTo(0), "the stream ended");
                if (value == '\n')
                {
                    return line.ToString().TrimEnd('\r');
                }
                _ = line.Append((char)value);
            }
        }

        /// <summary>Two bytes at a time: 1 1, 2 2...</summary>
        private sealed class TestReader : IContentReader
        {
            private readonly int pieces;
            private int count;
            private volatile bool reading;

            public TestReader(int pieces)
            {
                this.pieces = pieces;
            }

            public volatile bool IsDisposed;

            public volatile bool WasReadingWhenDisposed;

            public async Task<byte[]> ReadAsync(CancellationToken cancellationToken)
            {
                reading = true;
                try
                {
                    await Task.Delay(5, cancellationToken).ConfigureAwait(false);
                    return count++ < pieces ? new[] { (byte)count, (byte)count } : null;
                }
                finally
                {
                    reading = false;
                }
            }

            public void Dispose()
            {
                WasReadingWhenDisposed = reading;
                IsDisposed = true;
            }
        }

        private sealed class TestSource : IImageSource
        {
            private int captures;

            public int Captures => Volatile.Read(ref captures);

            public byte[] Image { get; set; } = TestImages.Jpeg();

            public volatile string Error;

            public Task<byte[]> CaptureAsync(CancellationToken token)
            {
                _ = Interlocked.Increment(ref captures);
                var error = Error;
                if (error != null)
                {
                    throw new InvalidOperationException(error);
                }

                // A new array every time, as from a real source.
                return Task.FromResult((byte[])Image.Clone());
            }
        }
    }
}
