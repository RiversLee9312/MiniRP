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
    case ["verify-container-rollback", var workspace, var preset, var room]:
        await Recover(workspace, preset, room, null);
        Console.WriteLine("Verified pre-ARM64 workspace checkpoint.");
        break;
    case ["recover-container-rollback", var workspace, var preset, var room, var destination]:
        await Recover(workspace, preset, room, destination);
        Console.WriteLine("Created verified workspace recovery copy.");
        break;
    case ["export-container-original", var workspace, var preset, var room, var destination]:
        using (var cancel = new CancellationTokenSource())
        {
            ConsoleCancelEventHandler handler = (_, args) => { args.Cancel = true; cancel.Cancel(); };
            Console.CancelKeyPress += handler;
            try { await ContainerRecovery.ExportOriginal(workspace, preset, room, destination, cancel.Token); }
            finally { Console.CancelKeyPress -= handler; }
        }
        Console.WriteLine("Exported verified original workspace disk for offline recovery.");
        break;
    default:
        throw new ArgumentException("Expected build|verify <repository>, compile <source.jsonl> <output.library>, export <input.library> <new.jsonl>, verify-container-rollback <workspace> <preset> <room|preset> or recover-container-rollback <workspace> <preset> <room|preset> <new-workspace> or export-container-original <workspace> <preset> <room|preset> <new-directory>.");
}

static async Task Recover(string workspace, string preset, string room, string? destination)
{
    using var cancel = new CancellationTokenSource();
    ConsoleCancelEventHandler handler = (_, args) => { args.Cancel = true; cancel.Cancel(); };
    Console.CancelKeyPress += handler;
    try { await ContainerRecovery.Run(workspace, preset, room, destination, cancel.Token); }
    finally { Console.CancelKeyPress -= handler; }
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
        // Older checkouts generated this one retired built-in Agent template.
        // Keep the stale-output check for every other fixture and asset.
        if (!verify && area == "src/MiniRP.Core/BasePlugin")
        {
            var retired = Path.Combine(output, "agents", "title.library");
            if (!generated.Contains(retired)) File.Delete(retired);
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
