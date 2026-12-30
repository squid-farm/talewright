using Microsoft.JSInterop;
using Talewright.Player.Diagnostics;
using Talewright.Talemark.Compilation;

namespace Talewright.Player.Library;

/// <summary>Owns the active story's document-level stylesheet links and their asset leases.</summary>
public sealed class StoryStylesheetOwner(IJSRuntime js) : IAsyncDisposable
{
    private readonly SemaphoreSlim _transition = new(1, 1);
    private readonly string _ownerId = Guid.NewGuid().ToString("N");
    private readonly List<StoryAssets.Lease> _leases = [];
    private Task<IJSObjectReference>? _module;
    private StoryAssets? _assets;
    private string[] _paths = [];
    private bool _disposed;

    public Task ApplyAsync(CompilationResult candidate, StoryAssets? assets, PlayerDiagnostics diagnostics)
    {
        if (!candidate.Success) return Task.CompletedTask;
        return ApplyStylesheetsAsync(assets, candidate.Story!.Theme.Stylesheets, diagnostics);
    }

    public Task ClearAsync(PlayerDiagnostics diagnostics) =>
        ApplyStylesheetsAsync(null, [], diagnostics);

    private async Task ApplyStylesheetsAsync(StoryAssets? assets, IReadOnlyList<string>? stylesheets,
        PlayerDiagnostics diagnostics)
    {
        var paths = stylesheets?.ToArray() ?? [];
        await _transition.WaitAsync();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (ReferenceEquals(_assets, assets) && _paths.SequenceEqual(paths, StringComparer.Ordinal)) return;

            var next = new List<(StoryAssets.Lease Lease, string Url)>();
            foreach (var path in paths)
            {
                if (assets is null)
                {
                    diagnostics.Record(PlayerDiagnosticOperation.StylesheetLoad,
                        PlayerDiagnosticCause.Unavailable, warning: true);
                    continue;
                }

                StoryAssets.Lease? lease = null;
                try
                {
                    lease = assets.Acquire(path, js);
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
                _assets = assets;
                _paths = paths;
                return;
            }

            try
            {
                var module = await GetModuleAsync();
                var urls = next.Select(item => item.Url).ToArray();
                var failures = await module.InvokeAsync<int[]>("replace", new object?[] { _ownerId, urls });
                var failedIndexes = failures.ToHashSet();
                var active = new List<StoryAssets.Lease>();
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
                _assets = assets;
                _paths = paths;
            }
            catch (JSException ex)
            {
                diagnostics.Record(PlayerDiagnosticOperation.StylesheetLoad, ex, warning: true);
                await ClearAfterFailureAsync(diagnostics);
                await ReleaseAsync(_leases);
                _leases.Clear();
                await ReleaseAsync(next.Select(item => item.Lease));
                _assets = assets;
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
            await (await _module).InvokeVoidAsync("clear", _ownerId);
        }
        catch (JSException ex)
        {
            diagnostics.Record(PlayerDiagnosticOperation.StylesheetLoad, ex, warning: true);
        }
    }

    private static async Task ReleaseAsync(IEnumerable<StoryAssets.Lease> leases)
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
                    await (await _module).InvokeVoidAsync("clear", _ownerId);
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
