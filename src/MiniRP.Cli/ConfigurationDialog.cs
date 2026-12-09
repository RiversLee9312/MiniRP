using System.Drawing;
using System.Text.Json.Nodes;
using MiniRP.Protocol;
using Terminal.Gui.Text;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace MiniRP.Cli;

internal enum ConfigurationSection { Providers, Models, Research }

internal sealed class ConfigurationDialog : Dialog
{
    public bool Saved { get; private set; }

    private sealed record Field(string Key, string Label, string Detail = "", string Group = "");

    private static readonly Field[] Providers =
    [
        new("MINIRP_PROVIDER_PROTOCOL", "protocol", "openai / responses / anthropic / gemini / ollama"),
        new("DEEPSEEK_BASE_URL", "base_url"),
        new("DEEPSEEK_API_KEY", "api_key")
    ];

    private static readonly Field[] Models =
    [
        new("DEEPSEEK_MODEL", "model_id"),
        new("DEEPSEEK_THINKING", "thinking", "enabled / disabled"),
        new("DEEPSEEK_REASONING_EFFORT", "thinking_effort"),
        new("DEEPSEEK_CONTEXT_WINDOW", "context_size", "tokens"),
        new("DEEPSEEK_MAX_OUTPUT_TOKENS", "max_output", "tokens"),
        new("DEEPSEEK_COMPACT_AT_PERCENT", "compaction_threshold", "%"),
        new("DEEPSEEK_BACKGROUND_COMPACTION", "background_compaction", "enabled / disabled"),
        new("DEEPSEEK_BACKGROUND_COMPACT_AT_PERCENT", "background_compaction_threshold"),
        new("DEEPSEEK_COMPACT_AT", "compaction_threshold", "tokens"),
        new("MINIRP_DESCRIBE_IMAGES", "terminal_describe_images", "yes / no"),
        new("MINIRP_DESCRIBE_AUDIO", "terminal_describe_audio", "yes / no"),
        new("MINIRP_IMAGE_DESCRIPTION_MODEL", "image_description_model"),
        new("MINIRP_IMAGE_DESCRIPTION_PROTOCOL", "protocol", Group: "image_description_model"),
        new("MINIRP_IMAGE_DESCRIPTION_URL", "base_url", Group: "image_description_model"),
        new("MINIRP_IMAGE_DESCRIPTION_KEY", "api_key", Group: "image_description_model"),
        new("MINIRP_AUDIO_DESCRIPTION_MODEL", "audio_description_model"),
        new("MINIRP_AUDIO_DESCRIPTION_PROTOCOL", "protocol", Group: "audio_description_model"),
        new("MINIRP_AUDIO_DESCRIPTION_URL", "base_url", Group: "audio_description_model"),
        new("MINIRP_AUDIO_DESCRIPTION_KEY", "api_key", Group: "audio_description_model")
    ];

    private static readonly Field[] Research =
    [
        new("MINIRP_SEARCH_PROVIDER", "research_search_provider", "deepseek / tavily / exa / brave"),
        new("MINIRP_FETCH_PROVIDER", "research_fetch_provider", "deepseek / tavily / exa"),
        new("MINIRP_SEARCH_API_KEY", "api_key", "DeepSeek"),
        new("MINIRP_TAVILY_API_KEY", "api_key", "Tavily"),
        new("MINIRP_EXA_API_KEY", "api_key", "Exa"),
        new("MINIRP_BRAVE_SEARCH_API_KEY", "api_key", "Brave Search")
    ];

    public ConfigurationDialog(string title, ConfigurationSection section, EnvironmentSettings settings, TerminalLanguage language,
        Action<Action<JsonObject>>? chooseTemplate = null)
    {
        Title = title;
        ButtonAlignment = language.ButtonAlignment;
        Width = Dim.Percent(85);
        Height = Dim.Percent(90);
        var form = new View { CanFocus = true, Width = Dim.Fill(), Height = Dim.Fill(2), ViewportSettings = ViewportSettingsFlags.HasScrollBars };
        var fields = new Dictionary<string, TextField>(StringComparer.Ordinal);
        var row = 0;
        JsonObject? selectedTemplate = null;
        if (section == ConfigurationSection.Providers && chooseTemplate is not null)
        {
            var template = new Button { Text = language.Text("providers"), X = 1, Y = row++ };
            template.Accepted += (_, _) => chooseTemplate(ApplyTemplate);
            form.Add(template);
        }
        var definitions = section switch
        {
            ConfigurationSection.Providers => Providers,
            ConfigurationSection.Models => Models,
            _ => Research,
        };
        var contentWidth = 50;
        foreach (var definition in definitions)
        {
            var key = definition.Key;
            var label = language.LabelValue(language.Text(definition.Label), definition.Detail);
            if (definition.Group.Length > 0)
                label = language.LabelValue(language.Text(definition.Group), label);
            contentWidth = Math.Max(contentWidth, label.GetColumns(ignoreLessThanZero: true) + 2);
            form.Add(new Label { Text = label, X = 1, Y = row++, Width = Dim.Fill(1), TextAlignment = language.TextAlignment });
            var field = new TextField { Value = settings[key], X = 1, Y = row++, Width = Dim.Fill(2), Secret = key.EndsWith("KEY", StringComparison.Ordinal) };
            fields[key] = field;
            form.Add(field);
        }
        form.SetContentSize(new Size(contentWidth, row));
        Add(form);
        var cancel = new Button { Text = language.Text("cancel") };
        cancel.Accepted += (_, _) => App!.RequestStop();
        var confirm = new Button { Text = language.Text("save") };
        confirm.Accepted += (_, _) =>
        {
            foreach (var field in fields)
            {
                settings[field.Key] = field.Value.Value ?? "";
            }
            if (selectedTemplate is not null &&
                StringComparer.Ordinal.Equals(settings["DEEPSEEK_BASE_URL"].TrimEnd('/'), selectedTemplate.GetString("url").TrimEnd('/')))
            {
                settings["DEEPSEEK_MODEL"] = selectedTemplate.GetString("model");
                settings["DEEPSEEK_THINKING"] = "";
                settings["DEEPSEEK_REASONING_EFFORT"] = "";
            }
            Saved = true;
            App!.RequestStop();
        };
        AddButton(cancel);
        AddButton(confirm);

        void ApplyTemplate(JsonObject template)
        {
            selectedTemplate = template;
            var url = template.GetString("url");
            var protocol = template.GetString("protocol");
            if (!StringComparer.Ordinal.Equals(fields["DEEPSEEK_BASE_URL"].Value?.TrimEnd('/'), url))
                fields["DEEPSEEK_API_KEY"].Value = "";
            fields["MINIRP_PROVIDER_PROTOCOL"].Value = protocol;
            fields["DEEPSEEK_BASE_URL"].Value = url;
        }
    }
}
