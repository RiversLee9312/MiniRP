using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MiniRP.Protocol;
using Terminal.Gui.Input;
using Terminal.Gui.Editor;
using Terminal.Gui.Text;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace MiniRP.Cli;

/// <summary>One transcript renderer for all roles. Disclosure controls are independent of the /cot default.</summary>
internal sealed class TracePane : View
{
    private readonly List<JsonObject> blocks = [];
    private readonly Dictionary<string, bool> expanded = new(StringComparer.Ordinal);
    private Dictionary<int, string> headers = [];
    private Dictionary<int, (string Block, string Url)> links = [];
    private static readonly Regex AssetLink = new(@"\[([^\]\r\n]+)\]\((minirp://assets/[a-z0-9._]+/[A-Za-z0-9_.-]+)\)", RegexOptions.NonBacktracking);
    private readonly Editor transcript = new() { ReadOnly = true, WordWrap = false, Width = Dim.Fill(), Height = Dim.Fill() };
    private readonly Editor composer = new() { WordWrap = true, Width = Dim.Fill(), Height = 2 };
    private int lastLines;
    private int composerHeight = 2;
    private int renderWidth;
    private int loadVersion;
    private bool rendering;
    private bool disposed;
    private bool dirty;
    private readonly TerminalLanguage language;

    public event Action<string>? Submitted;
    public event Action<string, string>? Download;
    public bool DefaultExpanded
    {
        get; set;
    }
    public string Role
    {
        get;
    }

    public TracePane(string role, TerminalLanguage language)
    {
        Role = role;
        this.language = language;
        CanFocus = true;
        Width = Dim.Fill();
        Height = Dim.Fill();
        composer.Y = Pos.AnchorEnd(2);
        transcript.Height = Dim.Fill(3);
        composer.ViewportSettings = ViewportSettingsFlags.HasScrollBars;
        transcript.ViewportSettings = ViewportSettingsFlags.HasScrollBars;
        Add(transcript, composer);
        if (role != "chat")
        {
            Add(new Label { Text = role == "env" ? "EnvAgent" : "PresetAgent", X = 0, Y = 0 });
            transcript.Y = 1;
        }
        composer.ContentChanged += (_, _) => ResizeComposer();
        composer.KeyBindings.Add(Key.Enter.WithAlt, Command.NewLine);
        composer.KeyDown += (_, key) =>
        {
            if (key == Key.Enter)
            {
                key.Handled = true;
                var text = composer.Text.Trim();
                if (text.Length > 0)
                {
                    composer.Text = "";
                    Submitted?.Invoke(text);
                }
            }
        };
        transcript.MouseEvent += (_, mouse) =>
        {
            if (mouse.Flags.HasFlag(MouseFlags.LeftButtonClicked))
            {
                if (mouse.Position is { } position)
                {
                    Activate(position.Y + transcript.Viewport.Y);
                }
            }
        };
        transcript.KeyDown += (_, key) =>
        {
            if (key == Key.Enter)
            {
                Activate((transcript.Document!.GetLineByOffset(transcript.CaretOffset).LineNumber - 1));
                key.Handled = true;
            }
        };
        SubViewsLaidOut += (_, _) =>
        {
            ResizeComposer();
            if (renderWidth != Math.Max(10, Viewport.Width - 2)) dirty = true;
            Flush();
        };
    }

    public void LanguageChanged()
    {
        loadVersion++;
        dirty = true;
        Flush();
    }

    public void FocusInput() => composer.SetFocus();

    public void Load(IEnumerable<JsonObject> history)
    {
        loadVersion++;
        blocks.Clear();
        expanded.Clear();
        blocks.AddRange(history);
        headers.Clear();
        links.Clear();
        transcript.Text = "";
        lastLines = 0;
        dirty = true;
    }

    public void Flush()
    {
        if (!dirty || rendering || disposed || App is not { } app) return;
        dirty = false;
        rendering = true;
        var width = renderWidth = Math.Max(10, Viewport.Width - 2);
        var version = loadVersion;
        var history = blocks.ToArray();
        var disclosure = new Dictionary<string, bool>(expanded, StringComparer.Ordinal);
        var defaultExpanded = DefaultExpanded;
        var thoughts = language.Text("reasoning");
        var compaction = language.Text("compaction_threshold");
        _ = Task.Run(() =>
        {
            var display = BuildRows(history, width, disclosure, defaultExpanded, thoughts, compaction);
            app.Invoke(() =>
            {
                rendering = false;
                if (disposed) return;
                if (version == loadVersion)
                {
                    var follow = transcript.Document!.GetLineByOffset(transcript.CaretOffset).LineNumber - 1 >= lastLines - 4;
                    headers = display.Headers;
                    links = display.Links;
                    transcript.Text = display.Text;
                    lastLines = display.Lines;
                    if (follow) transcript.CaretOffset = display.Text.Length;
                }
                Flush();
            });
        });
    }

    public void Receive(JsonObject item)
    {
        var kind = item.GetString("kind");
        if (kind == "user")
        {
            var id = item.GetString("block", JsonValues.NewId());
            var block = new JsonObject
            {
                ["id"] = id,
                ["kind"] = "user",
                ["agent"] = item.GetString("agent"),
                ["speaker"] = item.GetString("speaker"),
                ["content"] = item.GetString("text")
            };
            var index = blocks.FindIndex(existing => existing.GetString("id") == id);
            if (index < 0) blocks.Add(block);
            else blocks[index] = block;
        }
        else if (kind == "ensemble_assistant")
        {
            blocks.Add((JsonObject)item.GetObject("item").DeepClone());
        }
        else if (kind == "turn_end" && item["asset_links"] is JsonObject published)
        {
            var index = blocks.FindLastIndex(block => block.GetString("id") == item.GetString("block"));
            if (index >= 0)
            {
                var block = (JsonObject)blocks[index].DeepClone();
                block["asset_links"] = published.DeepClone();
                blocks[index] = block;
            }
        }
        else if (kind is "delta" or "tool_start" or "tool_end" or "tool_trace_update" or "context_trace")
        {
            var id = item.GetString("block");
            var index = blocks.FindLastIndex(block => block.GetString("id") == id);
            JsonObject block;
            if (index < 0)
            {
                if (kind == "tool_trace_update") return;
                block = new()
                {
                    ["id"] = id,
                    ["agent"] = item.GetString("agent")
                };
            }
            else block = (JsonObject)blocks[index].DeepClone();
            if (kind == "delta")
            {
                var type = item.GetString("type");
                block[type] = block.GetString(type) + item.GetString("text");
            }
            else if (kind == "context_trace")
            {
                block["compaction"] = true;
                block["result"] = item.GetString("text");
            }
            else if (kind is "tool_start" or "tool_end")
            {
                block["tool"] = item.GetString("name");
                block[kind == "tool_start" ? "arguments" : "result"] = kind == "tool_start" ? item.GetString("arguments") : item.GetString("text");
            }
            if (kind is "tool_start" or "tool_end" or "tool_trace_update")
            {
                if (item.TryGetPropertyValue("tool_title", out var tool)) block["tool_title"] = JsonValues.Clone(tool);
                if (item.TryGetPropertyValue("skill_title", out var skill)) block["skill_title"] = JsonValues.Clone(skill);
            }
            if (index < 0) blocks.Add(block);
            else blocks[index] = block;
        }
        dirty = true;
    }

    public void Notice(string text)
    {
        blocks.Add(new()
        {
            ["content"] = text
        });
        dirty = true;
        Flush();
    }

    private void Activate(int row)
    {
        if (headers.TryGetValue(row, out var key))
        {
            expanded[key] = !expanded.GetValueOrDefault(key, DefaultExpanded && key.EndsWith(":reasoning", StringComparison.Ordinal));
            dirty = true;
            Flush();
        }
        else if (links.TryGetValue(row, out var link)) Download?.Invoke(link.Block, link.Url);
    }

    private sealed record Display(string Text, int Lines, Dictionary<int, string> Headers,
        Dictionary<int, (string Block, string Url)> Links);

    private static Display BuildRows(JsonObject[] blocks, int width, Dictionary<string, bool> expanded,
        bool defaultExpanded, string thoughts, string compaction)
    {
        var rows = new List<string>();
        var headers = new Dictionary<int, string>();
        var links = new Dictionary<int, (string Block, string Url)>();
        foreach (var block in blocks)
        {
            var attribution = block.GetString("speaker") is { Length: > 0 } speaker ? speaker + ": " : "";
            if (block.GetString("kind") == "user")
            {
                rows.AddRange(Wrap("› " + attribution + block.GetString("content"), width));
            }
            else
            {
                Fold(block, "reasoning", thoughts, block.GetString("reasoning"));
                if (block.GetBoolean("compaction") || block.GetString("tool") == "compact_context")
                    Fold(block, "compaction", compaction, block.GetString("result"));
                else
                {
                    var label = block.GetString("tool_title").Trim();
                    if (label.Length == 0) label = block.GetString("tool");
                    var skill = block.GetString("skill_title").Trim();
                    if (skill.Length > 0 && skill != label) label += " · " + skill;
                    Fold(block, "tool", label, block.GetString("arguments") + "\n" + block.GetString("result"));
                }
                if (block.GetString("content").Length > 0)
                {
                    var published = block.GetObject("asset_links");
                    var downloads = new Dictionary<string, string>(StringComparer.Ordinal);
                    var markdown = AssetLink.Replace(block.GetString("content"), match =>
                    {
                        var url = match.Groups[2].Value;
                        if (!published.ContainsKey(url)) return match.Value;
                        var label = match.Groups[1].Value;
                        downloads.TryAdd(url, label);
                        return label;
                    });
                    rows.AddRange(Wrap(attribution + markdown, width));
                    foreach (var (url, label) in downloads)
                        foreach (var row in Wrap("↓ " + label, width))
                        {
                            links[rows.Count] = (block.GetString("id"), url);
                            rows.Add(row);
                        }
                }
            }
            rows.Add("");
        }
        return new(string.Join('\n', rows), rows.Count, headers, links);

        void Fold(JsonObject block, string type, string label, string text)
        {
            if (block.GetString(type).Length == 0)
            {
                return;
            }
            var key = block.GetString("id") + ":" + type;
            var open = expanded.GetValueOrDefault(key, type == "reasoning" && defaultExpanded);
            headers[rows.Count] = key;
            rows.Add((open ? "⌄ " : "› ") + label + " · " + block.GetString("agent"));
            if (open)
            {
                rows.AddRange(Wrap(text, width));
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        disposed = true;
        base.Dispose(disposing);
    }

    private void ResizeComposer()
    {
        var lines = Wrap(composer.Text + " ", Math.Max(10, composer.Viewport.Width)).Count();
        var height = Math.Clamp(lines + 1, 2, 8);
        if (height == composerHeight)
        {
            return;
        }
        composerHeight = height;
        composer.Height = height;
        composer.Y = Pos.AnchorEnd(height);
        transcript.Height = Dim.Fill(height + 1);
    }

    private static IEnumerable<string> Wrap(string text, int width)
    {
        foreach (var line in text.Replace("\r", "", StringComparison.Ordinal).Split('\n'))
        {
            var current = new StringBuilder();
            var columns = 0;
            var textElements = StringInfo.GetTextElementEnumerator(line);
            while (textElements.MoveNext())
            {
                var element = textElements.GetTextElement();
                var size = element.GetColumns(ignoreLessThanZero: true);
                if (columns + size > width && current.Length > 0)
                {
                    yield return current.ToString();
                    current.Clear();
                    columns = 0;
                }
                current.Append(element);
                columns += size;
            }
            yield return current.ToString();
        }
    }
}
