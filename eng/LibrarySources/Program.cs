using MiniRP.Core;

switch (args)
{
    case ["build" or "verify", var root]:
        Build(Path.GetFullPath(root), args[0] == "verify");
        break;
    case ["compile", var source, var output]:
        LibrarySource.Compile(source, output);
        break;
    case ["export", var library, var source]:
        LibrarySource.Export(library, source);
        break;
    default:
        throw new ArgumentException("Expected build|verify <repository> or compile <source.jsonl> <output.library> or export <input.library> <new.jsonl>.");
}

static void Build(string root, bool verify)
{
    var target = Path.Combine(root, "artifacts", "libraries");
    Directory.CreateDirectory(target);
    using var lease = Acquire(Path.Combine(root, "artifacts", "libraries.lock"));
    var scan = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false };
    ManualSource.Build(root, Path.Combine(target, "manual.library"), verify);
    var count = 1;
    foreach (var area in new[] { "src/MiniRP.Core/BasePlugin", "examples", "tests/fixtures" })
    {
        var tree = Path.Combine(root, area);
        var output = Path.Combine(target, area);
        var generated = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(tree, "*", scan))
        {
            var relative = Path.GetRelativePath(tree, file);
            var path = Path.Combine(output, relative);
            if (file.EndsWith(".jsonl", StringComparison.Ordinal))
            {
                path = Path.ChangeExtension(path, "library");
                if (verify) Verify(file, path);
                else LibrarySource.Compile(file, path);
                count++;
            }
            else
            {
                if (area.StartsWith("src/", StringComparison.Ordinal) ||
                    area == "examples" && relative.Split(Path.DirectorySeparatorChar) is not [_, "plugin", ..] ||
                    Path.GetExtension(file) is not (".js" or ".ts" or ".mts" or ".openui" or ".png" or ".mp4" or ".m4a" or ".md") ||
                    Path.GetDirectoryName(file)!.EndsWith(".texts", StringComparison.Ordinal)) continue;
                if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(File.ReadAllBytes(file)))
                {
                    if (verify) throw new InvalidDataException($"Missing or stale asset: {relative}");
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.Copy(file, path, overwrite: true);
                }
            }
            generated.Add(path);
        }
        // Never let a deleted fixture or example asset silently enter a signed package.
        if (Directory.Exists(output))
            foreach (var stale in Directory.EnumerateFiles(output, "*", scan).Except(generated))
                if (!stale.EndsWith(".tmp", StringComparison.Ordinal))
                    throw new InvalidDataException($"Unexpected generated asset in {area}. Clean artifacts/libraries and rebuild.");
    }
    Console.WriteLine($"{(verify ? "Verified" : "Built")} {count} Library resources.");
}

static FileStream Acquire(string path)
{
    for (int attempt = 0; ; attempt++)
    {
        try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) when (attempt < 300) { Thread.Sleep(100); }
    }
}

static void Verify(string source, string output)
{
    var scratch = Directory.CreateTempSubdirectory();
    try
    {
        var rebuilt = Path.Combine(scratch.FullName, "rebuilt.library");
        var exported = Path.Combine(scratch.FullName, "exported.jsonl");
        var roundTrip = Path.Combine(scratch.FullName, "round-trip.library");
        LibrarySource.Compile(source, rebuilt);
        LibrarySource.Export(output, exported);
        LibrarySource.Compile(exported, roundTrip);
        var expected = File.ReadAllBytes(output);
        if (!expected.AsSpan().SequenceEqual(File.ReadAllBytes(rebuilt)) ||
            !expected.AsSpan().SequenceEqual(File.ReadAllBytes(roundTrip)))
            throw new InvalidDataException($"Library rebuild or round trip failed: {Path.GetFileName(source)}");
    }
    finally { scratch.Delete(recursive: true); }
}
