using System;
using System.Threading;
using System.Threading.Tasks;

namespace Mtf.Network.Interfaces
{
    /// <summary>Gives one client of a <see cref="MjpegServer"/> a content without an end, piece by piece, e.g. the sound that belongs to the images.</summary>
    public interface IContentReader : IDisposable
    {
        /// <summary>The next piece, when there is one. Null or empty: the content has ended, the client is disconnected.</summary>
        Task<byte[]> ReadAsync(CancellationToken cancellationToken);
    }
}
