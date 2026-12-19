using Talewright.Core.Identity;
using Talewright.Narrative.Templates;
using Talewright.Talemark.Analysis;

namespace Talewright.Talemark.Parsing;

internal sealed record FragmentUseTemplate(SceneId Fragment, SourceRange Range, SourceRange NameRange)
    : TemplateInline;
