using System.Text.Json.Nodes;
using MiniRP.Protocol;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace MiniRP.Cli;

internal sealed partial class MainWindow
{
    private async void AttachToAgent(string role, string text, bool system = false, int? option = null)
    {
        var app = App;
        if (app is null || room.Preset.Length == 0) return;
        var target = room.CaptureAttachmentTarget(role);
        try
        {
            var result = await attachmentPicker.Choose(app, new() { ["name"] = role == "chat" ? language.Text("chat") : role == "env" ? "EnvAgent" : "PresetAgent", ["picker"] = "file" }, lifetime.Token);
            var files = result.GetArray("files");
            if (files.Count == 0) return;
            app.Invoke(() =>
            {
                if (lifetime.IsCancellationRequested) return;
                var pane = GetAgentPane(role);
                if (target != room.CaptureAttachmentTarget(role))
                {
                    pane.Notice(language.Text("terminal_chat_changed"));
                    return;
                }
                try
                {
                    if (option is int selected) SendQuestionAnswer("", selected, files);
                    else Send(role, text.Length == 0 && role == "preset" && !system ? language.Text("terminal_import_preset_files") : text, files, system);
                }
                catch (InvalidOperationException error) { pane.Notice(ErrorMessage(error)); }
            });
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) { app.Invoke(() => GetAgentPane(role).Notice(ErrorMessage(error))); }
    }

    private async void DownloadAsset(string role, string block, string url)
    {
        var request = new JsonObject { ["op"] = "display_asset_open", ["preset"] = room.Preset,
            ["room"] = role == "preset" ? "" : room.Chat, ["conversation"] = role == "chat" ? room.Scene : "",
            ["block"] = block, ["url"] = url };
        var handle = "";
        try
        {
            var info = await requests.OpenAsset(request);
            handle = info.GetString("handle");
            if (App is not { } app) return;
            var ready = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            app.Invoke(() => ready.TrySetResult(ChooseAssetPath(info.GetString("name"))));
            var path = await ready.Task.WaitAsync(lifetime.Token);
            if (path.Length == 0) return;
            var destination = Path.GetFullPath(path);
            var partial = destination + "." + JsonValues.NewId() + ".part";
            try
            {
                await using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true))
                    await requests.CopyAsset(handle, output);
                File.Move(partial, destination);
                App?.Invoke(() => main.Notice(language.LabelValue(language.Text("saved"), destination)));
            }
            finally { File.Delete(partial); }
        }
        catch (Exception error) when (!lifetime.IsCancellationRequested)
        {
            App?.Invoke(() => main.Notice(ErrorMessage(error)));
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally
        {
            requests.CloseAsset(handle);
        }
    }

    private string ChooseAssetPath(string name)
    {
        var safe = new string(name.Where(c => !char.IsControl(c) && !"<>:\"/\\|?*".Contains(c)).Take(180).ToArray()).Trim(' ', '.');
        using var dialog = new Dialog { Title = language.Text("save"), Width = Dim.Percent(65), Height = 7,
            ButtonAlignment = language.ButtonAlignment };
        var field = new TextField { Text = safe.Length == 0 ? "asset" : safe, X = 1, Y = 1, Width = Dim.Fill(1) };
        var save = new Button { Text = language.Text("save") };
        var cancel = new Button { Text = language.Text("cancel") };
        var selected = "";
        save.Accepted += (_, _) =>
        {
            selected = field.Text.Trim();
            App!.RequestStop();
        };
        cancel.Accepted += (_, _) => App!.RequestStop();
        dialog.Add(field);
        dialog.AddButton(cancel);
        dialog.AddButton(save);
        App!.Run(dialog);
        return selected;
    }
}
