using System.Text.Json.Nodes;

namespace MiniRP.Core;

/// <summary>Search candidates are local to a turn. Library commits survive model failure.</summary>
internal sealed partial class SearchTurn : ISearchWorkflow
{
    private readonly Workspace workspace;
    private readonly AgentSession session;
    private readonly PresetResearch? shared;
    private JsonObject initial;
    private readonly bool persist;
    private static readonly string[] CacheSections = [ResearchAssets.Index, "pages", "search_cache"];
    private readonly Dictionary<string, string> documents = new(StringComparer.Ordinal);
    private List<string> selected = [];
    private string? selectedPage;

    public string Mode
    {
        get;
    }
    public string Target
    {
        get;
    }
    public JsonObject State
    {
        get;
    }
    public JsonNode? Answer
    {
        get; private set;
    }
    public bool Failed => Answer is JsonObject result && result.ContainsKey("error");
    public ResearchAssets Assets { get; }
    internal string Agent => session.Name;
    internal AgentSkill RepliesFrom(AgentSession child) => session.RepliesFrom(child);
    public bool Changed => Assets.Changed || changed;
    private bool changed;

    public SearchTurn(string mode, string target, Workspace workspace, AgentSession session, JsonObject? initialState = null,
        PresetResearch? shared = null, bool persist = true)
    {
        this.persist = persist;
        Mode = mode;
        Target = target;
        this.workspace = workspace;
        initial = (JsonObject)(initialState ?? workspace.State).DeepClone();
        State = (JsonObject)initial.DeepClone();
        this.session = session;
        this.shared = shared;
        foreach (var key in new[] { "pages", "search_cache" })
        {
            if (State[key] is not JsonObject)
            {
                State[key] = new JsonObject();
            }
        }
        Assets = new(workspace, State, shared);
        Assets.Migrate();
    }

    internal void Commit(Workspace workspace)
    {
        lock (workspace.RoomGate)
        {
            var current = (JsonObject)workspace.State.DeepClone();
            MergeInto(current);
            workspace.Commit(current);
        }
    }

    internal void MergeInto(JsonObject current, PresetResearch? destination = null)
    {
        foreach (var section in CacheSections)
        {
            var before = initial.GetObject(section);
            foreach (var (key, value) in State.GetObject(section))
            {
                if (value is null || JsonNode.DeepEquals(before[key], value)) continue;
                if (current[section] is not JsonObject) current[section] = new JsonObject();
                current[section]![key] = value.DeepClone();
                destination?.Set(section, key, value);
            }
        }
    }

    internal SearchTurn ForBrowser(AgentSession browser) => new("browser", "", workspace, browser, shared?.Read() ?? State, persist: false);

    internal void RetainBrowser(SearchTurn browser)
    {
        if (!browser.Changed) return;
        browser.MergeInto(State, shared);
        changed = true;
    }

    public JsonObject Register(JsonObject document, bool page)
    {
        var stored = (JsonObject)document.DeepClone();
        if (page) WebPageMarkdown.Normalize(stored, Target);
        return Register(Assets.Draft(stored, page));
    }

    private JsonObject Register(string url, int contentLimit = 12000)
        => Preview(Reference(url), contentLimit);

    internal string Reference(string url)
    {
        var reference = JsonValues.NewId();
        documents[reference] = url;
        session.Assets?.GrantResearch(url);
        return reference;
    }

    private string Address(string reference) => documents.TryGetValue(reference, out var url)
        ? url
        : throw new ArgumentException("Unknown ref. Recall previous results again for this turn.");

    private JsonObject Get(string reference) => Assets.DocumentAt(Address(reference));

    private JsonObject Preview(string reference, int contentLimit = 12000)
    {
        var preview = PreviewDocument(Get(reference), contentLimit);
        preview["ref"] = reference;
        return preview;
    }

    internal static JsonObject PreviewDocument(JsonObject document, int contentLimit)
    {
        var preview = new JsonObject();
        foreach (var key in new[] { "asset_url", "url", "resolved_url", "title", "snippet", "date", "source", "credibility", "completeness", "content" })
        {
            if (document[key] is not JsonValue value || !value.TryGetValue<string>(out var text)) continue;
            var limit = key == "content" ? contentLimit : key is "url" or "asset_url" or "resolved_url" ? text.Length : 1024;
            if (text.Length > limit && char.IsHighSurrogate(text[limit - 1])) limit--;
            preview[key] = text[..Math.Min(limit, text.Length)];
            if (key == "content" && text.Length > limit) preview["total_chars"] = text.Length;
        }
        return preview;
    }

    internal JsonNode? HistoryAnswer() => Answer is not JsonObject answer || answer.ContainsKey("error") ? Answer :
        answer["results"] is JsonArray results
            ? new JsonObject { ["query"] = answer.GetString("query"),
                ["results"] = new JsonArray(results.OfType<JsonObject>().Select(result => (JsonNode?)PluginRuntime.PublicResult(PreviewDocument(result, 512))).ToArray()) }
            : PluginRuntime.PublicResult(PreviewDocument(answer, 512));

    public Task<SearchFailure> FailRequest(RequestFailure input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var failure = JsonValues.Error(input.Message);
        Answer = failure;
        return Task.FromResult(new SearchFailure(input.Message, failure.GetString("code")));
    }

    internal JsonNode? Cached(JsonObject arguments)
    {
        var state = shared?.Read() ?? State;
        if (arguments.GetString("url") is { Length: > 0 } url)
        {
            var asset = ResearchAssets.CachedReference(ResearchAssets.PageIndex(state)[url]);
            return Assets.Contains(asset) ? Register(asset) : null;
        }
        if (state.GetObject("search_cache")[arguments.GetString("query")] is not JsonArray matches) return null;
        return new JsonObject { ["results"] = new JsonArray(matches.Select(ResearchAssets.CachedReference)
            .Where(Assets.Contains).Select(asset => (JsonNode?)Register(asset)).ToArray()) };
    }

    internal JsonObject RetainCache(JsonObject args)
    {
        var key = args.GetString("key");
        var urls = args.GetArray("urls");
        if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("A cache key is required.");
        if (args.GetBoolean("page"))
        {
            SearchAgent.ValidateUrl(key);
            var address = AssetUrlValue.Read(urls.Single());
            var document = Assets.DocumentAt(address);
            if (document.GetString("content").Length == 0) throw new ArgumentException("A cached page needs content.");
            var retained = AssetUrlValue.Write(Assets.Retain(document, page: true));
            shared?.Set("pages", key, retained);
            State.GetObject("pages")[key] = retained;
        }
        else
        {
            var stored = new JsonArray();
            foreach (var address in urls.Select(AssetUrlValue.Read))
                stored.AddNode(AssetUrlValue.Write(Assets.Retain(Assets.DocumentAt(address), page: false)));
            shared?.Set("search_cache", key, stored);
            State.GetObject("search_cache")[key] = stored;
        }
        changed = true;
        return new() { ["cached"] = true };
    }

    private JsonArray SelectedUrls(IEnumerable<string> references)
    {
        var results = new JsonArray();
        foreach (var reference in references)
        {
            results.AddNode(AssetUrlValue.Write(Address(reference)));
        }
        return results;
    }

    public Task<SubmissionReceipt> SubmitSearchResults(SearchSelection input, CancellationToken ct)
    {
        if (Mode != "search")
        {
            throw new ArgumentException("A page request needs submitPage.");
        }
        var urls = SelectedUrls(input.Refs ?? (IEnumerable<string>)selected);
        var query = Target;
        if (string.IsNullOrWhiteSpace(query))
        {
            throw new ArgumentException("A search query is required.");
        }
        ct.ThrowIfCancellationRequested();
        RetainCache(new() { ["key"] = query, ["urls"] = urls });
        var results = new JsonArray(urls.Select(value => (JsonNode?)Assets.DocumentAt(AssetUrlValue.Read(value))).ToArray());
        Answer = new JsonObject { ["query"] = query, ["results"] = results };
        return Task.FromResult(new SubmissionReceipt(true));
    }

    public Task<SubmissionReceipt> SubmitPage(PageSelection input, CancellationToken ct)
    {
        if (Mode != "page")
        {
            throw new ArgumentException("A search request needs submitSearchResults.");
        }
        var document = Get(input.Ref ?? selectedPage ?? "");
        var url = Target;
        SearchAgent.ValidateUrl(url);
        if (document.GetString("url").TrimEnd('/') != url.TrimEnd('/') || document.GetString("content").Length == 0)
        {
            throw new ArgumentException("The submitted page must match the requested URL and contain text.");
        }
        ct.ThrowIfCancellationRequested();
        RetainCache(new() { ["page"] = true, ["key"] = url, ["urls"] = new JsonArray(AssetUrlValue.Write(document.GetString("asset_url"))) });
        Answer = document.DeepClone();
        return Task.FromResult(new SubmissionReceipt(true));
    }
}
