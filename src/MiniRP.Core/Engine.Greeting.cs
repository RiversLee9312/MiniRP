using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class Engine
{
    private const string GreetingPending = "greeting_pending";

    private bool CanGreet => turnRouting.For("chat") is { Model.Length: > 0, Url.Length: > 0 };

    private async Task StartChat(string preset, CancellationToken token)
    {
        // An opening or automatic play can provide the first turn without user input.
        if (preset.Length > 0)
        {
            var selected = new Workspace(Workspace.Root, seedDefaultPreset: false);
            selected.UsePreset(preset);
            if ((selected.ChatGreeting.Length > 0 || selected.CopilotEnabled) && selected.Mode != "ensemble")
            {
                await SelectConversation(preset, null, token);
                await GreetChat(token);
                return;
            }
        }
        await ShowHome(preset);
    }

    private async Task GreetChat(CancellationToken token)
    {
        var world = Workspace;
        string greeting;
        lock (world.RoomGate)
        {
            if (ensemble is not null || !world.RoomInfo.GetBoolean(GreetingPending) || !CanGreet ||
                (greeting = world.ChatGreeting).Length == 0) return;
        }
        var opening = greeting + "\n\nGenerate the opening for the user now. Keep the setup instructions private.";

        if (!sessions["chat"].HasHistory)
            await RunMessage("chat", opening, false, new(), token, inputRole: "system", hiddenInput: true);
        lock (world.RoomGate)
        {
            world.Chat.Remove(GreetingPending);
            world.Save();
            Volatile.Read(ref copilot)?.Wake();
        }
    }
}
