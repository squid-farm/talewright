using Microsoft.JSInterop;
using Talewright.Core.State;
using Talewright.Player.Api;
using Talewright.Player.Diagnostics;
using Talewright.Player.Library;
using Talewright.Runtime;
using Talewright.Talemark.Model;

namespace Talewright.Debugger;

internal sealed class DebuggerStoryScripts(IJSRuntime js, PlayerDiagnostics diagnostics) : IAsyncDisposable
{
    private readonly StoryScriptOwner _owner = new(js, diagnostics);
    private readonly PlayerApiSnapshotBuilder _snapshots = new();
    private IJSObjectReference? _api;
    private StoryAssets? _activeAssets;
    private AuthorInspection? _publishedInspection;
    private Task _sync = Task.CompletedTask;
    private bool _pending;
    private bool _disposed;
    private int _revision;

    public Task SyncAsync(WorkbenchModel model)
    {
        if (_disposed) return Task.CompletedTask;
        _pending = true;
        if (_sync.IsCompleted)
            _sync = SyncPendingAsync(model);
        return _sync;
    }

    private async Task SyncPendingAsync(WorkbenchModel model)
    {
        while (_pending && !_disposed)
        {
            _pending = false;
            var story = model.AcceptedCompilation?.Story;
            var paths = story?.Scripts;
            var assets = paths is { Count: > 0 } ? model.Images : null;
            try
            {
                if (!ReferenceEquals(_activeAssets, assets))
                    await ClearAsync();
                if (_pending || _disposed || assets is null || paths is null || story is null)
                    continue;

                _api ??= await js.InvokeAsync<IJSObjectReference>(
                    "import", "./_content/Talewright.Player/TalewrightApi.js");
                if (_pending || _disposed || !ReferenceEquals(assets, model.Images)) continue;

                var install = _activeAssets is null;
                var inspection = model.Inspection;
                if (install || !ReferenceEquals(_publishedInspection, inspection))
                {
                    var snapshot = Snapshot(story, model);
                    await _api.InvokeVoidAsync(install ? "install" : "publish",
                        snapshot, install ? "start" : model.ScriptEvent);
                    _activeAssets = assets;
                    _publishedInspection = inspection;
                }

                if (!_disposed && !_pending && ReferenceEquals(assets, model.Images) && !_owner.IsMounted)
                    await _owner.MountAsync(assets, paths);
            }
            catch (JSDisconnectedException) when (_disposed)
            {
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException)
            {
                RecordApiFailure(ex);
            }
        }
    }

    private PlayerApiSnapshot Snapshot(StoryDefinition story, WorkbenchModel model) =>
        _snapshots.Build(story, model.Session?.State ?? GameState.CreateInitial(story.World, model.CreationSeed),
            model.Session?.Current, ++_revision);

    private async Task ClearAsync()
    {
        await _owner.UnmountAsync();
        if (_activeAssets is not null)
        {
#pragma warning disable BL0016 // SyncPendingAsync and DisposeAsync handle JS interop failures.
            await _api!.InvokeVoidAsync("uninstall");
#pragma warning restore BL0016
            _activeAssets = null;
        }
    }

    private void RecordApiFailure(Exception ex)
    {
        Console.Error.WriteLine($"Debugger browser API operation failed: {ex.Message}");
        diagnostics.Record(PlayerDiagnosticOperation.BrowserApi, ex);
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        await _sync;
        try
        {
            await ClearAsync();
        }
        catch (JSDisconnectedException)
        {
        }
        catch (JSException ex)
        {
            RecordApiFailure(ex);
        }
        finally
        {
            await _owner.DisposeAsync();
            if (_api is not null)
            {
                try { await _api.DisposeAsync(); }
                catch (JSDisconnectedException) { }
            }
        }
    }
}
