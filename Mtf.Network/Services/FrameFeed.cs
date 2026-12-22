using System;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Threading.Tasks;

namespace Mtf.Network.Services
{
    /// <summary>
    /// Sends the frames of <see cref="ImageCaptureServer"/> to one client. Only the newest frame waits: a frame captured
    /// while the previous one is still on its way replaces the waiting one. A slow connection (e.g. WiFi) therefore gets
    /// fewer frames instead of a growing delay, and it never holds up the capture or the other clients. The sends are
    /// asynchronous: no thread waits while there is nothing to send or while the client is slow to receive.
    /// </summary>
    internal sealed class FrameFeed
    {
        /// <summary>
        /// Messages (e.g. failures of the image source) that may wait for a client that does not read; newer ones are dropped.
        /// </summary>
        internal const int MaxWaitingMessages = 32;

        private readonly object sync = new object();
        private readonly Queue<byte[]> messages = new Queue<byte[]>();
        private readonly Func<Socket, byte[], Task<bool>> send;
        private readonly Action<FrameFeed, Exception> failed;
        private byte[] waitingFrame;
        private long skippedFrames;
        private bool sending;
        private bool stopped;

        /// <param name="socket">The client's connection.</param>
        /// <param name="send">Sends bytes to the client; false or an exception: the connection is broken.</param>
        /// <param name="failed">Called once, on a thread pool thread, when sending failed (the exception is null when send returned false).</param>
        public FrameFeed(Socket socket, Func<Socket, byte[], Task<bool>> send, Action<FrameFeed, Exception> failed)
        {
            Socket = socket ?? throw new ArgumentNullException(nameof(socket));
            this.send = send ?? throw new ArgumentNullException(nameof(send));
            this.failed = failed ?? throw new ArgumentNullException(nameof(failed));
        }

        public Socket Socket { get; }

        /// <summary>
        /// Frames replaced by a newer one before they could be sent.
        /// </summary>
        public long SkippedFrames
        {
            get
            {
                lock (sync)
                {
                    return skippedFrames;
                }
            }
        }

        public void PostFrame(byte[] frame)
        {
            lock (sync)
            {
                if (stopped)
                {
                    return;
                }
                if (waitingFrame != null)
                {
                    skippedFrames++;
                }
                waitingFrame = frame;
                StartSendingIfIdle();
            }
        }

        public void PostMessage(byte[] message)
        {
            lock (sync)
            {
                if (stopped || messages.Count >= MaxWaitingMessages)
                {
                    return;
                }
                messages.Enqueue(message);
                StartSendingIfIdle();
            }
        }

        /// <summary>
        /// Ends the feed after the send in progress, if any; nothing waiting is sent.
        /// </summary>
        public void Stop()
        {
            lock (sync)
            {
                stopped = true;
                waitingFrame = null;
                messages.Clear();
            }
        }

        /// <summary>
        /// Starts sending what waits unless a send is in progress already (it sends what waits when it is done). Called
        /// in the lock. The sending starts on a thread pool thread: the poster (the capture loop) does not wait for the
        /// encryption, nor for a send that completes at once.
        /// </summary>
        private void StartSendingIfIdle()
        {
            if (!sending)
            {
                sending = true;
                _ = Task.Run(SendWaitingAsync);
            }
        }

        private async Task SendWaitingAsync()
        {
            while (true)
            {
                byte[] data;
                lock (sync)
                {
                    if (stopped || (waitingFrame == null && messages.Count == 0))
                    {
                        sending = false;
                        return;
                    }

                    // Messages first: they were posted before the frame that waits now.
                    if (messages.Count > 0)
                    {
                        data = messages.Dequeue();
                    }
                    else
                    {
                        data = waitingFrame;
                        waitingFrame = null;
                    }
                }

                Exception error = null;
                bool sent;
                try
                {
                    sent = await send(Socket, data).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    sent = false;
                    error = ex;
                }

                if (!sent)
                {
                    lock (sync)
                    {
                        if (stopped)
                        {
                            return;
                        }
                        stopped = true;
                        waitingFrame = null;
                        messages.Clear();
                    }
                    failed(this, error);
                    return;
                }
            }
        }
    }
}
