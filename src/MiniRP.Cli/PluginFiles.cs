using System.Text.Json.Nodes;
using MiniRP.Protocol;
using Terminal.Gui.App;
using Terminal.Gui.Views;

namespace MiniRP.Cli;

internal sealed class PluginFiles(string root, TerminalLanguage language)
{
    internal async Task<JsonObject> Choose(IApplication app, JsonObject message, CancellationToken ct)
    {
        var selection = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Invoke(() =>
        {
            if (ct.IsCancellationRequested) return;
            try
            {
                using var dialog = new OpenDialog
                {
                    Title = language.Text("plugin_resource_request", message.GetString("name")),
                    OpenMode = OpenMode.File, MustExist = true, AllowsMultipleSelection = true,
                    ButtonAlignment = language.ButtonAlignment,
                };
                SetFileDialogLanguage(dialog.Style);
                app.Run(dialog);
                selection.TrySetResult(dialog.Canceled ? [] : dialog.MultiSelected.Take(20).ToArray());
            }
            catch (Exception error) { selection.TrySetException(error); }
        });
        var paths = await selection.Task.WaitAsync(ct);
        var directory = Path.Combine(root, "attachments");
        Directory.CreateDirectory(directory);
        var files = new JsonArray();
        long remaining = 16_000_000;
        foreach (var path in paths)
        {
            var mime = Mime(Path.GetExtension(path).ToLowerInvariant());
            var args = message.GetObject("arguments");
            var filters = args.GetArray("mimeTypes");
            if (message.GetString("picker") == "media" &&
                !(args.GetString("type") switch
                {
                    "image" => mime.StartsWith("image/", StringComparison.Ordinal),
                    "video" => mime.StartsWith("video/", StringComparison.Ordinal),
                    _ => mime.StartsWith("image/", StringComparison.Ordinal) || mime.StartsWith("video/", StringComparison.Ordinal)
                })) continue;
            if (filters.Count > 0 && !filters.Any(item => Matches(JsonValues.GetText(item), mime))) continue;
            await using var input = File.OpenRead(path);
            remaining -= input.Length;
            if (remaining < 0) throw new IOException(language.Text("attachment_too_large"));
            var id = JsonValues.NewId();
            await using var destination = File.Create(Path.Combine(directory, id));
            await input.CopyToAsync(destination, ct);
            files.AddNode(new JsonObject { ["id"] = id, ["mime"] = mime, ["name"] = Path.GetFileName(path) });
        }
        return new() { ["files"] = files };
    }

    private void SetFileDialogLanguage(FileDialogStyle style)
    {
        style.Culture = language.Culture;
        style.OkButtonText = language.Text("terminal_open");
        style.CancelButtonText = language.Text("cancel");
        style.PathCaption = language.Text("terminal_path");
        style.SearchCaption = language.Text("search_agent");
        style.FilenameColumnName = language.Text("terminal_filename");
        style.ModifiedColumnName = language.Text("terminal_modified");
        style.SizeColumnName = language.Text("terminal_size");
        style.TypeColumnName = language.Text("terminal_type");
        var missingPath = language.Text("terminal_missing_path");
        style.FileMustExistFeedback = missingPath;
        style.DirectoryMustExistFeedback = missingPath;
        style.FileOrDirectoryMustExistFeedback = missingPath;
    }

    private static bool Matches(string filter, string mime) => filter == mime || filter == "*/*" ||
        (filter.EndsWith("/*", StringComparison.Ordinal) && mime.StartsWith(filter[..^1], StringComparison.Ordinal));

    private static string Mime(string ext) => ext switch
    {
        ".jpg" or ".jpeg" => "image/jpeg", ".png" => "image/png", ".webp" => "image/webp",
        ".gif" => "image/gif", ".mp4" => "video/mp4", ".webm" => "video/webm", ".mov" => "video/quicktime",
        ".mp3" => "audio/mpeg", ".wav" => "audio/wav", ".pdf" => "application/pdf",
        ".txt" => "text/plain", ".md" => "text/markdown", ".json" => "application/json",
        _ => "application/octet-stream"
    };
}
