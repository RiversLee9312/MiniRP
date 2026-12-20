using Microsoft.ClearScript.V8;
using MiniRP.Desktop;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class CodeModeCompilationCacheTests
{
    [TestMethod]
    public void CachedSourceRunsInFreshIsolatesAndDifferentSourceIsCompiledNormally()
    {
        var cache = new CodeModeCompilationCache();
        const string bundled = "globalThis.counter = (globalThis.counter || 0) + 1;";
        using (var first = new V8ScriptEngine())
        {
            cache.ExecuteRuntime(first, bundled, trace: false);
            Assert.AreEqual(1, Convert.ToInt32(first.Evaluate("counter")));
            first.Execute("counter = 99;");
        }
        using (var next = new V8ScriptEngine())
        {
            cache.ExecuteRuntime(next, bundled, trace: false);
            Assert.AreEqual(1, Convert.ToInt32(next.Evaluate("counter")));
        }
        using (var different = new V8ScriptEngine())
        {
            cache.ExecuteRuntime(different, "globalThis.counter = 7;", trace: false);
            Assert.AreEqual(7, Convert.ToInt32(different.Evaluate("counter")));
        }
        using (var original = new V8ScriptEngine())
        {
            cache.ExecuteRuntime(original, bundled, trace: false);
            Assert.AreEqual(1, Convert.ToInt32(original.Evaluate("counter")));
        }
    }

    [TestMethod]
    public void ConcurrentFirstLoadsRetainIndependentGlobals()
    {
        var cache = new CodeModeCompilationCache();
        const string bundled = "globalThis.counter = (globalThis.counter || 0) + 1;";
        Parallel.For(0, 4, _ =>
        {
            using var engine = new V8ScriptEngine();
            cache.ExecuteBootstrap(engine, bundled, trace: false);
            Assert.AreEqual(1, Convert.ToInt32(engine.Evaluate("counter")));
            engine.Execute("counter = 99;");
        });
    }
}
