using Microsoft.JSInterop;
using Talewright.Player.Diagnostics;
using Talewright.Talemark.Compilation;

namespace Talewright.Player.Library;

/// <summary>Owns the active story's document-level stylesheet links and their asset leases.</summary>
public sealed class StoryStylesheetOwner(IJSRuntime js) : IAsyncDisposable
{
    private readonly SemaphoreSlim _transition = new(1, 1);
    private readonly string _ownerId = Guid.NewGuid().ToString("N");
    private readonly List<StoryStylesheetResolver> _active = [];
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

            var next = new List<(StoryStylesheetResolver Resolver, string Url)>();
            try
            {
                foreach (var path in paths)
                {
                    if (assets is null)
                    {
                        diagnostics.Record(PlayerDiagnosticOperation.StylesheetLoad,
                            PlayerDiagnosticCause.Unavailable, warning: true);
                        continue;
                    }

                    var resolver = new StoryStylesheetResolver(assets, js, await GetModuleAsync(), diagnostics);
                    if (await resolver.ResolveAsync(path) is { } url) next.Add((resolver, url));
                    else await resolver.DisposeAsync();
                }

                if (next.Count > 0 || _active.Count > 0)
                {
                    var module = await GetModuleAsync();
                    var urls = next.Select(item => item.Url).ToArray();
                    var failures = (await module.InvokeAsync<int[]>("replace", new object?[] { _ownerId, urls })).ToHashSet();
                    await ReleaseActiveAsync();
                    for (var index = 0; index < next.Count; ++index)
                    {
                        var resolver = next[index].Resolver;
                        if (failures.Contains(index))
                        {
                            diagnostics.Record(PlayerDiagnosticOperation.StylesheetLoad,
                                PlayerDiagnosticCause.StorageOrNetwork, warning: true);
                            await resolver.DisposeAsync();
                        }
                        else
                        {
                            _active.Add(resolver);
                        }
                    }
                    next.Clear();
                }
            }
            catch (JSException ex)
            {
                diagnostics.Record(PlayerDiagnosticOperation.StylesheetLoad, ex, warning: true);
                await ClearAfterFailureAsync(diagnostics);
                await ReleaseActiveAsync();
            }
            finally
            {
                foreach (var item in next) await item.Resolver.DisposeAsync();
            }

            _assets = assets;
            _paths = paths;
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
        if (_module is not { IsCompletedSuccessfully: true }) return;
        try
        {
            await (await _module).InvokeVoidAsync("clear", _ownerId);
        }
        catch (JSException ex)
        {
            diagnostics.Record(PlayerDiagnosticOperation.StylesheetLoad, ex, warning: true);
        }
    }

    private async Task ReleaseActiveAsync()
    {
        foreach (var stylesheet in _active) await stylesheet.DisposeAsync();
        _active.Clear();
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
                if (_module is { IsCompletedSuccessfully: true })
                    await (await _module).InvokeVoidAsync("clear", _ownerId);
            }
            catch (JSDisconnectedException)
            {
            }
            finally
            {
                await ReleaseActiveAsync();
                if (_module is { IsCompletedSuccessfully: true })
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
        finally
        {
            _transition.Release();
        }
    }
}
