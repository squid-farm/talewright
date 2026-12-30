namespace Talewright.Player.Library;

/// <summary>
/// Opens one catalogued asset from a story-owned backing store. Archive-backed implementations must enforce
/// declared entry sizes during actual reads without imposing a combined story/asset size budget.
/// The instance owns its backing resources until <see cref="IAsyncDisposable.DisposeAsync"/> completes.
/// </summary>
public interface IStoryAssetSource : IAsyncDisposable
{
    ValueTask<Stream> OpenAsync(string path, CancellationToken cancellationToken);
}
