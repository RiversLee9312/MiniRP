using System.Text.Json.Nodes;
using MiniRP.Cli;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class TerminalLocalizationTests
{
    [TestMethod]
    public void EveryTerminalLocaleHasTheSameKeysAndKeepsCommandPlaceholders()
    {
        var path = Path.Combine(TestWorkspace.Root, "src", "MiniRP.Cli", "TerminalMessages.json");
        var translations = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        var available = TerminalLanguage.Available.ToArray();
        Assert.HasCount(50, available);
        CollectionAssert.AreEquivalent(translations.Select(item => item.Key).ToArray(), available);
        var expected = translations["en"]!.AsObject().Select(item => item.Key).ToArray();

        foreach (var locale in available)
        {
            var entries = translations[locale]!.AsObject();
            CollectionAssert.AreEquivalent(expected, entries.Select(item => item.Key).ToArray(), locale);
            var language = new TerminalLanguage(locale);
            foreach (var (key, value) in entries)
            {
                Assert.IsFalse(string.IsNullOrWhiteSpace(value?.ToString()), $"{locale} {key}");
                if (key is "terminal_open_copilot" or "terminal_copilot_attach")
                {
                    Assert.AreEqual(2, value!.ToString().Split("%1$s", StringSplitOptions.None).Length, locale);
                    var rendered = language.Text(key, "/fixture");
                    StringAssert.Contains(rendered, "/fixture", locale);
                    Assert.IsFalse(rendered.Contains("%1$s", StringComparison.Ordinal), locale);
                }
                else Assert.AreEqual(value!.ToString(), language.Text(key), $"{locale} {key}");
            }
        }
    }

    [TestMethod]
    public void SavedLocaleAndSystemFallbackResolveWithScriptAndDirection()
    {
        var language = new TerminalLanguage("zh-TW", "ja-JP");
        Assert.AreEqual("zh-Hant", language.Locale);
        Assert.AreEqual("設定", language.Text("settings"));
        language.Select("");
        Assert.AreEqual("ja", language.Locale);
        Assert.AreEqual("設定", language.Text("settings"));
        language.Select("ar-EG");
        Assert.IsTrue(language.RightToLeft);
        StringAssert.Contains(language.Text("terminal_open_copilot", "/copilot"), "\u2068/copilot\u2069");
        language.Select("zz-ZZ");
        Assert.AreEqual("ja", language.Locale);
        Assert.AreEqual("en", new TerminalLanguage("", "zz-ZZ").Locale);
        Assert.AreEqual("pt-BR", TerminalLanguage.Resolve("pt-PT"));
        Assert.AreEqual("fil", TerminalLanguage.Resolve("tl-PH"));
        Assert.AreEqual("pa", TerminalLanguage.Resolve("pa-Guru-IN"));
        Assert.AreEqual("sr", TerminalLanguage.Resolve("sr-Cyrl-RS"));
        Assert.IsNull(TerminalLanguage.Resolve("pa-Arab-PK"));
        Assert.IsNull(TerminalLanguage.Resolve("sr-Latn-RS"));
        Assert.IsNull(TerminalLanguage.Resolve("zh-Latn"));
    }

    [TestMethod]
    public void ErrorDisplayUsesKnownKeysAndKeepsUnknownDiagnostics()
    {
        var language = new TerminalLanguage("fr");
        StringAssert.Contains(language.Error(new() { ["message_key"] = "terminal_file_path", ["message"] = "Original" }), "chemin");
        Assert.AreEqual("Provider detail", language.Error(new() { ["message_key"] = "unknown", ["message"] = "Provider detail" }));
    }

    [TestMethod]
    public void BuiltInSettingsUseTheirLocalizedLabel()
    {
        var input = new JsonObject
        {
            ["type"] = "link", ["label"] = "language", ["title"] = "Language",
            ["url"] = "minirp://hooks/minirp.app/language"
        };
        var language = new TerminalLanguage("fr");
        Assert.AreEqual(TerminalSettingItem.Destination.Language, TerminalSettingItem.Read(input)?.Opens);
        Assert.AreEqual("Langue", TerminalSettingItem.Title(input, language, "other"));
        input["localizedTitle"] = "Translated title";
        Assert.AreEqual("Translated title", TerminalSettingItem.Title(input, language, "other"));
    }

    [TestMethod]
    public void CommandOptionsAcceptLocalizedDigitsAndValidateTheTarget()
    {
        Assert.AreEqual(TerminalCommand.Language, TerminalInput.Parse("/language").Command);
        StringAssert.Contains(TerminalInput.Footer, "/language");
        Assert.IsTrue(TerminalInput.Parse("/stop").WhileLoading);
        var answer = TerminalInput.Parse("/answer ٢ /attach");
        Assert.IsTrue(answer.TryAnswer(2, out var index, out var attachment));
        Assert.AreEqual(1, index);
        Assert.IsTrue(attachment);
        Assert.IsFalse(answer.TryAnswer(1, out _, out _));
        CollectionAssert.AreEqual(new[] { "chat", "/answer" }, new[]
        {
            TerminalInput.Parse("chat").Argument, TerminalInput.Parse("/system /answer").Argument
        });
    }

    [TestMethod]
    public void RoomKeepsAgentStatusAndRejectsStaleAttachmentTargets()
    {
        var room = new TerminalRoom();
        room.Load(new() { ["preset"] = "preset-a", ["chat"] = new JsonObject { ["id"] = "chat-a" } });
        room.SetGenerating(new() { ["agent"] = "preset", ["value"] = true });
        room.SetGenerating(new() { ["agent"] = "chat", ["value"] = true });
        room.SetGenerating(new() { ["agent"] = "chat", ["value"] = false });
        Assert.IsTrue(room.IsGenerating);
        Assert.AreEqual("steer", room.Message("preset", "fixture", null, false).GetString("op"));
        Assert.AreEqual("message", room.Message("chat", "fixture", null, false).GetString("op"));
        Assert.IsFalse(room.ApplyQuestion(new() { ["chat"] = "chat-b", ["question"] = new JsonObject { ["id"] = "stale" } }));
        var target = room.CaptureAttachmentTarget("chat");
        Assert.IsTrue(room.ApplyQuestion(new() { ["chat"] = "chat-a", ["question"] = new JsonObject { ["id"] = "current" } }));
        Assert.AreNotEqual(target, room.CaptureAttachmentTarget("chat"));
        Assert.AreEqual(TerminalRoom.Submission.Answer, room.PlanInput("chat", false));
        Assert.AreEqual("answer_room_question", room.Answer("fixture", null, null).GetString("op"));
    }
}
