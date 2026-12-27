using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class PluginCompiler
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly Lazy<string> Compiler = new(() => ReadBundle("MiniRP.PluginCompiler.br"));

    internal static string ReadBundle(string name)
    {
        using var resource = typeof(PluginCompiler).Assembly.GetManifestResourceStream(name)!;
        using var decoder = new BrotliStream(resource, CompressionMode.Decompress);
        using var reader = new StreamReader(decoder, Utf8);
        return reader.ReadToEnd();
    }

    internal static bool Source(string path) => path.EndsWith(".ts", StringComparison.Ordinal)
        || path.EndsWith(".mts", StringComparison.Ordinal);

    internal static string Output(string path) => Source(path) ? path[..^2] + "js" : path;

    internal static bool DevelopmentOnly(string path) =>
        path.Split('/').Any(segment => segment is ".git" or "node_modules" or ".keys" or ".vscode" or ".idea"
            || segment.StartsWith(".env", StringComparison.OrdinalIgnoreCase)) ||
        path.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".d.mts", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".map", StringComparison.OrdinalIgnoreCase) ||
        path.Equals(PluginLegacyMigration.MarkerFile, StringComparison.OrdinalIgnoreCase) ||
        path is "tsconfig.json" or "package-lock.json" or "package.json" ||
        Path.GetExtension(path).ToLowerInvariant() is ".pfx" or ".p12" or ".pem" or ".key";

    internal static async Task<JsonObject> Compile(Dictionary<string, string> inputs, JsonObject manifest, HostPort? port, CancellationToken ct)
    {
        PluginSkillExports.ValidateDeclarations(manifest);
        var result = new JsonObject();
        var services = manifest.GetObject("actions").GetObject("services");
        if (!inputs.Keys.Any(Source) && services.Count == 0)
        {
            PluginRpc.Validate(manifest);
            return result;
        }
        foreach (var (_, spec) in services)
        {
            if (spec is not JsonObject service || service.ContainsKey("methods") || service.ContainsKey("hooks") || service.ContainsKey("access"))
                throw new InvalidDataException("Declare access on the exporting Skill and let the compiler generate methods.");
        }
        var entry = manifest.GetString("entry");
        if (!inputs.ContainsKey(entry)) throw new InvalidDataException("Missing plugin entry.");
        var files = new JsonObject();
        long bytes = 0;
        foreach (var (name, path) in inputs)
        {
            if (!Source(name)) continue;
            if ((bytes += new FileInfo(path).Length) > PluginPackage.MaxScriptBytes)
                throw new InvalidDataException("TypeScript sources exceed 2 MiB.");
            files[name] = await File.ReadAllTextAsync(path, Utf8, ct);
        }
        manifest["entry"] = Output(entry);
        var payload = JsonValues.Serialize(new JsonObject
        {
            ["files"] = files, ["module"] = Output(entry).EndsWith(".mjs", StringComparison.Ordinal),
            ["services"] = services.DeepClone()
        });
        var reply = port is null ? await CompileSdk(payload, ct) : await CompileDraft(port, payload, ct);
        if (reply.GetString("error") is { Length: > 0 } error) throw new InvalidDataException(error);
        result = reply.GetObject("result");
        if (files.Any(pair => result[pair.Key] is not JsonValue))
            throw new InvalidDataException("Incomplete TypeScript compilation.");
        foreach (var (id, spec) in services)
        {
            var contract = reply.GetObject("contracts").GetObject(id);
            spec!["methods"] = contract["methods"]?.DeepClone() ?? throw new InvalidDataException("Missing service metadata.");
            if (contract["hooks"] is JsonObject { Count: > 0 } hooks) spec["hooks"] = hooks.DeepClone();
        }
        PluginRpc.Validate(manifest);
        return result;
    }

    private static async Task<JsonObject> CompileDraft(HostPort port, string payload, CancellationToken ct)
    {
        var isolate = WorkspaceIds.New();
        Task<JsonObject> Send(JsonObject request)
        {
            request["isolate"] = isolate;
            request["run"] = isolate;
            return port.CallHost("plugin_script", request, ct, TimeSpan.FromSeconds(10));
        }
        try
        {
            await Send(new() { ["action"] = "load", ["bootstrap"] = Compiler.Value, ["source"] = "void 0;" });
            return await Send(new() { ["action"] = "start", ["payload"] = payload });
        }
        finally { port.CloseScriptIsolate(isolate); }
    }

    // Only the command-line packer needs Node. Draft publication runs the identical
    // trusted compiler in a short-lived host isolate without plugin bindings.
    private static async Task<JsonObject> CompileSdk(string payload, CancellationToken ct)
    {
#if MINIRP_ANDROID_BIONIC
        throw new PlatformNotSupportedException();
#else
        var start = new ProcessStartInfo("node")
        {
            WorkingDirectory = AppContext.BaseDirectory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, StandardInputEncoding = Utf8,
            RedirectStandardOutput = true, StandardOutputEncoding = Utf8
        };
        start.Environment.Remove("MINIRP_SIGNING_PASSWORD");
        start.Environment.Remove("MINICHAT_SIGNING_PASSWORD");
        start.Environment.Remove("NODE_OPTIONS");
        start.ArgumentList.Add("-e");
        start.ArgumentList.Add("""
            const { compiler, payload } = JSON.parse(require('node:fs').readFileSync(0, 'utf8'))
            const context = { payload }
            const output = require('node:vm').runInNewContext(
              compiler + '\n__minirp.start("", payload); __minirp.poll()', context,
              {timeout: 10000, contextCodeGeneration: {strings:false, wasm:false}})
            process.stdout.write(output)
            """);
        using var process = Process.Start(start) ?? throw new IOException("Install Node.js to compile TypeScript plugins.");
        using var cancel = ct.Register(() => { if (!process.HasExited) process.Kill(); });
        var output = process.StandardOutput.ReadToEndAsync(ct);
        await process.StandardInput.WriteAsync(JsonValues.Serialize(new JsonObject
        {
            ["compiler"] = Compiler.Value, ["payload"] = payload
        }).AsMemory(), ct);
        process.StandardInput.Close();
        await process.WaitForExitAsync(ct);
        if (process.ExitCode != 0) throw new InvalidDataException("TypeScript compiler failed.");
        return JsonValues.ParseObject(await output);
#endif
    }
}
