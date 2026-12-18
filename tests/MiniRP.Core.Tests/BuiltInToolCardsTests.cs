using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class BuiltInToolCardsTests
{
    [TestMethod]
    public void EveryHostToolHasLabelsAndReadOnlyTraceCards()
    {
        var source = Path.Combine(TestWorkspace.Root, "src", "MiniRP.Core");
        var tools = Directory.EnumerateFiles(source, "*.cs", SearchOption.TopDirectoryOnly)
            .SelectMany(path => Regex.Matches(File.ReadAllText(path), "\\bDefine\\(\"([A-Za-z_]+)\""))
            .Select(match => match.Groups[1].Value)
            .Concat(NativeSkillDirectory.Entries.SelectMany(entry => entry.Actions))
            .Concat(["getContainer", "getFile", "getDirectory", "entries", "stat", "move", "rename", "open", "close", "remove"])
            .Concat(["activateSkill", "preview"])
            .ToHashSet(StringComparer.Ordinal);
        // These labels remain readable on previously recorded traces only.
        tools.UnionWith(["db_list", "db_read", "db_write", "db_patch", "db_delete", "history_recall", "waitShell", "watch", "unwatch"]);
        tools.UnionWith(["add_fact", "remove_fact", "replace_fact", "my_chats", "chat_history", "chat_participation", "delete_ensemble_chat", "set_chat_members", "set_chat_search_guidance", "set_room_title",
            "set_date", "inspect_chats", "set_phase", "inspect_world", "create_ensemble_chat"]);
        tools.UnionWith(["catalog", "plugin_state_read", "plugin_card_show", "transaction", "append_item", "assign_agent_template", "configure_chat_appearance", "configure_copilot", "configure_date", "configure_env_chat", "configure_experience", "edit_agent_template", "inspect_preset", "list_agent_templates", "list_chat_backgrounds", "read_agent_template", "remove_item", "set_character_avatar", "set_value"]);
        tools.UnionWith(["query", "read_library_entry", "write_library_entry", "delete_library_entry",
            "read_manual", "cache_library_research", "add_result", "select_results", "create_page", "set_page",
            "import_asset", "export_asset", "watch_asset", "unwatch_asset", "db_watch", "create_asset", "list_assets",
            "rename_asset", "delete_asset", "finish_preset_setup"]);
        tools.UnionWith(["inbox_status", "outbox_status", "cancel_call", "embed", "curl", "ffmpeg", "ffprobe"]);
        var catalog = AgentLanguage.ReadLabels("AgentToolNames");
        CollectionAssert.AreEquivalent(tools.ToArray(), catalog.Select(tool => tool.Key).ToArray());
        foreach (var name in tools)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(BuiltInToolCards.Title(name, "en")), name);
            Assert.AreNotEqual(BuiltInToolCards.Title(name, "en"), BuiltInToolCards.Title(name, "zh-CN"), name);
            Assert.IsFalse(string.IsNullOrWhiteSpace(BuiltInToolCards.Title(name, "zh-TW")), name);
            var arguments = new JsonObject();
            foreach (var key in catalog.GetObject(name).GetArray("arguments"))
                arguments[JsonValues.GetText(key)] = "fixture";
            foreach (var (phase, data) in new[] { ("arguments", arguments.ToJsonString()), ("result", "{\"staged\":true}") })
            {
                var card = BuiltInToolCards.Present(name, phase, data, false, "zh-Hans");
                Assert.IsNotNull(card, $"{name} {phase}");
                StringAssert.StartsWith(card.GetString("program"), "root = ToolFacts(");
                Assert.IsFalse(ToolPresentation.ContainsAction(card.GetString("program")));
            }
        }
    }

    [TestMethod]
    public void PresetCardsLocalizeValuesAndKeepLongTextOutOfPrograms()
    {
        var date = BuiltInToolCards.Present("configure_date", "arguments", """
            {"mode":"plugin","initial_date":"2025-09-01"}
            """, false, "zh-Hans");
        Assert.IsNotNull(date);
        Assert.AreEqual("设置日历", date.GetString("title"));
        var dateRows = date.GetObject("state").GetArray("rows");
        Assert.AreEqual("由插件管理", dateRows[0].GetString("value"));
        Assert.AreEqual("起始日期", dateRows[1].GetString("label"));
        Assert.AreEqual("2025-09-01", dateRows[1].GetString("value"));

        var prompt = string.Concat(Enumerable.Repeat("Write a scene with @OpenUrl and \"quotes\".\n", 60));
        var edited = BuiltInToolCards.Present("set_value", "arguments",
            new JsonObject { ["path"] = "chat_agent.system_prompt", ["value"] = prompt }.ToJsonString(), false, "zh-TW");
        Assert.IsNotNull(edited);
        var settings = edited.GetObject("state").GetArray("rows");
        Assert.AreEqual("聊天指令", settings[0].GetString("value"));
        Assert.AreEqual(prompt, settings[1].GetString("value"));
        Assert.IsFalse(edited.GetString("program").Contains("@OpenUrl", StringComparison.Ordinal));
        Assert.IsNull(BuiltInToolCards.Present("set_value", "arguments", "{invalid", false, "en"));
        Assert.IsNull(BuiltInToolCards.Present("third_party", "result", "{}", false, "en"));
    }

    [TestMethod]
    public void CardsDisplayTypedAddressesAndLocalizedSkillNames()
    {
        const string href = "minirp://assets/minirp.base/fixture";
        var address = AssetUrlValue.Write(href);
        const string web = "https://fixture.invalid/page";
        var card = BuiltInToolCards.Present("openUrl", "arguments",
            new JsonObject { ["url"] = WebUrl.Parse(web)!.ToJson() }.ToJsonString(), false, "zh-Hans");
        Assert.IsNotNull(card);
        Assert.AreEqual(web, card.GetObject("state").GetArray("rows")[0].GetString("value"));
        var transfer = BuiltInToolCards.Present("curl", "arguments",
            new JsonObject { ["readAssets"] = new JsonArray(address.DeepClone()) }.ToJsonString(), false, "zh-Hans");
        Assert.IsNotNull(transfer);
        Assert.IsTrue(transfer.GetObject("state").GetArray("rows").Any(row => row.GetString("value") == href));
        var skill = BuiltInToolCards.Present("activateSkill", "result", """
            {"skills":[{"name":"ContainerFS","displayName":"容器文件系统"}]}
            """, false, "zh-Hans");
        Assert.IsNotNull(skill);
        Assert.IsTrue(skill.GetObject("state").GetArray("rows").Any(row => row.GetString("value") == "容器文件系统"));
    }
}
