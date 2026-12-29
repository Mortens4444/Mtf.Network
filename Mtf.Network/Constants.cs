namespace Mtf.Network
{
    public static class Constants
    {
        public const int SocketConnectionTimeout = 1000;

        /// <summary>
        /// How much is read from a connection at once.
        /// </summary>
        public const int MaxBufferSize = 4096;

        /// <summary>
        /// The size of the send and the receive buffer that the operating system keeps for a connection. Not more than this
        /// can be on the way at a time, so with a few KB a connection is slow on every network that is not local, and it
        /// can stop when the receiver offers less than a whole packet.
        /// </summary>
        public const int SocketBufferSize = 256 * 1024;

        public const int MaxPendingConnections = 10;

        public const int NotFound = -1;

        public const int DisposeTimeout = 3000;

        public const int ImageBufferSize = 409600;

        public const int ScreenSendDelayMs = 200;

        /// <summary>
        /// How long (ms) a send to one client of a server may block before that client is disconnected.
        /// </summary>
        public const int ClientSendTimeout = 30 * 1000;
    }
}
