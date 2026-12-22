using Mtf.Network.Interfaces;
using Mtf.Network.Services;
using Mtf.Network.UnitTest.TestHelpers;
using NUnit.Framework;
using System;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Mtf.Network.UnitTest
{
    [TestFixture]
    public class ImageCaptureServerTests
    {
        private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

        private sealed class FixedImageSource : IImageSource
        {
            private readonly byte[] bytes;

            public FixedImageSource(byte[] bytes)
            {
                this.bytes = bytes;
            }

            public Task<byte[]> CaptureAsync(CancellationToken token)
            {
                return Task.FromResult(bytes);
            }
        }

        private sealed class CompressibleImageSource : ICompressibleImageSource
        {
            public bool Compress { get; set; }

            public Task<byte[]> CaptureAsync(CancellationToken token)
            {
                return Task.FromResult(Compress ? TestImages.WebP(16, 16) : TestImages.Png(16, 16));
            }
        }

        private sealed class CountingImageSource : IImageSource
        {
            private readonly byte[] bytes = TestImages.WebP(16, 16);
            private readonly int captureMs;
            private int captures;

            public CountingImageSource(int captureMs)
            {
                this.captureMs = captureMs;
            }

            public int Captures => Volatile.Read(ref captures);

            public async Task<byte[]> CaptureAsync(CancellationToken token)
            {
                if (captureMs > 0)
                {
                    await Task.Delay(captureMs, token).ConfigureAwait(false);
                }

                _ = Interlocked.Increment(ref captures);
                return bytes;
            }
        }

        private static int CountCaptures(int captureMs, int fps, int durationMs)
        {
            var source = new CountingImageSource(captureMs);
            using (var server = new ImageCaptureServer(source, "id") { FPS = fps })
            using (var cts = new CancellationTokenSource())
            {
                _ = server.StartVideoCaptureServer(cts);
                try
                {
                    Thread.Sleep(durationMs);
                    return source.Captures;
                }
                finally
                {
                    server.Stop();
                }
            }
        }

        private static byte[] ReceiveAtLeast(ushort port, int count, int timeoutMs = 5000)
        {
            using (var socket = new TcpClient())
            {
                socket.Connect("127.0.0.1", port);
                socket.ReceiveTimeout = timeoutMs;
                using (var stream = socket.GetStream())
                using (var collected = new MemoryStream())
                {
                    var buffer = new byte[8192];
                    while (collected.Length < count)
                    {
                        var read = stream.Read(buffer, 0, buffer.Length);
                        if (read <= 0)
                        {
                            break;
                        }
                        collected.Write(buffer, 0, read);
                    }
                    return collected.ToArray();
                }
            }
        }

        private static void AssertStartsWith(byte[] actual, byte[] expectedPrefix)
        {
            Assert.That(actual.Length, Is.GreaterThanOrEqualTo(expectedPrefix.Length));
            for (var i = 0; i < expectedPrefix.Length; i++)
            {
                Assert.That(actual[i], Is.EqualTo(expectedPrefix[i]), $"Byte {i} differs.");
            }
        }

        [Test]
        public void Compress_DefaultsToTrue()
        {
            using (var server = new ImageCaptureServer(new FixedImageSource(TestImages.Png()), "id"))
            {
                Assert.That(server.Compress, Is.True);
            }
        }

        [Test]
        public void Compress_TakesInitialValueFromCompressibleSource()
        {
            var source = new CompressibleImageSource { Compress = false };
            using (var server = new ImageCaptureServer(source, "id"))
            {
                Assert.That(server.Compress, Is.False);
            }
        }

        [Test]
        public void Compress_PropagatesToCompressibleSource()
        {
            var source = new CompressibleImageSource { Compress = true };
            using (var server = new ImageCaptureServer(source, "id"))
            {
                server.Compress = false;
                Assert.That(source.Compress, Is.False);

                server.Compress = true;
                Assert.That(source.Compress, Is.True);
            }
        }

        [Test]
        public void ScreenRecorderImageSource_CompressesByDefault()
        {
            var source = new ScreenRecorderImageSource(new System.Drawing.Rectangle(0, 0, 1, 1));

            Assert.That(source.Compress, Is.True);
            Assert.That(new ScreenRecorderImageSource(new System.Drawing.Rectangle(0, 0, 1, 1), false).Compress, Is.False);
        }

        [Test]
        public void PngSource_WithCompress_IsSentAsWebP()
        {
            using (var server = new ImageCaptureServer(new FixedImageSource(TestImages.Png(16, 16)), "id"))
            using (var cts = new CancellationTokenSource())
            {
                var tcpServer = server.StartVideoCaptureServer(cts);
                try
                {
                    var received = ReceiveAtLeast(tcpServer.ListenerPortOfServer, FrameDecoder.WebPHeaderSize);

                    Assert.That(FrameDecoder.IsWebP(received, 0, received.Length), Is.True);
                }
                finally
                {
                    server.Stop();
                }
            }
        }

        [Test]
        public void PngSource_WithoutCompress_IsSentUntouched()
        {
            var png = TestImages.Png(16, 16);
            using (var server = new ImageCaptureServer(new FixedImageSource(png), "id") { Compress = false })
            using (var cts = new CancellationTokenSource())
            {
                var tcpServer = server.StartVideoCaptureServer(cts);
                try
                {
                    var received = ReceiveAtLeast(tcpServer.ListenerPortOfServer, png.Length);

                    AssertStartsWith(received, png);
                }
                finally
                {
                    server.Stop();
                }
            }
        }

        [Test]
        public void WebPSource_WithCompress_IsSentUntouched()
        {
            var webp = TestImages.WebP(16, 16);
            using (var server = new ImageCaptureServer(new FixedImageSource(webp), "id"))
            using (var cts = new CancellationTokenSource())
            {
                var tcpServer = server.StartVideoCaptureServer(cts);
                try
                {
                    var received = ReceiveAtLeast(tcpServer.ListenerPortOfServer, webp.Length);

                    AssertStartsWith(received, webp);
                }
                finally
                {
                    server.Stop();
                }
            }
        }

        [Test]
        public void UndecodableFrame_WithCompress_IsSentUntouchedAndReported()
        {
            var garbage = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16 };
            using (var server = new ImageCaptureServer(new FixedImageSource(garbage), "id"))
            using (var cts = new CancellationTokenSource())
            using (var errorRaised = new ManualResetEventSlim(false))
            {
                server.ErrorOccurred += (s, e) => errorRaised.Set();
                var tcpServer = server.StartVideoCaptureServer(cts);
                try
                {
                    var received = ReceiveAtLeast(tcpServer.ListenerPortOfServer, garbage.Length);

                    AssertStartsWith(received, garbage);
                    Assert.That(errorRaised.Wait(5000), Is.True);
                }
                finally
                {
                    server.Stop();
                }
            }
        }

        [Test]
        public void EndToEnd_VideoCaptureClientDecodesCompressedFrames()
        {
            using (var server = new ImageCaptureServer(new FixedImageSource(TestImages.Png(40, 30)), "id"))
            using (var cts = new CancellationTokenSource())
            using (var frameArrived = new ManualResetEventSlim(false))
            {
                var tcpServer = server.StartVideoCaptureServer(cts);
                var client = new VideoCaptureClient("127.0.0.1", tcpServer.ListenerPortOfServer);
                try
                {
                    System.Drawing.Size? size = null;
                    client.FrameArrived += (s, e) =>
                    {
                        size = e.Frame.Size;
                        e.Frame.Dispose();
                        frameArrived.Set();
                    };
                    client.Start(5000);

                    Assert.That(frameArrived.Wait(5000), Is.True);
                    Assert.That(size, Is.EqualTo(new System.Drawing.Size(40, 30)));
                }
                finally
                {
                    client.Dispose();
                    server.Stop();
                }
            }
        }

        [Test]
        public void FrameLargerThanTheSendBuffer_ArrivesInOnePiece()
        {
            // Frames used to be cut at the size of the send buffer with a line break after every piece, which broke
            // every frame larger than that.
            var frame = new byte[Constants.ImageBufferSize + 200 * 1024];
            new Random(5).NextBytes(frame);
            using (var server = new ImageCaptureServer(new FixedImageSource(frame), "id") { Compress = false, FPS = 5 })
            using (var cts = new CancellationTokenSource())
            {
                var tcpServer = server.StartVideoCaptureServer(cts);
                try
                {
                    var received = ReceiveAtLeast(tcpServer.ListenerPortOfServer, frame.Length);

                    AssertStartsWith(received, frame);
                }
                finally
                {
                    server.Stop();
                }
            }
        }

        [Test]
        public void ClientThatDoesNotRead_DoesNotHoldUpTheOthers()
        {
            const int fps = 20;
            var frame = new byte[1024 * 1024];
            new Random(6).NextBytes(frame);
            var source = new CountingFrameSource(frame);
            using (var server = new ImageCaptureServer(source, "id") { Compress = false, FPS = fps })
            using (var cts = new CancellationTokenSource())
            {
                var tcpServer = server.StartVideoCaptureServer(cts);
                try
                {
                    using (var stuck = new TcpClient())
                    using (var reader = new TcpClient())
                    {
                        stuck.ReceiveBufferSize = 8 * 1024;
                        stuck.Connect("127.0.0.1", tcpServer.ListenerPortOfServer);
                        reader.Connect("127.0.0.1", tcpServer.ListenerPortOfServer);
                        Assert.That(SpinWait.SpinUntil(() => tcpServer.ConnectedClients.Count == 2, 5000), Is.True);

                        // The stuck client's buffers are full after the first frame; then the reader must still get the
                        // frames at the full rate.
                        reader.ReceiveTimeout = 5000;
                        var stream = reader.GetStream();
                        var buffer = new byte[64 * 1024];
                        var capturesBefore = source.Captures;
                        long received = 0;
                        var clock = System.Diagnostics.Stopwatch.StartNew();
                        while (clock.ElapsedMilliseconds < 2000)
                        {
                            var read = stream.Read(buffer, 0, buffer.Length);
                            Assert.That(read, Is.GreaterThan(0));
                            received += read;
                        }
                        var captures = source.Captures - capturesBefore;

                        Assert.That(captures, Is.GreaterThanOrEqualTo(2 * fps * 7 / 10), "The capture was held up.");
                        Assert.That(received, Is.GreaterThanOrEqualTo((long)frame.Length * 2 * fps * 6 / 10), "The reader did not get the frames.");
                        Assert.That(tcpServer.ConnectedClients.Keys.Sum(s => server.GetSkippedFrames(s)), Is.GreaterThan(0), "The stuck client's frames were not skipped.");
                    }
                }
                finally
                {
                    server.Stop();
                }
            }
        }

        [Test]
        public void WithPassword_OnlyClientsThatKnowItGetFrames()
        {
            const string password = "image test password";
            using (var server = new ImageCaptureServer(new FixedImageSource(TestImages.WebP(16, 16)), "id") { Password = password, FPS = 10 })
            using (var cts = new CancellationTokenSource())
            {
                var tcpServer = server.StartVideoCaptureServer(cts);
                try
                {
                    using (var stranger = new TcpClient())
                    {
                        stranger.Connect("127.0.0.1", tcpServer.ListenerPortOfServer);
                        var socket = stranger.Client;
                        socket.ReceiveTimeout = 5000;
                        Assert.That(PasswordAuthentication.ReadLine(buffer => socket.Receive(buffer)), Does.StartWith("MTF-AUTH-CHALLENGE "));

                        // Nothing but the challenge: no frame.
                        socket.ReceiveTimeout = 1000;
                        var ex = Assert.Throws<SocketException>(() => socket.Receive(new byte[1024]));
                        Assert.That(ex.SocketErrorCode, Is.EqualTo(SocketError.TimedOut));
                    }

                    using (var frameArrived = new ManualResetEventSlim(false))
                    using (var client = new VideoCaptureClient("127.0.0.1", tcpServer.ListenerPortOfServer) { Password = password })
                    {
                        client.FrameArrived += (s, e) =>
                        {
                            e.Frame.Dispose();
                            frameArrived.Set();
                        };
                        client.Start(5000);

                        Assert.That(frameArrived.Wait(5000), Is.True);
                    }
                }
                finally
                {
                    server.Stop();
                }
            }
        }

        [Test]
        public void ClientThatDoesNotRead_IsDisconnectedAfterClientSendTimeout()
        {
            // The frames are sent asynchronously, which Socket.SendTimeout does not limit: the server enforces it itself.
            var frame = new byte[1024 * 1024];
            new Random(7).NextBytes(frame);
            using (var server = new ImageCaptureServer(new FixedImageSource(frame), "id") { Compress = false, FPS = 20 })
            using (var cts = new CancellationTokenSource())
            {
                var tcpServer = server.StartVideoCaptureServer(cts);
                tcpServer.ClientSendTimeout = 1000;
                try
                {
                    using (var stuck = new TcpClient())
                    {
                        stuck.ReceiveBufferSize = 8 * 1024;
                        stuck.Connect("127.0.0.1", tcpServer.ListenerPortOfServer);
                        Assert.That(SpinWait.SpinUntil(() => tcpServer.ConnectedClients.Count == 1, 5000), Is.True);

                        Assert.That(SpinWait.SpinUntil(() => tcpServer.ConnectedClients.Count == 0, 10000), Is.True, "The client that does not read was not disconnected.");
                    }
                }
                finally
                {
                    server.Stop();
                }
            }
        }

        private sealed class CountingFrameSource : IImageSource
        {
            private readonly byte[] frame;
            private int captures;

            public CountingFrameSource(byte[] frame)
            {
                this.frame = frame;
            }

            public int Captures => Volatile.Read(ref captures);

            public Task<byte[]> CaptureAsync(CancellationToken token)
            {
                _ = Interlocked.Increment(ref captures);
                return Task.FromResult(frame);
            }
        }

        [Test]
        public void FPS_CaptureTimeIsPartOfTheFrameInterval()
        {
            // 20 FPS is 50 ms per frame and the capture takes 40 ms of it. Waiting a whole interval after every capture
            // would give about 2000 / (40 + 50) = 22 frames.
            var captures = CountCaptures(40, 20, 2000);

            Assert.That(captures, Is.InRange(28, 42));
        }

        [Test]
        public void FPS_LimitsAFastSource()
        {
            var captures = CountCaptures(0, 10, 1000);

            Assert.That(captures, Is.InRange(8, 12));
        }

        [Test]
        public void StartVideoCaptureServer_WithoutTokenSourceDoesNotThrow()
        {
            var source = new CountingImageSource(0);
            using (var server = new ImageCaptureServer(source, "id"))
            {
                _ = server.StartVideoCaptureServer(null);
                try
                {
                    Assert.That(SpinWait.SpinUntil(() => source.Captures > 0, 5000), Is.True);
                }
                finally
                {
                    server.Stop();
                }
            }
        }

        [Test]
        public void Dispose_BeforeStart_DoesNotThrow()
        {
            var server = new ImageCaptureServer(new FixedImageSource(TestImages.Png()), "id");

            Assert.That(() => server.Dispose(), Throws.Nothing);
        }
    }
}
