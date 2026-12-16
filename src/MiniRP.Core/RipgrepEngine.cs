using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MiniRP.Core;

// Pure matching over one value. File access and authorization remain with the caller.
internal static partial class RipgrepEngine
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);
    private sealed record Edit(int Start, int End, string Value, string? Expect = null);

    internal static JsonObject Search(string source, JsonObject args, CancellationToken ct = default) => SearchCore(source, args, false, ct);
    internal static JsonObject Search(byte[] source, JsonObject args, CancellationToken ct = default) => SearchCore(Encoding.Latin1.GetString(source), args, true, ct);
    internal static (string Value, int Changes) Replace(string source, JsonObject args, CancellationToken ct = default) => ReplaceCore(source, args, false, ct);
    internal static (byte[] Value, int Changes) Replace(byte[] source, JsonObject args, CancellationToken ct = default)
    {
        var (value, changes) = ReplaceCore(Encoding.Latin1.GetString(source), args, true, ct);
        var bytes = new byte[value.Length];
        for (var i = 0; i < value.Length; i++) bytes[i] = unchecked((byte)value[i]);
        return (bytes, changes);
    }

    private static string Value(JsonNode? node, bool binary, string name)
    {
        if (node is JsonValue value && value.TryGetValue<string>(out var text)) return text;
        if (binary && node is JsonObject obj && obj["base64"] is JsonValue encoded && encoded.TryGetValue<string>(out var data))
            return Encoding.Latin1.GetString(Convert.FromBase64String(data));
        throw new ArgumentException($"Invalid {name}.");
    }

    private static JsonNode Encoded(string value, bool binary) => binary
        ? new JsonObject { ["$minirpBinary"] = "bytes", ["base64"] = Convert.ToBase64String(Encoding.Latin1.GetBytes(value)) }
        : JsonValue.Create(value)!;

    private static int Integer(JsonObject args, string name, int fallback, int min, int max)
    {
        if (!args.ContainsKey(name)) return fallback;
        if (args[name] is not JsonValue value || !value.TryGetValue<int>(out var result) || result < min || result > max)
            throw new ArgumentOutOfRangeException(name);
        return result;
    }

    private static void ValidateBoolean(JsonObject args, string name)
    {
        if (args.ContainsKey(name) && (args[name] is not JsonValue value || !value.TryGetValue<bool>(out _)))
            throw new ArgumentException($"{name} must be boolean.");
    }

    private static Regex Pattern(string pattern, bool regex, bool sensitive)
    {
        if (pattern.Length is 0 or > 1048576) throw new ArgumentException("Pattern must contain 1 to 1,048,576 units.");
        if (regex) ValidateRegexGroups(pattern);
        var options = RegexOptions.CultureInvariant | RegexOptions.ECMAScript |
            (sensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
        if (!regex)
        {
            var literal = Regex.Escape(pattern);
            if (!sensitive && pattern.AsSpan().IndexOfAny('K', 'k', 'K') >= 0)
                literal = RewriteNumericReferences(literal, [], false);
            return new Regex(literal, options, Timeout);
        }
        var expression = new Regex(pattern, options, Timeout);
        var order = CaptureOrder(pattern, expression);
        var rewritten = RewriteNumericReferences(pattern, order, sensitive);
        return rewritten == pattern ? expression : new Regex(rewritten, options, Timeout);
    }

    // Reject .NET-only group forms that JavaScript RegExp rejects.
    private static void ValidateRegexGroups(string pattern)
    {
        var inClass = false;
        for (var i = 0; i < pattern.Length; i++)
        {
            if (pattern[i] == '\\') { i++; continue; }
            if (pattern[i] == '[') { inClass = true; continue; }
            if (pattern[i] == ']' && inClass) { inClass = false; continue; }
            if (inClass || pattern[i] != '(' || i + 2 >= pattern.Length || pattern[i + 1] != '?') continue;
            if (pattern[i + 2] is not (':' or '=' or '!' or '<'))
                throw new ArgumentException("Unsupported regular expression group.");
        }
    }

    // .NET numbers unnamed groups before named groups; JavaScript numbers every
    // capture in source order. Keep the public group positions in source order.
    private static int[] CaptureOrder(string pattern, Regex expression)
    {
        var order = new List<(string? Name, int Unnamed)>();
        var inClass = false; var unnamed = 0;
        for (var i = 0; i < pattern.Length; i++)
        {
            if (pattern[i] == '\\') { i++; continue; }
            if (pattern[i] == '[') { inClass = true; continue; }
            if (pattern[i] == ']' && inClass) { inClass = false; continue; }
            if (inClass || pattern[i] != '(') continue;
            if (i + 1 >= pattern.Length || pattern[i + 1] != '?') { order.Add((null, ++unnamed)); continue; }
            if (i + 3 < pattern.Length && pattern[i + 2] == '<' && pattern[i + 3] is not ('=' or '!'))
            {
                var end = pattern.IndexOf('>', i + 3);
                if (end > i) order.Add((pattern[(i + 3)..end], 0));
            }
        }
        return order.Select(group => group.Name is null ? group.Unnamed : expression.GroupNumberFromName(group.Name)).ToArray();
    }

    private static string RewriteNumericReferences(string pattern, int[] order, bool sensitive)
    {
        var result = new StringBuilder(pattern.Length);
        var classStart = -1;
        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            if (c == '[' && classStart < 0) classStart = result.Length;
            var inClass = classStart >= 0;
            if (c == ']' && inClass)
            {
                result.Append(c);
                // For Kelvin sign only, JS non-Unicode /i uses the original
                // class membership. This also handles negated and ranged sets.
                if (!sensitive)
                {
                    var set = result.ToString(classStart, result.Length - classStart);
                    result.Length = classStart;
                    result.Append("(?:(?!(?-i:K))").Append(set).Append("|(?=(?-i:K))(?-i:").Append(set).Append("))");
                }
                classStart = -1;
                continue;
            }
            if (!inClass && c == '(' && i + 3 < pattern.Length && pattern[i + 1] == '?' &&
                pattern[i + 2] == '<' && pattern[i + 3] is not ('=' or '!'))
            {
                var end = pattern.IndexOf('>', i + 3);
                if (end > i) { result.Append(pattern, i, end - i + 1); i = end; continue; }
            }
            if (!sensitive && !inClass && c == 'K') { result.Append("(?-i:K)"); continue; }
            if (c == '.' && !inClass) { result.Append(@"[^\n\r\u2028\u2029]"); continue; }
            if (c == '$' && !inClass) { result.Append(@"\z"); continue; }
            // .NET folds Kelvin sign to ASCII K, while non-Unicode JavaScript does not.
            if (!sensitive && !inClass && c is ('k' or 'K')) { result.Append("(?-i:[kK])"); continue; }
            if (c != '\\' || i + 1 >= pattern.Length) { result.Append(c); continue; }
            var next = pattern[++i];
            const string jsWhitespace = @"\t\n\v\f\r \u00A0\u1680\u2000-\u200A\u2028\u2029\u202F\u205F\u3000\uFEFF";
            if (next == 's')
            {
                if (!inClass) result.Append('[');
                result.Append(jsWhitespace);
                if (!inClass) result.Append(']');
                continue;
            }
            if (next == 'S')
            {
                if (inClass) result.Append(@"\u0000-\u0008\u000E-\u001F\u0021-\u009F\u00A1-\u167F\u1681-\u1FFF\u200B-\u2027\u202A-\u202E\u2030-\u205E\u2060-\u2FFF\u3001-\uFEFE\uFF00-\uFFFF");
                else result.Append("[^").Append(jsWhitespace).Append(']');
                continue;
            }
            if (!inClass && !sensitive && next is 'x' or 'u')
            {
                var digits = next == 'x' ? 2 : 4;
                if (i + digits < pattern.Length && int.TryParse(pattern.AsSpan(i + 1, digits),
                    System.Globalization.NumberStyles.AllowHexSpecifier, System.Globalization.CultureInfo.InvariantCulture, out var code) &&
                    code is 'K' or 'k' or 'K')
                {
                    result.Append(code == 'K' ? "(?-i:K)" : "(?-i:[kK])");
                    i += digits;
                    continue;
                }
            }
            if (!inClass && next is >= '1' and <= '9')
            {
                var end = i + 1;
                while (end < pattern.Length && char.IsAsciiDigit(pattern[end])) end++;
                if (int.TryParse(pattern.AsSpan(i, end - i), out var index) && index <= order.Length)
                {
                    // ECMAScript treats a reference to a nonparticipating group as empty.
                    var group = order[index - 1];
                    result.Append("(?(").Append(group).Append(")\\k<").Append(group).Append(">|)");
                    i = end - 1; continue;
                }
            }
            if (!inClass && next == 'k' && i + 1 < pattern.Length && pattern[i + 1] == '<')
            {
                var end = pattern.IndexOf('>', i + 2);
                if (end > i + 2)
                {
                    var name = pattern[(i + 2)..end];
                    result.Append("(?(").Append(name).Append(")\\k<").Append(name).Append(">|)");
                    i = end; continue;
                }
            }
            result.Append('\\').Append(next);
        }
        return result.ToString();
    }

    private static string ExpandReplacement(string source, string replacement, Match match, Regex expression, int[] order)
    {
        return Regex.Replace(replacement, @"\$([$&`']|0[1-9]|[1-9][0-9]?|<[^>]+>)", token =>
        {
            var key = token.Groups[1].Value;
            if (key == "$") return "$";
            if (key == "&") return match.Value;
            if (key == "`") return source[..match.Index];
            if (key == "'") return source[(match.Index + match.Length)..];
            if (key[0] == '<')
            {
                if (!expression.GetGroupNames().Any(name => !int.TryParse(name, out _))) return token.Value;
                var number = expression.GroupNumberFromName(key[1..^1]);
                return number < 0 || !match.Groups[number].Success ? "" : match.Groups[number].Value;
            }
            var index = int.Parse(key, System.Globalization.CultureInfo.InvariantCulture);
            if (index <= order.Length) return match.Groups[order[index - 1]].Value;
            var first = key[0] - '0';
            return key.Length == 2 && first > 0 && first <= order.Length ? match.Groups[order[first - 1]].Value + key[1] : token.Value;
        }, RegexOptions.CultureInvariant, Timeout);
    }

    private static JsonObject SearchCore(string source, JsonObject args, bool binary, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ValidateBoolean(args, "regex");
        ValidateBoolean(args, "caseSensitive");
        var pattern = Value(args["pattern"], binary, "pattern");
        var expression = Pattern(pattern, args.GetBoolean("regex"), !args.ContainsKey("caseSensitive") || args.GetBoolean("caseSensitive"));
        var captureOrder = args.GetBoolean("regex") ? CaptureOrder(pattern, expression) : [];
        var limit = Integer(args, "limit", 100, 1, 10000);
        var offset = Integer(args, "offset", 0, 0, int.MaxValue);
        var before = Integer(args, "before", 0, 0, 1000);
        var after = Integer(args, "after", 0, 0, 1000);
        var mode = args.GetString("mode");
        if (mode.Length == 0) mode = "matches";
        if (mode is not ("matches" or "files" or "count")) throw new ArgumentException("Invalid search mode.");
        var results = new JsonArray();
        var count = 0;
        var line = 1;
        var lineStart = 0;
        var scanned = 0;
        for (var match = expression.Match(source); match.Success; match = match.NextMatch())
        {
            ct.ThrowIfCancellationRequested();
            if (mode == "matches" && count >= offset && results.Count < limit)
            {
                for (; scanned < match.Index; scanned++)
                    if (source[scanned] == '\n') { line++; lineStart = scanned + 1; }
                var item = new JsonObject { ["start"] = match.Index, ["end"] = match.Index + match.Length,
                    ["line"] = line, ["column"] = match.Index - lineStart + 1, ["match"] = Encoded(match.Value, binary) };
                if (captureOrder.Length > 0)
                {
                    var groups = new JsonArray();
                    foreach (var number in captureOrder) groups.Add(match.Groups[number].Success ? Encoded(match.Groups[number].Value, binary) : null);
                    item["groups"] = groups;
                }
                var named = new JsonObject();
                foreach (var name in expression.GetGroupNames())
                    if (!int.TryParse(name, out _)) named[name] = match.Groups[name].Success ? Encoded(match.Groups[name].Value, binary) : null;
                if (named.Count > 0) item["namedGroups"] = named;
                if (before > 0 || after > 0)
                {
                    var left = new JsonArray(); var right = new JsonArray();
                    var first = lineStart;
                    for (var i = 0; i < before && first > 0; i++)
                        first = source.AsSpan(0, first - 1).LastIndexOf('\n') + 1;
                    while (first < lineStart)
                    {
                        var next = source.IndexOf('\n', first);
                        left.Add(Encoded(source[first..next], binary));
                        first = next + 1;
                    }
                    // The final matched newline belongs to the line it terminates.
                    var last = match.Index + Math.Max(0, match.Length - 1);
                    for (var i = 0; i < after; i++)
                    {
                        var next = source.IndexOf('\n', last);
                        if (next < 0) break;
                        var start = next + 1;
                        last = source.IndexOf('\n', start);
                        right.Add(Encoded(last < 0 ? source[start..] : source[start..last], binary));
                        if (last < 0) break;
                    }
                    item["before"] = left; item["after"] = right;
                }
            results.Add((JsonNode)item);
            }
            count++;
        }
        var output = new JsonObject { ["matches"] = results, ["total"] = count };
        if (mode == "files")
        {
            output["fileCount"] = count == 0 ? 0 : 1;
            output["files"] = count > 0 && offset == 0 ? new JsonArray(new JsonObject { ["count"] = count }) : new JsonArray();
        }
        if (mode == "matches" && (long)offset + results.Count < count) output["nextOffset"] = offset + results.Count;
        return output;
    }

    private static (string Value, int Changes) ReplaceCore(string source, JsonObject args, bool binary, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (args["edits"] is not JsonArray edits) throw new ArgumentException("Expected edits.");
        var ranges = new List<Edit>();
        foreach (var node in edits)
        {
            ct.ThrowIfCancellationRequested();
            if (node is not JsonObject edit) throw new ArgumentException("Expected an edit object.");
            ValidateBoolean(edit, "regex");
            ValidateBoolean(edit, "caseSensitive");
            ValidateBoolean(edit, "all");
            if (!edit.ContainsKey("find") && (edit.ContainsKey("regex") || edit.ContainsKey("caseSensitive") || edit.ContainsKey("all")))
                throw new ArgumentException("Match options require find.");
            var replacement = edit.ContainsKey("replace") ? Value(edit["replace"], binary, "replace") : "";
            if (edit.ContainsKey("find"))
            {
                if (edit.ContainsKey("start") || edit.ContainsKey("end") || edit.ContainsKey("expect")) throw new ArgumentException("Conflicting edit fields.");
                var find = Value(edit["find"], binary, "find");
                var regex = edit.GetBoolean("regex");
                var expression = Pattern(find, regex, !edit.ContainsKey("caseSensitive") || edit.GetBoolean("caseSensitive"));
                if (regex)
                {
                    var first = expression.Match(source);
                    if (!first.Success || !edit.GetBoolean("all") && first.NextMatch().Success)
                        throw new InvalidOperationException("Expected a matching occurrence exactly once.");
                    var order = CaptureOrder(find, expression);
                    for (var match = first; match.Success; match = match.NextMatch())
                    {
                        ct.ThrowIfCancellationRequested();
                        var value = replacement.Contains('$') ? ExpandReplacement(source, replacement, match, expression, order) : replacement;
                        ranges.Add(new(match.Index, match.Index + match.Length, value));
                    }
                }
                else
                {
                    var found = new List<int>();
                    for (var start = 0; start <= source.Length - find.Length; start++)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (!edit.ContainsKey("caseSensitive") || edit.GetBoolean("caseSensitive"))
                        {
                            if (source.AsSpan(start, find.Length).SequenceEqual(find)) found.Add(start);
                        }
                        else
                        {
                            var match = expression.Match(source, start);
                            if (!match.Success) break;
                            start = match.Index;
                            found.Add(start);
                        }
                    }
                    if (found.Count == 0 || !edit.GetBoolean("all") && found.Count != 1) throw new InvalidOperationException("Expected a matching occurrence exactly once.");
                    foreach (var start in found) ranges.Add(new(start, start + find.Length, replacement));
                }
            }
            else
            {
                var range = ReadRange(edit, replacement, binary, source.Length);
                if (range.Expect is not null && !source.AsSpan(range.Start, range.End - range.Start).SequenceEqual(range.Expect))
                    throw new InvalidOperationException("Range does not match expect.");
                ranges.Add(range);
            }
        }
        SortRanges(ranges);
        var result = new StringBuilder(); var cursor = 0;
        foreach (var edit in ranges)
        {
            ct.ThrowIfCancellationRequested();
            result.Append(source, cursor, edit.Start - cursor).Append(edit.Value);
            cursor = edit.End;
        }
        result.Append(source, cursor, source.Length - cursor);
        return (result.ToString(), ranges.Count);
    }
}
