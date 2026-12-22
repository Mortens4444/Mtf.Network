using Mtf.Network.UnitTest.TestHelpers;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading;

namespace Mtf.Network.UnitTest
{
    [TestFixture]
    public class VideoCaptureClientTests
    {
        private sealed class Harness : IDisposable
        {
            public FakeTcpServer Server { get; } = new FakeTcpServer();
            public VideoCaptureClient Client { get; }
            public List<Size> Frames { get; } = new List<Size>();
            public List<Exception> Errors { get; } = new List<Exception>();
            private readonly SemaphoreSlim frameArrived = new SemaphoreSlim(0);
            private readonly SemaphoreSlim errorArrived = new SemaphoreSlim(0);

            public Harness()
            {
                Client = new VideoCaptureClient("127.0.0.1", Server.Port);
                Client.FrameArrived += (s, e) =>
                {
                    lock (Frames)
                    {
                        Frames.Add(e.Frame.Size);
                    }
                    e.Frame.Dispose();
                    frameArrived.Release();
                };
                Client.ErrorOccurred += (s, e) =>
                {
                    lock (Errors)
                    {
                        Errors.Add(e.Exception);
                    }
                    errorArrived.Release();
                };
                Client.Start(5000);
                Server.AcceptOne();
            }

            public void Send(params byte[][] parts)
            {
                foreach (var part in parts)
                {
                    Server.Send(part);
                    Thread.Sleep(50);
                }
            }

            public bool WaitForFrames(int count, int timeoutMs = 5000)
            {
                for (var i = 0; i < count; i++)
                {
                    if (!frameArrived.Wait(timeoutMs))
                    {
                        return false;
                    }
                }
                return true;
            }

            public bool WaitForError(int timeoutMs = 5000)
            {
                return errorArrived.Wait(timeoutMs);
            }

            public void Dispose()
            {
                Client.Dispose();
                Server.Dispose();
                frameArrived.Dispose();
                errorArrived.Dispose();
            }
        }

        private static byte[] Slice(byte[] source, int offset, int count)
        {
            var result = new byte[count];
            Buffer.BlockCopy(source, offset, result, 0, count);
            return result;
        }

        [Test]
        public void Stop_WhileAFrameArrivedHandlerWaitsForTheCaller_ReturnsAtOnce()
        {
            // Like a WinForms handler that Invokes the UI thread while that thread calls Stop(): Stop() used to wait for
            // the receiving thread, which waited for the caller, until the dispose timeout (3 s).
            using (var server = new FakeTcpServer())
            using (var client = new VideoCaptureClient("127.0.0.1", server.Port))
            using (var inHandler = new ManualResetEventSlim(false))
            using (var release = new ManualResetEventSlim(false))
            {
                client.FrameArrived += (s, e) =>
                {
                    e.Frame.Dispose();
                    inHandler.Set();
                    _ = release.Wait(5000);
                };
                client.Start(5000);
                server.AcceptOne();
                server.Send(TestImages.WebP(16, 16));
                Assert.That(inHandler.Wait(5000), Is.True);

                var clock = Stopwatch.StartNew();
                client.Stop();
                clock.Stop();
                release.Set();

                Assert.That(clock.ElapsedMilliseconds, Is.LessThan(1000));
            }
        }

        [Test]
        public void Stop_FromAFrameArrivedHandler_ReturnsAtOnce()
        {
            using (var server = new FakeTcpServer())
            using (var client = new VideoCaptureClient("127.0.0.1", server.Port))
            using (var stopped = new ManualResetEventSlim(false))
            {
                long elapsed = -1;
                client.FrameArrived += (s, e) =>
                {
                    e.Frame.Dispose();
                    var clock = Stopwatch.StartNew();
                    client.Stop();
                    elapsed = clock.ElapsedMilliseconds;
                    stopped.Set();
                };
                client.Start(5000);
                server.AcceptOne();
                server.Send(TestImages.WebP(16, 16));

                Assert.That(stopped.Wait(10000), Is.True);
                Assert.That(elapsed, Is.LessThan(1000));
            }
        }

        [Test]
        public void WebPFrame_SentWhole_IsDecoded()
        {
            using (var harness = new Harness())
            {
                harness.Send(TestImages.WebP(40, 30));

                Assert.That(harness.WaitForFrames(1), Is.True);
                Assert.That(harness.Frames, Is.EqualTo(new[] { new Size(40, 30) }));
                Assert.That(harness.Errors, Is.Empty);
            }
        }

        [Test]
        public void WebPFrame_SplitInsideHeaderAndPayload_IsDecodedOnce()
        {
            var webp = TestImages.WebP(40, 30);
            using (var harness = new Harness())
            {
                harness.Send(Slice(webp, 0, 6), Slice(webp, 6, 10), Slice(webp, 16, webp.Length - 16));

                Assert.That(harness.WaitForFrames(1), Is.True);
                Assert.That(harness.Frames, Is.EqualTo(new[] { new Size(40, 30) }));
                Assert.That(harness.Errors, Is.Empty);
            }
        }

        [Test]
        public void TwoWebPFrames_InOneChunk_AreBothDecoded()
        {
            var first = TestImages.WebP(40, 30);
            var second = TestImages.WebP(20, 10, seed: 1);
            using (var harness = new Harness())
            {
                harness.Send(first.Concat(second).ToArray());

                Assert.That(harness.WaitForFrames(2), Is.True);
                Assert.That(harness.Frames, Is.EqualTo(new[] { new Size(40, 30), new Size(20, 10) }));
            }
        }

        [Test]
        public void PngFrame_IsStillDecoded()
        {
            var png = TestImages.Png(24, 16);
            using (var harness = new Harness())
            {
                harness.Send(Slice(png, 0, png.Length / 2), Slice(png, png.Length / 2, png.Length - png.Length / 2));

                Assert.That(harness.WaitForFrames(1), Is.True);
                Assert.That(harness.Frames, Is.EqualTo(new[] { new Size(24, 16) }));
            }
        }

        [Test]
        public void MixedStream_TextPngAndWebP_DecodesEveryImage()
        {
            var png = TestImages.Png(24, 16);
            var webp = TestImages.WebP(40, 30);
            var webp2 = TestImages.WebP(8, 8, seed: 2);
            using (var harness = new Harness())
            {
                harness.Send(Encoding.ASCII.GetBytes("ImageSourceFailure|screen"), webp, png, webp2);

                Assert.That(harness.WaitForFrames(3), Is.True);
                Assert.That(harness.Frames, Is.EqualTo(new[] { new Size(40, 30), new Size(24, 16), new Size(8, 8) }));
            }
        }

        [Test]
        public void RiffHeaderWithImpossibleLength_IsReportedAndSkipped()
        {
            var bogus = Encoding.ASCII.GetBytes("RIFF????WEBP");
            bogus[4] = 0xFF;
            bogus[5] = 0xFF;
            bogus[6] = 0xFF;
            bogus[7] = 0x7F; // announces a 2 GB frame
            var webp = TestImages.WebP(40, 30);
            using (var harness = new Harness())
            {
                harness.Send(bogus.Concat(webp).ToArray());

                Assert.That(harness.WaitForError(), Is.True);
                Assert.That(harness.WaitForFrames(1), Is.True);
                Assert.That(harness.Frames, Is.EqualTo(new[] { new Size(40, 30) }));
            }
        }

        /// <summary>
        /// Feeds the bytes straight into the frame parser, <paramref name="pieceSize"/> bytes at a time, and returns the
        /// sizes of the frames that arrived.
        /// </summary>
        private static List<Size> Parse(byte[] stream, int pieceSize, List<Exception> errors, int maxFrameLength = 64 * 1024 * 1024)
        {
            var frames = new List<Size>();
            using (var client = new VideoCaptureClient("127.0.0.1", 1) { MaxFrameLength = maxFrameLength })
            {
                client.FrameArrived += (s, e) =>
                {
                    frames.Add(e.Frame.Size);
                    e.Frame.Dispose();
                };
                client.ErrorOccurred += (s, e) => errors.Add(e.Exception);
                for (var offset = 0; offset < stream.Length; offset += pieceSize)
                {
                    client.ProcessReceivedBytes(Slice(stream, offset, Math.Min(pieceSize, stream.Length - offset)));
                }
            }
            return frames;
        }

        [TestCase(1)]
        [TestCase(3)]
        [TestCase(7)]
        [TestCase(1000)]
        public void FramesFedInSmallPieces_AreEachDecodedOnce(int pieceSize)
        {
            var stream = Encoding.ASCII.GetBytes("ImageSourceFailure|screen\r\n")
                .Concat(TestImages.Png(24, 16))
                .Concat(TestImages.WebP(40, 30))
                .Concat(Encoding.ASCII.GetBytes("\r\n"))
                .Concat(TestImages.Png(10, 12, seed: 3))
                .ToArray();
            var errors = new List<Exception>();

            var frames = Parse(stream, pieceSize, errors);

            Assert.That(frames, Is.EqualTo(new[] { new Size(24, 16), new Size(40, 30), new Size(10, 12) }));
            Assert.That(errors, Is.Empty);
        }

        [Test]
        public void PngWithoutEnd_IsReportedAndSkippedAfterMaxFrameLength()
        {
            var unterminated = TestImages.Png(24, 16);
            unterminated = Slice(unterminated, 0, unterminated.Length - 8).Concat(new byte[4096]).ToArray();
            var stream = unterminated.Concat(TestImages.WebP(40, 30)).ToArray();
            var errors = new List<Exception>();

            var frames = Parse(stream, 512, errors, maxFrameLength: 2048);

            Assert.That(errors, Has.Count.EqualTo(1));
            Assert.That(frames, Is.EqualTo(new[] { new Size(40, 30) }));
        }

        [Test]
        public void Riff_ThatIsNotWebP_IsIgnored()
        {
            var webp = TestImages.WebP(40, 30);
            using (var harness = new Harness())
            {
                harness.Send(Encoding.ASCII.GetBytes("RIFF\0\0\0\0WAVEfmt "), webp);

                Assert.That(harness.WaitForFrames(1), Is.True);
                Assert.That(harness.Frames, Is.EqualTo(new[] { new Size(40, 30) }));
                Assert.That(harness.Errors, Is.Empty);
            }
        }
    }
}
