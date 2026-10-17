using Mtf.Network.Interfaces;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;

namespace Mtf.Network.Services
{
    public class ScreenRecorderImageSource : ICompressibleImageSource
    {
        private readonly Rectangle rectangle;

        public ScreenRecorderImageSource(Rectangle rectangle)
            : this(rectangle, true)
        {
        }

        public ScreenRecorderImageSource(Rectangle rectangle, bool compress)
        {
            this.rectangle = rectangle;
            Compress = compress;
        }

        /// <summary>
        /// When true (default) the captured screen area is encoded as WebP directly, skipping the PNG round trip.
        /// </summary>
        public bool Compress { get; set; }

        public Task<byte[]> CaptureAsync(CancellationToken token)
        {
            var compress = Compress;
            return Task.Run(() => ImageUtils.GetScreenAreaInByteArray(rectangle, compress), token);
        }
    }
}
