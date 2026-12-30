using System.Collections.Frozen;
using Talewright.Talemark.Parsing;

namespace Talewright.Talemark.Compilation;

/// <summary>Immutable, ordinal sets of story-relative asset paths. Does not hold asset contents.</summary>
public sealed class StoryAssetCatalogue
{
    internal const int MaxNesting = 64;
    internal const string StylesheetExtension = ".css";
    internal const string ScriptExtension = ".js";
    private readonly FrozenSet<string> _stylesheets;
    private readonly FrozenSet<string> _scripts;

    internal StoryAssetCatalogue(IEnumerable<string>? images, IEnumerable<string>? stylesheets, IEnumerable<string>? scripts)
        : this((images ?? []).ToFrozenSet(StringComparer.Ordinal),
            CreatePaths(stylesheets, StylesheetExtension, "stylesheet"),
            CreatePaths(scripts, ScriptExtension, "script"))
    {
    }

    private StoryAssetCatalogue(FrozenSet<string> images, FrozenSet<string> stylesheets, FrozenSet<string> scripts)
    {
        ImagePaths = images;
        _stylesheets = stylesheets;
        _scripts = scripts;
    }

    public IReadOnlySet<string> ImagePaths { get; }
    public IReadOnlySet<string> StylesheetPaths => _stylesheets;
    public IReadOnlySet<string> ScriptPaths => _scripts;

    /// <summary>Returns a catalogue with one image path added or removed, preserving all other asset paths.</summary>
    public StoryAssetCatalogue WithImage(string path, bool exists)
    {
        if (!path.StartsWith("images/", StringComparison.Ordinal) || path.Contains('\\') ||
            path.Split('/').Any(segment => segment is "" or "." or "..") || path.Contains(':'))
            throw new ArgumentException("Expected a relative images/ path without traversal.", nameof(path));
        if (ImagePaths.Contains(path) == exists)
            return this;

        var images = exists ? ImagePaths.Append(path) : ImagePaths.Where(image => image != path);
        return new StoryAssetCatalogue(images.ToFrozenSet(StringComparer.Ordinal), _stylesheets, _scripts);
    }

    private static FrozenSet<string> CreatePaths(IEnumerable<string>? paths, string extension, string kind)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in paths ?? [])
        {
            if (!StoryImageResolver.IsSafePath(path) || !path.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Unsafe story {kind} path '{path}'. Use a relative {extension} path with / separators and no traversal, query, fragment, or web address.");

            EnsureNesting(path);
            if (!result.Add(path))
                throw new InvalidDataException($"Story {kind} '{path}' is listed more than once.");
        }

        return result.ToFrozenSet(StringComparer.Ordinal);
    }

    internal static void EnsureNesting(string path)
    {
        if (path.Count(character => character == '/') > MaxNesting)
            throw new InvalidDataException($"Story folders may be nested at most {MaxNesting} levels deep.");
    }
}
