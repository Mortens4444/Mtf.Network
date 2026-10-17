namespace Mtf.Network.Interfaces
{
    /// <summary>
    /// An image source that can encode its frames as WebP itself, so the capture server does not have to
    /// re-encode them before sending.
    /// </summary>
    public interface ICompressibleImageSource : IImageSource
    {
        /// <summary>
        /// When true the source emits WebP frames; otherwise PNG.
        /// </summary>
        bool Compress { get; set; }
    }
}
