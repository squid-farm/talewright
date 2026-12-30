using Microsoft.JSInterop;
using Talewright.Player.Diagnostics;

namespace Talewright.Player.Library;

/// <summary>Mounts one story's declared ES modules and guarantees their cleanup.</summary>
public sealed class StoryScriptOwner(IJSRuntime js, PlayerDiagnostics? diagnostics) : IAsyncDisposable
{
    private readonly string _ownerId = Guid.NewGuid().ToString("N");
    private readonly List<StoryAssets.Lease> _leases = [];
    private Task<IJSObjectReference>? _module;
    private DotNetObjectReference<StoryScriptOwner>? _reporter;
    private int _generation;
    private bool _mounted;
    private bool _disposed;

    public bool IsMounted => _mounted;

    /// <summary>Mounts scripts in declaration order. Requires the <c>window.Talewright</c> API to be installed.</summary>
    public async Task MountAsync(StoryAssets assets, IReadOnlyList<string> paths)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_mounted) throw new InvalidOperationException("Story scripts are already mounted.");
        _mounted = true;
        var generation = ++_generation;
        var scripts = new List<MountedScript>();
        foreach (var path in paths)
        {
            try
            {
                var lease = assets.Acquire(path, js);
                _leases.Add(lease);
                scripts.Add(new(path, await lease.Url));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                or ObjectDisposedException or JSException or OperationCanceledException)
            {
                Record(PlayerDiagnosticCause.ScriptImport, ex.Message);
            }
            if (generation != _generation) return;
        }
        if (scripts.Count == 0) return;

        try
        {
            var module = await GetModuleAsync();
            if (generation != _generation) return;
            _reporter ??= DotNetObjectReference.Create(this);
            await module.InvokeVoidAsync("mount", _ownerId, scripts, _reporter);
        }
        catch (JSException ex)
        {
            Record(PlayerDiagnosticCause.ScriptMount, ex.Message);
        }
    }

    /// <summary>Aborts <c>host.signal</c>, disposes mounted scripts in reverse order and revokes their URLs.</summary>
    public async Task UnmountAsync()
    {
        if (!_mounted) return;
        _mounted = false;
        ++_generation;
        var leases = _leases.ToArray();
        _leases.Clear();
        try
        {
            if (_module is { IsCompletedSuccessfully: true })
                await (await _module).InvokeVoidAsync("unmount", _ownerId);
        }
        catch (JSException ex)
        {
            Record(PlayerDiagnosticCause.ScriptDispose, ex.Message);
        }
        catch (JSDisconnectedException)
        {
        }
        finally
        {
            foreach (var lease in leases) await lease.DisposeAsync();
        }
    }

    [JSInvokable]
    public void ReportFailure(string cause) => Record(cause switch
    {
        "import" => PlayerDiagnosticCause.ScriptImport,
        "missing-mount" => PlayerDiagnosticCause.ScriptMissingMount,
        "mount" => PlayerDiagnosticCause.ScriptMount,
        "dispose" => PlayerDiagnosticCause.ScriptDispose,
        "listener" => PlayerDiagnosticCause.ScriptListener,
        _ => PlayerDiagnosticCause.InvalidOperation,
    }, null);

    private void Record(PlayerDiagnosticCause cause, string? message)
    {
        if (message is not null) Console.Error.WriteLine($"Story script failed: {message}");
        diagnostics?.Record(PlayerDiagnosticOperation.StoryScript, cause);
    }

    private async Task<IJSObjectReference> GetModuleAsync()
    {
        if (_module is { IsCompleted: true, IsCompletedSuccessfully: false }) _module = null;
        _module ??= js.InvokeAsync<IJSObjectReference>("import",
            "./_content/Talewright.Player/StoryScriptHost.js").AsTask();
        return await _module;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        try
        {
            await UnmountAsync();
        }
        finally
        {
            _disposed = true;
            _reporter?.Dispose();
            if (_module is { IsCompletedSuccessfully: true })
            {
                try { await (await _module).DisposeAsync(); }
                catch (JSDisconnectedException) { }
            }
        }
    }

    private sealed record MountedScript(string Path, string Url);
}
