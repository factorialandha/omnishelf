using System.Text;

namespace Omnishelf.Formats;

/// <summary>A node in a Valve text KeyValues (VDF/ACF) file: either a string value or a set of children.</summary>
public sealed class VdfNode
{
    private readonly Dictionary<string, VdfNode>? children;

    private VdfNode(string? value, Dictionary<string, VdfNode>? children)
    {
        Value = value;
        this.children = children;
    }

    public string? Value { get; }

    public bool IsObject => children is not null;

    public IEnumerable<KeyValuePair<string, VdfNode>> Children => children ?? [];

    public VdfNode? this[string key] => children is not null && children.TryGetValue(key, out var n) ? n : null;

    /// <summary>Follows a path of keys, for example <c>node.Get("UserLocalConfigStore", "Software")</c>.</summary>
    public VdfNode? Get(params string[] path)
    {
        var n = this;
        foreach (var k in path)
        {
            n = n?[k];
        }

        return n;
    }

    public string? GetString(params string[] path) => Get(path)?.Value;

    internal static VdfNode Leaf(string value) => new(value, null);

    internal static VdfNode Object(Dictionary<string, VdfNode> children) => new(null, children);
}

/// <summary>
/// Parser for Valve's text KeyValues format, written for this project. Keys are case-insensitive;
/// a repeated key keeps the last value. Depth, node count and string length are capped.
/// </summary>
public static class VdfReader
{
    public static VdfNode Parse(string text)
    {
        var p = new Parser(text);
        return p.ParseRoot();
    }

    private sealed class Parser(string text)
    {
        private int pos;
        private int nodes;

        public VdfNode ParseRoot()
        {
            var root = ParseObjectBody(depth: 0, topLevel: true);
            return root;
        }

        private VdfNode ParseObjectBody(int depth, bool topLevel)
        {
            if (depth > FormatLimits.MaxDepth)
            {
                throw new FormatException($"VDF nesting deeper than {FormatLimits.MaxDepth}");
            }

            var dict = new Dictionary<string, VdfNode>(StringComparer.OrdinalIgnoreCase);
            while (true)
            {
                SkipTrivia();
                if (pos >= text.Length)
                {
                    if (!topLevel)
                    {
                        throw new FormatException("VDF ended inside an object");
                    }

                    return VdfNode.Object(dict);
                }

                if (text[pos] == '}')
                {
                    if (topLevel)
                    {
                        throw new FormatException($"Unexpected '}}' at {pos}");
                    }

                    pos++;
                    return VdfNode.Object(dict);
                }

                var key = ReadToken() ?? throw new FormatException($"Expected key at {pos}");
                SkipTrivia();
                if (pos >= text.Length)
                {
                    throw new FormatException("VDF ended after a key");
                }

                if (++nodes > FormatLimits.MaxNodes)
                {
                    throw new FormatException("VDF has too many nodes");
                }

                if (text[pos] == '{')
                {
                    pos++;
                    dict[key] = ParseObjectBody(depth + 1, topLevel: false);
                }
                else
                {
                    var value = ReadToken() ?? throw new FormatException($"Expected value at {pos}");
                    dict[key] = VdfNode.Leaf(value);
                }

                // Conditional suffixes such as [$WIN32] are ignored.
                SkipTrivia();
                if (pos < text.Length && text[pos] == '[')
                {
                    var end = text.IndexOf(']', pos);
                    pos = end < 0 ? text.Length : end + 1;
                }
            }
        }

        private void SkipTrivia()
        {
            while (pos < text.Length)
            {
                var c = text[pos];
                if (char.IsWhiteSpace(c) || c == '﻿')
                {
                    pos++;
                }
                else if (c == '/' && pos + 1 < text.Length && text[pos + 1] == '/')
                {
                    var nl = text.IndexOf('\n', pos);
                    pos = nl < 0 ? text.Length : nl + 1;
                }
                else
                {
                    break;
                }
            }
        }

        private string? ReadToken()
        {
            if (pos >= text.Length)
            {
                return null;
            }

            var sb = new StringBuilder();
            if (text[pos] == '"')
            {
                pos++;
                while (pos < text.Length && text[pos] != '"')
                {
                    var c = text[pos++];
                    if (c == '\\' && pos < text.Length)
                    {
                        var e = text[pos++];
                        sb.Append(e switch { 'n' => '\n', 't' => '\t', _ => e });
                    }
                    else
                    {
                        sb.Append(c);
                    }

                    if (sb.Length > FormatLimits.MaxStringLength)
                    {
                        throw new FormatException("VDF string too long");
                    }
                }

                if (pos >= text.Length)
                {
                    throw new FormatException("Unterminated VDF string");
                }

                pos++;
                return sb.ToString();
            }

            while (pos < text.Length && !char.IsWhiteSpace(text[pos]) && text[pos] is not ('{' or '}' or '"'))
            {
                sb.Append(text[pos++]);
                if (sb.Length > FormatLimits.MaxStringLength)
                {
                    throw new FormatException("VDF token too long");
                }
            }

            return sb.Length == 0 ? null : sb.ToString();
        }
    }
}
