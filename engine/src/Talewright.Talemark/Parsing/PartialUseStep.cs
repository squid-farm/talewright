using Talewright.Core.Identity;
using Talewright.Talemark.Analysis;
using Talewright.Talemark.Model;

namespace Talewright.Talemark.Parsing;

/// <summary>Compiler-only marker for an own-line partial use; expansion replaces it before validation.</summary>
internal sealed record PartialUseStep(string Id, SourceRange Source, SceneId Partial, SourceRange NameRange)
    : SceneStep(Id, Source);
