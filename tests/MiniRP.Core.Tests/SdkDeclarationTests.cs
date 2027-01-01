using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class SdkDeclarationTests
{
    [TestMethod]
    public void EverySdkTypeHasOneOwnerAndPassesThePluginDeclarationValidator()
    {
        var catalog = JsonValues.ParseObject(PluginRuntime.Resource("MiniRP.SkillTypes.json"));
        var host = JsonValues.ParseObject(PluginRuntime.Resource("MiniRP.HostSkills.json"))
            .Select(pair => pair.Value.GetString("name")).ToHashSet(StringComparer.Ordinal);
        var owners = new Dictionary<TypeIdentifier, string>();
        foreach (var (name, entry) in catalog)
        {
            var types = entry.GetArray("exportedTypes").OfType<JsonObject>().ToArray();
            foreach (var type in types)
            {
                var id = TypeIdentifier.Parse(type.GetString("id"));
                Assert.AreEqual(name, id.Skill);
                Assert.IsTrue(id.Package is "minirp.api" or "minirp.base");
                owners.Add(id, name);
            }
        }
        foreach (var symbol in new[] { "Selector", "Transform", "Selection", "Template", "ISelectable", "IMutableSelectable",
                     "ExpressionNode", "ScriptGlobals", "SdkModule" })
            Assert.IsTrue(owners.ContainsKey(new("minirp.api", "CodeMode", symbol)));
        Assert.IsTrue(owners.ContainsKey(TypeIdentifier.Parse("minirp.api.Library.LibrarySchema")));
        Assert.IsTrue(owners.ContainsKey(TypeIdentifier.Parse("minirp.api.Development.PluginCheck")));
        Assert.IsTrue(owners.ContainsKey(TypeIdentifier.Parse("minirp.api.Skills.SkillExportedType")));
        Assert.IsTrue(owners.ContainsKey(TypeIdentifier.Parse("minirp.base.CodeMode.CodeModeSkillMap")));
        Assert.IsFalse(owners.Keys.Any(id => id.Name is "ServiceURL" or "ActionURL"));

        foreach (var (name, entry) in catalog)
        {
            foreach (var import in entry.GetArray("importedTypes"))
            {
                var id = TypeIdentifier.Parse(import.GetString("id"));
                Assert.AreEqual(1, import!.AsObject().Count);
                Assert.AreNotEqual(name, id.Skill);
                Assert.AreEqual(id.Skill, owners[id]);
            }
            foreach (var environment in new[] { "plugin", "codemode" })
            {
                var (exported, imported) = SkillTypeCatalog.For(name, environment);
                var resolve = SkillTypeScope.SdkResolver(environment);
                var scope = new SkillTypeScope(exported, imported, (id, _) => resolve(id), sdk: true);
                _ = new SkillTypeCompiler(exported, scope);
                foreach (var type in exported)
                {
                    Assert.IsTrue(PluginSkillExports.Available(type, environment));
                    foreach (var (_, overloads) in type.GetObject("methods"))
                        foreach (var method in overloads!.AsArray().OfType<JsonObject>())
                        {
                            Assert.IsTrue(PluginSkillExports.Available(method, environment));
                            Assert.IsNotEmpty(method.GetObject("example").GetString(environment));
                            Assert.AreEqual(1, method.GetObject("example").Count);
                        }
                }
                foreach (var import in imported)
                {
                    var id = TypeIdentifier.Parse(import.GetString("id"));
                    if (environment == "plugin")
                    {
                        Assert.AreEqual("minirp.api", id.Package);
                        Assert.IsTrue(host.Contains(id.Skill), $"Unknown plugin import {name} → {id}");
                    }
                    else
                        Assert.IsFalse(id.Skill is "Development" or "Sessions" or "Picker",
                            $"Plugin-only type imported by Code Mode {name} → {id}");
                    Assert.IsNotNull(resolve(id)?.FindExport(id), $"{environment} {name} imports unavailable {id}");
                }
            }
        }
    }

    [TestMethod]
    public void OneDocumentCanBeProjectedForBothEnvironmentsWithoutMutatingItsExamples()
    {
        var action = JsonValues.ParseObject("""
            {"name":"sample","example":{"plugin":"pluginExample()","codemode":"codeExample()"}}
            """);
        var original = new SkillDocument(new JsonObject { ["name"] = "Sample", ["version"] = 1 }, [action], [], [], [], []);
        foreach (var environment in new[] { "codemode", "plugin" })
        {
            var doc = SkillDocumentation.Read(SkillDocumentation.Project(original, environment));
            var examples = doc.Actions.Single().GetObject("example");
            Assert.AreEqual(1, examples.Count);
            Assert.IsTrue(examples.ContainsKey(environment));
        }
        Assert.AreEqual(2, action.GetObject("example").Count);
    }
}
