using Talewright.Talemark.Diagnostics;

namespace Talewright.Talemark.Analysis;

/// <summary>
/// One authored occurrence of a named identity: a declaration, or a reference the parser recognized in a name slot.
/// A flag set or variable assigned by an effect is a reference, even though it also implicitly declares the name.
/// </summary>
public sealed record NameOccurrence(AuthoringSymbolKind Kind, string Name, SourceRange Range, bool IsDeclaration);

/// <summary>
/// Story-wide occurrences of author-declared names, keyed by identity. A kind and name together form an identity, so
/// <c>flag:x</c>, <c>var:x</c> and a scene <c>x</c> never share occurrences. Only names declared somewhere in the
/// story, including flags and variables declared by being set, have occurrences; names owned by rulesets or
/// registrations do not.
/// </summary>
public sealed class NameIndex
{
    private static readonly HashSet<AuthoringSymbolKind> DeclaredKinds =
    [
        AuthoringSymbolKind.Scene, AuthoringSymbolKind.Character, AuthoringSymbolKind.Stat, AuthoringSymbolKind.Item,
        AuthoringSymbolKind.Faction, AuthoringSymbolKind.Flag, AuthoringSymbolKind.Variable, AuthoringSymbolKind.Story,
        AuthoringSymbolKind.Tag, AuthoringSymbolKind.Trigger, AuthoringSymbolKind.Fragment, AuthoringSymbolKind.Partial
    ];

    private static readonly Comparer<NameOccurrence> SourceOrder = Comparer<NameOccurrence>.Create((left, right) =>
    {
        var file = string.CompareOrdinal(left.Range.Start.File, right.Range.Start.File);
        if (file != 0) return file;
        var start = Compare(left.Range.Start, right.Range.Start);
        return start != 0 ? start : left.Kind.CompareTo(right.Kind);
    });

    private readonly Dictionary<string, NameOccurrence[]> _files;
    private readonly Dictionary<(AuthoringSymbolKind Kind, string Name), NameOccurrence[]> _identities;

    private NameIndex(Dictionary<string, NameOccurrence[]> files,
        Dictionary<(AuthoringSymbolKind Kind, string Name), NameOccurrence[]> identities)
    {
        _files = files;
        _identities = identities;
    }

    /// <summary>The occurrence at <paramref name="position"/>, preferring one that contains it over one ending there.</summary>
    public NameOccurrence? At(SourceLocation position)
    {
        if (position.File is null || !_files.TryGetValue(position.File, out var occurrences)) return null;
        NameOccurrence? ending = null;
        foreach (var occurrence in occurrences)
        {
            if (Compare(occurrence.Range.Start, position) > 0) break;
            var end = Compare(position, occurrence.Range.End);
            if (end < 0) return occurrence;
            if (end == 0) ending ??= occurrence;
        }
        return ending;
    }

    /// <summary>Every declaration and reference of one identity, in file and source order.</summary>
    public IReadOnlyList<NameOccurrence> Occurrences(AuthoringSymbolKind kind, string name) =>
        _identities.TryGetValue((kind, name), out var occurrences) ? occurrences : [];

    internal IReadOnlyList<string> DeclaredNames(AuthoringSymbolKind kind, string? exceptFile = null) =>
        _identities
            .Where(identity => identity.Key.Kind == kind &&
                identity.Value.Any(occurrence => occurrence.IsDeclaration &&
                    (exceptFile is null || occurrence.Range.Start.File != exceptFile)))
            .Select(identity => identity.Key.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

    internal static NameIndex Build(IReadOnlyList<AuthoringSymbol> symbols, IReadOnlyList<NameOccurrence> names,
        IReadOnlyList<CompletionSiteSource> sources, ReferenceResolution resolution)
    {
        var references = new HashSet<NameOccurrence>();
        foreach (var name in names.Where(name => !name.IsDeclaration)) references.Add(name);
        // Incomplete skill checks record one word as both an actor and a stat; such a word names neither yet.
        foreach (var group in sources
                     .Select(source => source.Site)
                     .Where(site => site is { Text.Length: > 0, Kinds.Count: 1 } &&
                         site.Kinds[0] != AuthoringSymbolKind.Tag && DeclaredKinds.Contains(site.Kinds[0]))
                     .GroupBy(site => site!.Range))
        {
            var kinds = group.Select(site => site!.Kinds[0]).Distinct().ToArray();
            if (kinds.Length == 1) references.Add(new(kinds[0], group.First()!.Text, group.Key, false));
        }
        foreach (var source in sources)
            if (source.Expression is { } expression)
                references.UnionWith(expression.References(resolution).Names);

        var declared = new HashSet<(AuthoringSymbolKind, string)>();
        var occurrences = new HashSet<NameOccurrence>(references);
        foreach (var declaration in symbols
                     .Where(symbol => symbol.Declaration is not null && DeclaredKinds.Contains(symbol.Kind))
                     .Select(symbol => new NameOccurrence(symbol.Kind, symbol.Name, symbol.Declaration!, true))
                     .Concat(names.Where(name => name.IsDeclaration)))
        {
            declared.Add((declaration.Kind, declaration.Name));
            if (!references.Contains(declaration with { IsDeclaration = false })) occurrences.Add(declaration);
        }

        var known = occurrences.Where(occurrence => declared.Contains((occurrence.Kind, occurrence.Name))).ToArray();
        Array.Sort(known, SourceOrder);
        return new(
            known.GroupBy(occurrence => occurrence.Range.Start.File, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal),
            known.GroupBy(occurrence => (occurrence.Kind, occurrence.Name))
                .ToDictionary(group => group.Key, group => group.ToArray()));
    }

    private static int Compare(SourceLocation left, SourceLocation right) =>
        left.Line != right.Line ? left.Line.CompareTo(right.Line) : left.Column.CompareTo(right.Column);
}
