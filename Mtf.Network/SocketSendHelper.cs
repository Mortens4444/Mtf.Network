using System;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

namespace Mtf.Network
{
    public static class SocketSendHelper
    {
        /// <summary>
        /// Sends the data; the task gives false if the connection is closed or broken. It never fails: it may run in an
        /// I/O completion callback, where an exception would end the process. The awaiter does not continue in that
        /// callback either, so its next encryption or send does not hold the I/O thread.
        /// </summary>
        internal static Task<bool> SendInternalAsync(Socket socket, byte[] data)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            var args = new SocketAsyncEventArgs();
            args.SetBuffer(data, 0, data.Length);

            void CompletedHandler(object s, SocketAsyncEventArgs e)
            {
                args.Completed -= CompletedHandler;
                var ok = e.SocketError == SocketError.Success && e.BytesTransferred == data.Length;
                args.Dispose();
                _ = tcs.TrySetResult(ok);
            }

            args.Completed += CompletedHandler;

            try
            {
                if (!socket.SendAsync(args))
                {
                    CompletedHandler(socket, args);
                }
            }
            catch (Exception ex) when (ex is ObjectDisposedException || ex is SocketException || ex is InvalidOperationException)
            {
                args.Completed -= CompletedHandler;
                args.Dispose();
                _ = tcs.TrySetResult(false);
            }

            return tcs.Task;
        }

        public static bool Send(Socket socket, byte[] bytes, Socket rawSocket, bool appendNewLine, bool encryptData, Encoding encoding, MultiCipherEncryptionHandler encryptionHandler)
        {
            if (bytes == null)
            {
                throw new ArgumentNullException(nameof(bytes), "Data to send cannot be null.");
            }

            if (socket?.Connected != true)
            {
                return false;
            }

            if (encryptData && encryptionHandler != null)
            {
                bytes = encryptionHandler.Transform(bytes, true);
            }

            var success = socket.Send(bytes, SocketFlags.None) == bytes?.Length;
            if (success && appendNewLine)
            {
                var newlineBytes = encoding.GetBytes(Environment.NewLine);
                success &= socket.Send(newlineBytes, SocketFlags.None) == newlineBytes.Length;
            }

            return success;
        }

        public static Task<bool> SendAsync(Socket socket, byte[] bytes, bool appendNewLine, Encoding encoding, MultiCipherEncryptionHandler encryptionHandler)
        {
            if (bytes == null)
            {
                throw new ArgumentNullException(nameof(bytes), "Data to send cannot be null.");
            }

            var tcs = new TaskCompletionSource<bool>();

            if (socket?.Connected != true)
            {
                tcs.SetResult(false);
                return tcs.Task;
            }

            if (encryptionHandler != null)
            {
                bytes = encryptionHandler.Transform(bytes, true);
            }

            var args = new SocketAsyncEventArgs();
            args.SetBuffer(bytes, 0, bytes.Length);

            void CompletedHandler(object s, SocketAsyncEventArgs e)
            {
                args.Completed -= CompletedHandler;
                var ok = e.SocketError == SocketError.Success && e.BytesTransferred == bytes.Length;
                args.Dispose();

                if (ok && appendNewLine)
                {
                    // This may run in an I/O completion callback: nothing here may throw.
                    var newLineBytes = encoding.GetBytes(Environment.NewLine);
                    _ = SendInternalAsync(socket, newLineBytes).ContinueWith(t => tcs.TrySetResult(t.Status == TaskStatus.RanToCompletion && t.Result), TaskScheduler.Default);
                }
                else
                {
                    _ = tcs.TrySetResult(ok);
                }
            }

            args.Completed += CompletedHandler;

            try
            {
                if (!socket.SendAsync(args))
                {
                    CompletedHandler(socket, args);
                }
            }
            catch (Exception ex) when (ex is ObjectDisposedException || ex is SocketException || ex is InvalidOperationException)
            {
                // Closed meanwhile.
                args.Completed -= CompletedHandler;
                args.Dispose();
                _ = tcs.TrySetResult(false);
            }

            return tcs.Task;
        }
    }
}
