using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Cli;

/// <summary>Terminal projection of the active room and the scope of outgoing chat operations.</summary>
internal sealed class TerminalRoom
{
    internal enum Submission { Message, Answer, ChooseScene, AttachInCopilot, OpenCopilot }
    internal readonly record struct AttachmentTarget(string Preset, string Room, string Scene, string Question);

    private readonly HashSet<string> generating = new(StringComparer.Ordinal);
    private JsonArray groups = new();
    private JsonArray? scenes;
    private JsonObject? environmentQuestion;
    private JsonObject? copilotQuestion;
    private bool copilotCamera;

    public string Preset { get; private set; } = "";
    public string Chat { get; private set; } = "";
    public string Scene { get; private set; } = "";
    public string Title { get; private set; } = "";
    public bool Busy { get; set; }
    public bool CopilotEnabled { get; private set; }
    public bool Ensemble => scenes is not null;
    public bool IsGenerating => generating.Count > 0;
    public JsonObject? Question => environmentQuestion ?? copilotQuestion;
    public bool CanChangePresence => scenes?.Any(scene => scene.GetString("id") == Scene && scene.GetBoolean("singleThreaded")) == true;
    private bool IsDebugChat => !copilotCamera && scenes?.Any(scene => scene.GetString("id") == Scene &&
        scene.GetString("private_participant").Length > 0) == true;

    public void SelectPreset(string preset)
    {
        if (Preset != preset) generating.Clear();
        Preset = preset;
    }

    public void OpenHome(string preset) => Reset(preset, "", "");

    public void Load(JsonObject loaded)
    {
        var chat = loaded.GetObject("chat");
        Reset(loaded.GetString("preset"), chat.GetString("id"), chat.GetString("name"));
        scenes = loaded["ensemble_chats"] as JsonArray;
        groups = loaded.GetArray("ensemble_groups");
        CopilotEnabled = loaded.GetBoolean("copilot_enabled");
    }

    private void Reset(string preset, string chat, string title)
    {
        SelectPreset(preset);
        if (Chat != chat)
        {
            generating.Remove("chat");
            generating.Remove("env");
        }
        Chat = chat;
        Scene = "";
        Title = title;
        scenes = null;
        groups = new();
        environmentQuestion = copilotQuestion = null;
        copilotCamera = CopilotEnabled = false;
    }

    public bool OpenScene(JsonObject loaded)
    {
        if (!Matches(loaded)) return false;
        Scene = loaded.GetString("conversation");
        copilotCamera = loaded.GetBoolean("copilot_camera");
        return true;
    }

    public bool ApplyQuestion(JsonObject item)
    {
        if (!Matches(item)) return false;
        environmentQuestion = item["question"] as JsonObject;
        return true;
    }

    public bool ApplyCopilot(JsonObject item, out JsonObject? newQuestion)
    {
        newQuestion = null;
        if (!Matches(item)) return false;
        CopilotEnabled = item.GetBoolean("enabled");
        var question = item["question"] as JsonObject;
        if (question is not null && question.GetString("id") != copilotQuestion.GetString("id"))
            newQuestion = question;
        copilotQuestion = question;
        return true;
    }

    public void RefreshScenes(JsonObject item)
    {
        if (!Matches(item)) return;
        scenes = item.GetArray("items");
        groups = item.GetArray("groups");
    }

    public void SetGenerating(JsonObject item)
    {
        if (!Matches(item)) return;
        var role = item.GetString("agent");
        if (item.GetBoolean("value")) generating.Add(role);
        else generating.Remove(role);
    }

    public bool Matches(JsonObject item) =>
        (item.GetString("preset") is "" || item.GetString("preset") == Preset) &&
        (item.GetString("chat") is "" || item.GetString("chat") == Chat);

    public Submission PlanInput(string role, bool system)
    {
        if (role != "chat") return Submission.Message;
        if (environmentQuestion is not null) return Submission.Answer;
        if (CopilotEnabled && !IsDebugChat)
        {
            if (system) return Submission.AttachInCopilot;
            return !Ensemble || copilotCamera ? Submission.Answer : Submission.OpenCopilot;
        }
        return Ensemble && Scene.Length == 0 ? Submission.ChooseScene : Submission.Message;
    }

    public JsonObject Message(string role, string text, JsonArray? attachments, bool system) => new()
    {
        ["op"] = generating.Contains(role) && (role != "chat" || !Ensemble) ? "steer" : "message",
        ["agent"] = role, ["role"] = system || role == "chat" && IsDebugChat ? "system" : "user",
        ["chat"] = Chat, ["conversation"] = role == "chat" ? Scene : "", ["preset"] = Preset,
        ["text"] = text, ["attachments"] = attachments?.DeepClone()
    };

    public JsonObject Answer(string text, int? option, JsonArray? attachments)
    {
        var command = new JsonObject
        {
            ["op"] = environmentQuestion is null ? "copilot_input" : "answer_room_question",
            ["preset"] = Preset, ["chat"] = Chat, ["question"] = Question.GetString("id"),
            ["text"] = text, ["attachments"] = attachments?.DeepClone()
        };
        if (option is int index) command["option"] = index;
        return command;
    }

    public AttachmentTarget CaptureAttachmentTarget(string role) => new(Preset, role == "preset" ? "" : Chat,
        role == "chat" ? Scene : "", role == "chat" ? Question.GetString("id") : "");

    public JsonArray SceneChoices(string playerHere)
    {
        if (scenes is null) return new();
        return new(scenes.Select(scene =>
        {
            var groupId = scene.GetString("group");
            var group = groups.FirstOrDefault(item => item.GetString("id") == groupId).GetString("name");
            var name = scene.GetString("name");
            if (groupId != "default" && group.Length > 0) name = group + " · " + name;
            if (scene.GetBoolean("singleThreaded") && scene.GetBoolean("player_joined")) name += " · " + playerHere;
            return new JsonObject { ["id"] = scene.GetString("id"), ["name"] = name };
        }).ToArray());
    }
}
