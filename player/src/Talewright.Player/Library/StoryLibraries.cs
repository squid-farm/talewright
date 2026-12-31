using System.Reflection;
using Talewright.Talemark.Compilation;

namespace Talewright.Player.Library;

/// <summary>A story the player can pick from the library screen.</summary>
/// <param name="Id">Library-specific key passed back to <see cref="IStoryLibrary.LoadAsync"/>.</param>
/// <param name="Title">Display title (from story.talewright.yaml, or the id if it can't be read).</param>
/// <param name="Origin">Where it came from, e.g. "Built-in" or a file path.</param>
public sealed record StoryEntry(string Id, string Title, string Origin);

/// <summary>
/// Where stories come from. Each host registers one (or a <see cref="CompositeStoryLibrary"/>): the web host
/// uses stories embedded in its assembly, the desktop host adds folders/zips from the command line.
/// A library is only the lookup mechanism; it says nothing about packaging. Today the bundled samples are embedded
/// in each host, and a published game (planned: <c>talewright publish</c>, M2) will be a single output containing
/// the engine plus one story, served through the same interface.
/// </summary>
public interface IStoryLibrary
{
    /// <summary>Lists the available stories.</summary>
    Task<IReadOnlyList<StoryEntry>> ListAsync();

    /// <summary>Loads the raw files of a story listed by <see cref="ListAsync"/>.</summary>
    Task<StorySource> LoadAsync(string id);

    /// <summary>Opens a source with optional asset access owned by the loaded UI, not the compiler.</summary>
    async Task<LoadedStory> OpenAsync(string id) => new(await LoadAsync(id));
}

/// <summary>
/// Stories compiled into an assembly as embedded resources named <c>{prefix}{story}/{path}</c>, e.g.
/// <c>stories/LostRelic/chapters/01-camp.tale</c>. Works everywhere, including the browser, with no HTTP.
/// </summary>
public sealed class EmbeddedStoryLibrary(Assembly assembly, string prefix = "stories/", bool enableImages = false) : IStoryLibrary
{
    private Dictionary<string, Dictionary<string, string>>? _stories;

    private Dictionary<string, Dictionary<string, string>> Stories => _stories ??= Scan();

    /// <inheritdoc/>
    public Task<IReadOnlyList<StoryEntry>> ListAsync() =>
        Task.FromResult<IReadOnlyList<StoryEntry>>(Stories
            .Select(s =>
            {
                var title = new StorySource(s.Value).ReadTitle(out var diagnostic);
                return new StoryEntry(s.Key,
                    diagnostic is null ? title ?? s.Key : $"{s.Key} (unreadable: {diagnostic})", "Built-in");
            })
            .OrderBy(e => e.Title, StringComparer.CurrentCulture)
            .ToList());

    /// <inheritdoc/>
    public Task<StorySource> LoadAsync(string id) =>
        Task.FromResult(Stories.TryGetValue(id, out var files)
            ? CreateSource(id, files)
            : throw new KeyNotFoundException($"No built-in story '{id}'."));

    public async Task<LoadedStory> OpenAsync(string id)
    {
        var source = await LoadAsync(id);
        return new(source, enableImages || source.StylesheetPaths.Count > 0 || source.ScriptPaths.Count > 0
            ? StoryAssets.FromResources(source, assembly, $"{prefix}{id}/")
            : null);
    }

    private StorySource CreateSource(string id, Dictionary<string, string> files)
    {
        var resources = assembly.GetManifestResourceNames()
            .Select(name => name.Replace('\\', '/'))
            .Where(name => name.StartsWith($"{prefix}{id}/", StringComparison.Ordinal))
            .Select(name => name[(prefix.Length + id.Length + 1)..])
            .ToArray();
        return new StorySource(files,
            resources.Where(path => path.StartsWith("images/", StringComparison.Ordinal)),
            resources.Where(path => path.EndsWith(".css", StringComparison.OrdinalIgnoreCase)),
            resources.Where(path => path.EndsWith(".js", StringComparison.OrdinalIgnoreCase)));
    }

    private Dictionary<string, Dictionary<string, string>> Scan()
    {
        var stories = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var name in assembly.GetManifestResourceNames())
        {
            var path = name.Replace('\\', '/');
            if (!path.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            var slash = path.IndexOf('/', prefix.Length);
            if (slash < 0)
            {
                continue;
            }

            var story = path[prefix.Length..slash];
            if (!StorySource.IsStoryFile(path[(slash + 1)..])) continue;
            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
            if (!stories.TryGetValue(story, out var files))
            {
                stories[story] = files = new Dictionary<string, string>(StringComparer.Ordinal);
            }

            files[path[(slash + 1)..]] = reader.ReadToEnd();
        }

        return stories.Where(s => s.Value.ContainsKey(StorySource.ManifestFileName)).ToDictionary();
    }
}

/// <summary>Stories on disk: each path is a story folder (containing story.talewright.yaml) or a <c>.zip</c>. Desktop only.</summary>
public sealed class FileSystemStoryLibrary(IEnumerable<string> paths) : IStoryLibrary
{
    private readonly List<string> _paths = paths.Select(Path.GetFullPath).ToList();

    /// <inheritdoc/>
    public async Task<IReadOnlyList<StoryEntry>> ListAsync()
    {
        var entries = new List<StoryEntry>();
        foreach (var path in _paths)
        {
            string title;
            try
            {
                var source = await LoadAsync(path);
                var fallbackTitle = Path.GetFileNameWithoutExtension(path);
                title = source.ReadTitle(out var diagnostic) ?? fallbackTitle;
                if (diagnostic is not null)
                    title = $"{fallbackTitle} (unreadable: {diagnostic})";
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                title = $"{Path.GetFileName(path)} (unreadable: {ex.Message})";
            }

            entries.Add(new StoryEntry(path, title, path));
        }

        return entries;
    }

    /// <inheritdoc/>
    public Task<StorySource> LoadAsync(string id)
    {
        if (Directory.Exists(id))
        {
            return Task.FromResult(StorySource.FromDirectory(id));
        }

        if (Path.GetExtension(id).Equals(DesktopStoryPack.FileExtension, StringComparison.OrdinalIgnoreCase))
        {
            using var packStream = File.OpenRead(id);
            return Task.FromResult(DesktopStoryPack.Read(packStream));
        }

        using var zipStream = File.OpenRead(id);
        return Task.FromResult(StorySource.FromZip(zipStream));
    }

    public async Task<LoadedStory> OpenAsync(string id)
    {
        if (Directory.Exists(id))
        {
            var folderSource = await LoadAsync(id);
            return new(folderSource, StoryAssets.FromDirectory(folderSource, id));
        }
        if (Path.GetExtension(id).Equals(DesktopStoryPack.FileExtension, StringComparison.OrdinalIgnoreCase))
        {
            var source = await LoadAsync(id);
            var storyDirectory = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(id))!, "story");
            return new(source, StoryAssets.FromDirectory(source, storyDirectory));
        }
        return ArchiveStoryImages.Open(File.OpenRead(id));
    }
}

/// <summary>Combines several libraries into one list. Ids are prefixed with the library index.</summary>
public sealed class CompositeStoryLibrary(params IStoryLibrary[] libraries) : IStoryLibrary
{
    /// <inheritdoc/>
    public async Task<IReadOnlyList<StoryEntry>> ListAsync()
    {
        var all = new List<StoryEntry>();
        for (var i = 0; i < libraries.Length; i++)
        {
            all.AddRange((await libraries[i].ListAsync()).Select(e => e with { Id = $"{i}|{e.Id}" }));
        }

        return all;
    }

    /// <inheritdoc/>
    public Task<StorySource> LoadAsync(string id)
    {
        var bar = id.IndexOf('|', StringComparison.Ordinal);
        return libraries[int.Parse(id[..bar], System.Globalization.CultureInfo.InvariantCulture)].LoadAsync(id[(bar + 1)..]);
    }

    public Task<LoadedStory> OpenAsync(string id)
    {
        var bar = id.IndexOf('|', StringComparison.Ordinal);
        return libraries[int.Parse(id[..bar], System.Globalization.CultureInfo.InvariantCulture)].OpenAsync(id[(bar + 1)..]);
    }
}
