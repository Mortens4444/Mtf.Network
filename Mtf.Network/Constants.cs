namespace Mtf.Network
{
    public static class Constants
    {
        public const int SocketConnectionTimeout = 1000;

        public const int MaxBufferSize = 4096;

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
