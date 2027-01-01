using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

// Development interchange only. LibraryDb owns the on-disk format and all key/index semantics.
internal static class LibrarySource
{
    private const string Format = "minirp.library/1";
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly JsonSerializerOptions Text = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly JsonDocumentOptions Strict = new() { AllowDuplicateProperties = false };

    internal static void Verify(string source, string output)
    {
        var scratch = Directory.CreateTempSubdirectory();
        try
        {
            var rebuilt = Path.Combine(scratch.FullName, "rebuilt.library");
            Compile(source, rebuilt);
            var expected = File.ReadAllBytes(output);
            var sourceName = Path.GetFileName(source);
            if (!expected.AsSpan().SequenceEqual(File.ReadAllBytes(rebuilt)))
                throw new InvalidDataException($"Library rebuild failed: {sourceName}");

            var originalExport = Path.Combine(scratch.FullName, "original");
            var roundTripExport = Path.Combine(scratch.FullName, "round-trip");
            var exported = Path.Combine(originalExport, "source.jsonl");
            var roundTrip = Path.Combine(scratch.FullName, "round-trip.library");
            Export(output, exported);
            Compile(exported, roundTrip);
            if (expected.AsSpan().SequenceEqual(File.ReadAllBytes(roundTrip))) return;

            // Canonical export sorts stores and records. Recompiling in that order
            // can change SQLite's page layout while preserving every record.
            Export(roundTrip, Path.Combine(roundTripExport, "source.jsonl"));
            static string[] Files(string directory) => Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(directory, path)).Order(StringComparer.Ordinal).ToArray();
            var files = Files(originalExport);
            if (!files.SequenceEqual(Files(roundTripExport), StringComparer.Ordinal) || files.Any(path =>
                    !File.ReadAllBytes(Path.Combine(originalExport, path)).AsSpan()
                        .SequenceEqual(File.ReadAllBytes(Path.Combine(roundTripExport, path)))))
                throw new InvalidDataException($"Library round trip failed: {sourceName}");
        }
        finally { scratch.Delete(recursive: true); }
    }

    private static string Markdown(string source, string file)
    {
        if (file.Length is < 4 or > 12 || !file.EndsWith(".md", StringComparison.Ordinal) ||
            file.AsSpan(..^3).IndexOfAnyExceptInRange('0', '9') >= 0)
            throw new InvalidDataException("Expected a numeric Markdown file name.");
        var directory = Path.ChangeExtension(source, "texts");
        var path = Path.Combine(directory, file);
        if (new DirectoryInfo(directory).LinkTarget != null || new FileInfo(path).LinkTarget != null)
            throw new InvalidDataException("Linked Library source files are not allowed.");
        return path;
    }

    internal static void Compile(string source, string output)
    {
        if (!source.EndsWith(".jsonl", StringComparison.Ordinal) || !output.EndsWith(".library", StringComparison.Ordinal))
            throw new ArgumentException("Expected a .jsonl source and a .library output.");
        using var lines = File.ReadLines(source, Utf8).GetEnumerator();
        var number = 0;
        JsonObject Read()
        {
            number++;
            return JsonNode.Parse(lines.Current, documentOptions: Strict)?.AsObject() ??
                throw new InvalidDataException("Expected a JSON object.");
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        var temporary = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            if (!lines.MoveNext()) throw new InvalidDataException("Missing Library header.");
            var header = Read();
            if (header.Count != 2 || header.GetString("format") != Format)
                throw new InvalidDataException("Unknown Library source format.");
            using (var db = new LibraryDb(temporary, writable: true))
            {
                db.Begin([], "versionchange", header.GetInt32("version"));
                string? store = null;
                bool inline = false;
                JsonNode? key = null, value = null;
                void Flush()
                {
                    if (key == null) return;
                    var actual = db.Put(store!, inline ? null : key, value, add: true);
                    if (!JsonNode.DeepEquals(actual, key)) throw new InvalidDataException("Inline primary key mismatch.");
                    key = null;
                }
                while (lines.MoveNext())
                {
                    var row = Read();
                    if (row.ContainsKey("store"))
                    {
                        Flush();
                        if (row.Count != 3 || row["options"] is not JsonObject options || row["indexes"] is not JsonObject indexes)
                            throw new InvalidDataException("Expected store options and indexes.");
                        store = row.GetString("store");
                        inline = options.GetString("keyPath").Length > 0;
                        db.CreateStore(store, options);
                        foreach (var index in indexes) db.CreateIndex(store, index.Key, index.Value!.AsObject());
                        continue;
                    }
                    if (store == null || row.Count != 2 || row.ContainsKey("value") == row.ContainsKey("markdown"))
                        throw new InvalidDataException("Invalid Library record.");
                    var part = row.ContainsKey("markdown")
                        ? JsonValue.Create(File.ReadAllText(Markdown(source, row.GetString("markdown")), Utf8))
                        : row["value"]?.DeepClone();
                    if (row["key"] is { } next)
                    {
                        Flush();
                        key = next;
                        value = part;
                        continue;
                    }
                    if (key == null || row["path"] is not JsonArray { Count: > 0 } path)
                        throw new InvalidDataException("Expected a record key or a nonempty field path.");
                    var parent = value;
                    for (int i = 0; i < path.Count - 1; i++)
                        parent = parent is JsonArray array ? array[path[i]!.GetValue<int>()] : parent?[path[i]!.GetValue<string>()];
                    if (parent is JsonObject obj) obj.Add(path[^1]!.GetValue<string>(), part);
                    else if (parent is JsonArray list && path[^1]!.GetValue<int>() == list.Count) list.Add(part);
                    else throw new InvalidDataException("Missing parent or unordered array item.");
                }
                Flush();
                db.Commit();
            }
            using (var check = new LibraryDb(temporary, writable: false))
                if (check.Version != header.GetInt32("version")) throw new InvalidDataException("Version mismatch.");
            if (!File.Exists(output) || !File.ReadAllBytes(output).AsSpan().SequenceEqual(File.ReadAllBytes(temporary)))
                File.Move(temporary, output, overwrite: true);
        }
        catch (Exception error)
        {
            throw new InvalidDataException($"{Path.GetFileName(source)} line {number}: {error.Message}", error);
        }
        finally { File.Delete(temporary); }
    }

    internal static void Export(string library, string source)
    {
        if (!library.EndsWith(".library", StringComparison.Ordinal) || !source.EndsWith(".jsonl", StringComparison.Ordinal))
            throw new ArgumentException("Expected a .library input and a new .jsonl file.");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(source))!);
        using var db = new LibraryDb(library, writable: false);
        using var writer = new StreamWriter(new FileStream(source, FileMode.CreateNew), Utf8) { NewLine = "\n" };
        int text = 0;
        void Write(JsonObject row) => writer.WriteLine(row.ToJsonString(Text));
        void Field(JsonNode? node, JsonArray path, JsonNode? key = null)
        {
            var row = key == null ? new JsonObject { ["path"] = path.DeepClone() } : new JsonObject { ["key"] = key.DeepClone() };
            if (node is JsonValue v && v.TryGetValue<string>(out var body) && body.Length > 1000)
            {
                var file = $"{++text}.md";
                var md = Markdown(source, file);
                Directory.CreateDirectory(Path.GetDirectoryName(md)!);
                using var output = new StreamWriter(new FileStream(md, FileMode.CreateNew), Utf8);
                output.Write(body);
                row["markdown"] = file;
                Write(row);
                return;
            }
            if (node is JsonObject or JsonArray && (key != null || node.ToJsonString(Text).Length > 240))
            {
                row["value"] = node is JsonObject ? new JsonObject() : new JsonArray();
                Write(row);
                if (node is JsonObject obj)
                    foreach (var (name, child) in obj)
                    {
                        path.AddNode(JsonValue.Create(name));
                        Field(child, path);
                        path.RemoveAt(path.Count - 1);
                    }
                else
                    for (int i = 0; i < node.AsArray().Count; i++)
                    {
                        path.AddNode(JsonValue.Create(i));
                        Field(node[i], path);
                        path.RemoveAt(path.Count - 1);
                    }
                return;
            }
            row["value"] = node?.DeepClone();
            Write(row);
        }
        var stores = db.Schema().GetObject("stores");
        Write(new() { ["format"] = Format, ["version"] = db.Version });
        if (stores.Count == 0) return;
        db.Begin(stores.Select(pair => pair.Key), "readonly");
        foreach (var (store, spec) in stores)
        {
            var options = spec!.AsObject();
            var indexes = options["indexes"]!.DeepClone();
            options.Remove("indexes");
            Write(new() { ["store"] = store, ["options"] = options.DeepClone(), ["indexes"] = indexes });
            var page = new JsonObject { ["limit"] = 1000 };
            while (true)
            {
                var rows = db.Scan(store, page);
                foreach (var item in rows) Field(item!["value"], new(), item["primaryKey"]);
                if (rows.Count < 1000) break;
                page["afterKey"] = rows[^1]!["key"]!.DeepClone();
                page["afterPrimaryKey"] = rows[^1]!["primaryKey"]!.DeepClone();
            }
        }
        db.Commit();
    }
}
