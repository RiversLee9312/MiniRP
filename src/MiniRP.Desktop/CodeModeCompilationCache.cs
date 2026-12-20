using Microsoft.ClearScript.V8;

namespace MiniRP.Desktop;

/// <summary>Holds only V8 code-cache bytes for the two immutable, bundled Code Mode scripts.</summary>
internal sealed class CodeModeCompilationCache
{
    private sealed record Entry(string Source, byte[] Bytes);
    private Entry? runtime;
    private Entry? bootstrap;

    internal void ExecuteRuntime(V8ScriptEngine engine, string source, bool trace)
    {
        Execute(engine, "code-mode-runtime.js", source, ref runtime, "runtime", trace);
    }

    internal void ExecuteBootstrap(V8ScriptEngine engine, string source, bool trace)
    {
        Execute(engine, "plugin.js", source, ref bootstrap, "bootstrap", trace);
    }

    private void Execute(V8ScriptEngine engine, string name, string source, ref Entry? slot, string stage, bool trace)
    {
        var started = trace ? LabTrace.Begin() : 0;
        var accepted = false;
        V8Script script;
        var entry = Volatile.Read(ref slot);
        if (entry is null)
        {
            // Independent concurrent first loads may compile in parallel. Publish a
            // complete immutable entry once; no engine or context is retained.
            script = engine.Compile(name, source, V8CacheKind.Code, out var bytes);
            if (bytes is { Length: > 0 })
                Interlocked.CompareExchange(ref slot, new Entry(source, bytes), null);
        }
        else if (entry is not null && string.Equals(entry.Source, source, StringComparison.Ordinal))
        {
            // V8 compiles normally when it rejects the cached bytes.
            script = engine.Compile(name, source, V8CacheKind.Code, entry.Bytes, out accepted);
        }
        else script = engine.Compile(name, source);

        using (script)
        {
            if (started != 0) LabTrace.Record("desktop.bundle_" + stage + "_compile", started, accepted ? 1 : 0);
            var executeStarted = trace ? LabTrace.Begin() : 0;
            engine.Execute(script);
            if (executeStarted != 0) LabTrace.Record("desktop.bundle_" + stage + "_execute", executeStarted);
        }
    }
}
