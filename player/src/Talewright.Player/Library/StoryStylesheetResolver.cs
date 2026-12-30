using System.Text;
using Microsoft.JSInterop;
using Talewright.Player.Diagnostics;
using Talewright.Talemark.Compilation;

namespace Talewright.Player.Library;

internal sealed class StoryStylesheetResolver(
    StoryAssets assets, IJSRuntime js, IJSObjectReference module, PlayerDiagnostics diagnostics) : IAsyncDisposable
{
    private readonly List<StoryAssets.Lease> _images = [];
    private readonly List<string> _stylesheets = [];
    private readonly HashSet<string> _ancestors = new(StringComparer.Ordinal);

    public async Task<string?> ResolveAsync(string path)
    {
        if (_ancestors.Contains(path)) return Warn(PlayerDiagnosticCause.StylesheetImportCycle);
        if (_ancestors.Count > StoryCssReferences.MaxImportDepth) return Warn(PlayerDiagnosticCause.StylesheetImportDepth);
        if (!assets.IsStylesheetPath(path)) return Warn(PlayerDiagnosticCause.NotFound);

        _ancestors.Add(path);
        try
        {
            using var bytes = new MemoryStream();
            await using (var stream = await assets.OpenAsync(path))
                await stream.CopyToAsync(bytes, assets.Lifetime);
            bytes.Position = 0;
            using var reader = new StreamReader(bytes, leaveOpen: true);
            var css = await reader.ReadToEndAsync(assets.Lifetime);

            var rewritten = new StringBuilder();
            var offset = 0;
            foreach (var reference in StoryCssReferences.Scan(css))
            {
                if (StoryCssReferences.IsExternal(reference.Value)) continue;
                var url = await ResolveReferenceAsync(path, reference);
                var import = reference.Kind == StoryCssReferenceKind.Stylesheet;
                // Inert replacements prevent failed relative lookups from reaching the browser.
                rewritten.Append(css, offset, reference.Start - offset);
                rewritten.Append(import ? "\"" : "url(\"");
                rewritten.Append(url ?? (import ? "data:text/css," : "data:,"));
                rewritten.Append(import ? "\"" : "\")");
                offset = reference.End;
            }

            string stylesheet;
            if (offset > 0)
            {
                rewritten.Append(css, offset, css.Length - offset);
                stylesheet = await module.InvokeAsync<string>("createStylesheet", rewritten.ToString());
            }
            else
            {
                bytes.Position = 0;
                using var original = new DotNetStreamReference(bytes, leaveOpen: true);
                stylesheet = await module.InvokeAsync<string>("createUrl", original, "text/css");
            }
            _stylesheets.Add(stylesheet);
            return stylesheet;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or ObjectDisposedException or OperationCanceledException or JSException)
        {
            diagnostics.Record(PlayerDiagnosticOperation.StylesheetLoad, ex, warning: true);
            return null;
        }
        finally
        {
            _ancestors.Remove(path);
        }
    }

    private async Task<string?> ResolveReferenceAsync(string stylesheet, StoryCssReference reference)
    {
        if (!StoryCssReferences.TryResolvePath(stylesheet, reference.Value, out var path))
            return Warn(PlayerDiagnosticCause.InvalidData);

        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is ".woff" or ".woff2" or ".ttf" or ".otf" or ".eot" or ".ttc")
            return Warn(PlayerDiagnosticCause.FontFilesNotSupported);

        if (reference.Kind == StoryCssReferenceKind.Stylesheet)
            return extension == ".css" ? await ResolveAsync(path) : Warn(PlayerDiagnosticCause.Unsupported);
        if (!StoryImageResolver.IsSupportedExtension(extension)) return Warn(PlayerDiagnosticCause.Unsupported);
        if (!assets.IsImagePath(path)) return Warn(PlayerDiagnosticCause.NotFound);

        StoryAssets.Lease? lease = null;
        try
        {
            lease = assets.Acquire(path, js);
            var url = await lease.Url;
            _images.Add(lease);
            return url;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or ObjectDisposedException or OperationCanceledException or JSException)
        {
            diagnostics.Record(PlayerDiagnosticOperation.StylesheetLoad, ex, warning: true);
            if (lease is not null) await lease.DisposeAsync();
            return null;
        }
    }

    private string? Warn(PlayerDiagnosticCause cause)
    {
        diagnostics.Record(PlayerDiagnosticOperation.StylesheetLoad, cause, warning: true);
        return null;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_stylesheets.Count > 0)
                await module.InvokeVoidAsync("revokeStylesheets", new object?[] { _stylesheets.ToArray() });
        }
        catch (JSDisconnectedException)
        {
        }
        catch (JSException ex)
        {
            diagnostics.Record(PlayerDiagnosticOperation.StylesheetLoad, ex, warning: true);
        }
        finally
        {
            foreach (var image in _images)
            {
                try { await image.DisposeAsync(); }
                catch (JSException ex) { diagnostics.Record(PlayerDiagnosticOperation.StylesheetLoad, ex, warning: true); }
            }
            _images.Clear();
            _stylesheets.Clear();
        }
    }
}
