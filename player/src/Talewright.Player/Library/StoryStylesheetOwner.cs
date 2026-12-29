using Microsoft.JSInterop;
using Talewright.Player.Diagnostics;
using Talewright.Talemark.Compilation;

namespace Talewright.Player.Library;

/// <summary>Owns the active story's document-level stylesheet links and their asset leases.</summary>
public sealed class StoryStylesheetOwner(IJSRuntime js) : IAsyncDisposable
{
    private readonly SemaphoreSlim _transition = new(1, 1);
    private readonly List<StoryImages.Lease> _leases = [];
    private Task<IJSObjectReference>? _module;
    private StoryImages? _images;
    private string[] _paths = [];
    private bool _disposed;

    public Task ApplyAsync(CompilationResult candidate, StoryImages? images, PlayerDiagnostics diagnostics)
    {
        if (!candidate.Success) return Task.CompletedTask;
        return ApplyStylesheetsAsync(images, candidate.Story!.Theme.Stylesheets, diagnostics);
    }

    public Task ClearAsync(PlayerDiagnostics diagnostics) =>
        ApplyStylesheetsAsync(null, [], diagnostics);

    private async Task ApplyStylesheetsAsync(StoryImages? images, IReadOnlyList<string>? stylesheets,
        PlayerDiagnostics diagnostics)
    {
        var paths = stylesheets?.ToArray() ?? [];
        await _transition.WaitAsync();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (ReferenceEquals(_images, images) && _paths.SequenceEqual(paths, StringComparer.Ordinal)) return;

            var next = new List<(StoryImages.Lease Lease, string Url)>();
            foreach (var path in paths)
            {
                if (images is null)
                {
                    diagnostics.Record(PlayerDiagnosticOperation.StylesheetLoad,
                        PlayerDiagnosticCause.Unavailable, warning: true);
                    continue;
                }

                StoryImages.Lease? lease = null;
                try
                {
                    lease = images.Acquire(path, js);
                    next.Add((lease, await lease.Url));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                    or ObjectDisposedException or JSException)
                {
                    diagnostics.Record(PlayerDiagnosticOperation.StylesheetLoad, ex, warning: true);
                    if (lease is not null) await lease.DisposeAsync();
                }
            }

            if (_module is null && next.Count == 0 && _leases.Count == 0)
            {
                _images = images;
                _paths = paths;
                return;
            }

            try
            {
                var module = await GetModuleAsync();
                var urls = next.Select(item => item.Url).ToArray();
                var failures = await module.InvokeAsync<int[]>("replace", new object?[] { urls });
                var failedIndexes = failures.ToHashSet();
                var active = new List<StoryImages.Lease>();
                for (var index = 0; index < next.Count; ++index)
                {
                    var item = next[index];
                    if (failedIndexes.Contains(index))
                    {
                        diagnostics.Record(PlayerDiagnosticOperation.StylesheetLoad,
                            PlayerDiagnosticCause.StorageOrNetwork, warning: true);
                        await item.Lease.DisposeAsync();
                    }
                    else
                    {
                        active.Add(item.Lease);
                    }
                }

                await ReleaseAsync(_leases);
                _leases.Clear();
                _leases.AddRange(active);
                _images = images;
                _paths = paths;
            }
            catch (JSException ex)
            {
                diagnostics.Record(PlayerDiagnosticOperation.StylesheetLoad, ex, warning: true);
                await ClearAfterFailureAsync(diagnostics);
                await ReleaseAsync(_leases);
                _leases.Clear();
                await ReleaseAsync(next.Select(item => item.Lease));
                _images = images;
                _paths = paths;
            }
        }
        finally
        {
            _transition.Release();
        }
    }

    private async Task<IJSObjectReference> GetModuleAsync()
    {
        if (_module is { IsCompleted: true, IsCompletedSuccessfully: false }) _module = null;
        _module ??= js.InvokeAsync<IJSObjectReference>("import",
            "./_content/Talewright.Player/StoryStylesheetOwner.js").AsTask();
        return await _module;
    }

    private async Task ClearAfterFailureAsync(PlayerDiagnostics diagnostics)
    {
        if (_module is null) return;
        try
        {
            await (await _module).InvokeVoidAsync("clear");
        }
        catch (JSException ex)
        {
            diagnostics.Record(PlayerDiagnosticOperation.StylesheetLoad, ex, warning: true);
        }
    }

    private static async Task ReleaseAsync(IEnumerable<StoryImages.Lease> leases)
    {
        foreach (var lease in leases) await lease.DisposeAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _transition.WaitAsync();
        try
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                if (_module is not null)
                    await (await _module).InvokeVoidAsync("clear");
            }
            catch (JSDisconnectedException)
            {
            }
            finally
            {
                try
                {
                    await ReleaseAsync(_leases);
                }
                finally
                {
                    _leases.Clear();
                    if (_module is not null)
                    {
                        try
                        {
                            await (await _module).DisposeAsync();
                        }
                        catch (JSDisconnectedException)
                        {
                        }
                    }
                }
            }
        }
        finally
        {
            _transition.Release();
        }
    }
}
