using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace Talewright.Talemark.Parsing;

internal sealed record StoryYamlLoadFailure(string Message, int Line, int Column)
{
    internal string At(string file) => $"{file}:{Line}:{Column}: {Message}";
}

internal static class StoryYamlLoader
{
    internal const int MaxNestingDepth = 64;

    internal static bool TryLoad(string text, out YamlStream? stream, out StoryYamlLoadFailure? failure)
    {
        if (!ValidateEvents(text, out failure))
        {
            stream = null;
            return false;
        }

        try
        {
            stream = new YamlStream();
            stream.Load(new StringReader(text));
            failure = null;
            return true;
        }
        catch (YamlException exception)
        {
            stream = null;
            failure = FromException(exception);
            return false;
        }
    }

    private static bool ValidateEvents(string text, out StoryYamlLoadFailure? failure)
    {
        var depth = 0;
        try
        {
            var parser = new Parser(new StringReader(text));
            while (parser.MoveNext())
            {
                var current = parser.Current;
                if (current is AnchorAlias)
                    return Fail("YAML aliases are not supported.", current.Start, out failure);
                if (current is NodeEvent node && !node.Anchor.IsEmpty)
                    return Fail("YAML anchors are not supported.", current.Start, out failure);

                switch (current)
                {
                    case MappingStart:
                    case SequenceStart:
                        if (++depth > MaxNestingDepth)
                            return Fail($"YAML nesting cannot exceed {MaxNestingDepth} levels.", current.Start, out failure);
                        break;
                    case MappingEnd:
                    case SequenceEnd:
                        depth--;
                        break;
                }
            }
        }
        catch (YamlException exception)
        {
            failure = FromException(exception);
            return false;
        }

        failure = null;
        return true;
    }

    private static bool Fail(string message, Mark start, out StoryYamlLoadFailure? failure)
    {
        failure = new(message, Math.Max(1, checked((int)start.Line)), Math.Max(1, checked((int)start.Column)));
        return false;
    }

    private static StoryYamlLoadFailure FromException(YamlException exception) =>
        new(exception.InnerException?.Message ?? exception.Message,
            Math.Max(1, checked((int)exception.Start.Line)), Math.Max(1, checked((int)exception.Start.Column)));
}
