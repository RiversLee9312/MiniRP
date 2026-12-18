using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Core;

public sealed class BrowserAgent(HostPort port, Func<string, string?, AgentSession> openSession, Func<string>? prompt = null)
{
    public BrowserAgent(HostPort port, Func<string, AgentSession> openSession, Func<string>? prompt = null)
        : this(port, (job, _) => openSession(job), prompt) { }

    public Task<JsonObject> Fetch(string url, CancellationToken ct) => Fetch(url, ct, null);

    internal Task<JsonObject> Fetch(string url, CancellationToken ct, AgentAssets.ResearchScope? research)
    {
        return RunBrowser("Open and read the requested page. Use snapshot refs to reveal article text, dismiss nonessential overlays if necessary, and capture the complete page. Avoid unrelated navigation or account changes. Return full captured Markdown via api.BrowserFetchWorkflow.finishFetch, not a replacement summary. Note inaccessible or incomplete content honestly.\n" + prompt?.Invoke(),
            url, null, ct, research);
    }

    internal Task<JsonObject> Search(string searchUrl, int count, CancellationToken ct, AgentAssets.ResearchScope? research)
    {
        return RunBrowser("""
            Open the supplied search URL first, then use the browser tools to read and scroll the result page. Use api.Browser.capturePage and the session memory Library if the snapshot omits snippets or links.
            Dismiss nonessential overlays if needed. If access is blocked, a CAPTCHA appears, or the site requires a login, report failure so another engine can be tried.
            Stay on the search engine and gather only visible organic results. Exclude ads, related searches, and the engine's own navigation links.
            Preserve the displayed title, URL and snippet. Prefer the direct URL when visible, otherwise copy the search result link as shown. Do not invent results or visit destination pages.
            Submit in display order using api.BrowserSearchWorkflow.finishSearch. Submit an empty list if the search engine explicitly reports no results.
            """, $"Search URL: {searchUrl}\nRequested results: {count}", searchUrl, ct, research);
    }

    private sealed class BrowserJob(HostPort port, string id, AgentSession session, string? searchUrl)
        : IBrowser, IBrowserSearchWorkflow, IBrowserFetchWorkflow, IAsyncDisposable
    {
        private bool opened;
        private JsonObject? captured;
        internal JsonObject? Final { get; private set; }

        private void RequirePage()
        {
            if (searchUrl is not null && !opened) throw new InvalidOperationException("Open the search results page first.");
        }

        public Task<BrowserSnapshot> BrowserNavigate(BrowserAddress input, CancellationToken token)
        {
            var url = input.Url.Value;
            if (searchUrl is not null && (!opened || !Uri.TryCreate(url, UriKind.Absolute, out var target)
                || target.Scheme != "https" || target.Host != new Uri(searchUrl).Host)) url = searchUrl;
            SearchAgent.ValidateUrl(url);
            return Browse("browser_navigate", new() { ["url"] = WebUrl.Parse(url)!.ToJson() }, token, navigate: true);
        }

        public Task<BrowserSnapshot> BrowserSnapshot(BrowserEmpty input, CancellationToken token) =>
            Browse("browser_snapshot", new(), token);

        public Task<BrowserSnapshot> BrowserClick(BrowserElement input, CancellationToken token) =>
            Browse("browser_click", new() { ["ref"] = input.Ref }, token);

        public Task<BrowserSnapshot> BrowserType(BrowserText input, CancellationToken token) =>
            Browse("browser_type", new() { ["ref"] = input.Ref, ["text"] = input.Text, ["submit"] = input.Submit ?? false }, token);

        public Task<BrowserSnapshot> BrowserPressKey(BrowserKey input, CancellationToken token) =>
            Browse("browser_press_key", new() { ["key"] = input.Key }, token);

        public Task<BrowserSnapshot> BrowserScroll(BrowserDirection input, CancellationToken token) =>
            Browse("browser_scroll", new() { ["direction"] = input.Direction }, token);

        public Task<BrowserSnapshot> BrowserWait(BrowserDelay input, CancellationToken token) =>
            Browse("browser_wait", new() { ["seconds"] = input.Seconds ?? 1 }, token);

        // HostPort uses the existing desktop/Android browser protocol.
        private async Task<BrowserSnapshot> Browse(string operation, JsonObject args, CancellationToken token, bool navigate = false)
        {
            if (!navigate) RequirePage();
            var page = await port.Browser(id, operation, args, token);
            opened = true;
            var url = WebUrl.Read(page["url"]);
            return new(page.GetString("snapshot"), url is null ? null : new(url.Href), page["title"]?.GetValue<string>());
        }

        public async Task<CaptureReference> CapturePage(BrowserEmpty input, CancellationToken token)
        {
            RequirePage();
            var page = await port.Browser(id, "capture_page", new(), token);
            var markdown = page.GetString("content");
            if (markdown.Length == 0) throw new IOException("empty capture");
            var url = WebUrl.Read(page["url"]) ?? throw new IOException("The browser did not return a valid address.");
            var asset = session.ArchiveResult(markdown);
            var stored = session.Db.Write("page/markdown", markdown, internalWrite: true);
            captured = page;
            return new(page.GetString("title"), new(url.Href), "page/markdown", new(asset),
                stored.GetInt32("revision"), markdown.Length, markdown[..Math.Min(12000, markdown.Length)]);
        }

        public Task<SubmissionReceipt> FinishFetch(BrowserDocument input, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (captured is null) throw new InvalidOperationException("capturePage first");
            var document = (JsonObject)captured.DeepClone();
            var markdown = session.Db.Get(input.ContentKey ?? "page/markdown");
            if (string.IsNullOrWhiteSpace(markdown)) throw new InvalidOperationException("The Markdown entry is empty or missing.");
            document["content"] = markdown;
            document["summary"] = input.Summary ?? "";
            document["completeness"] = input.Complete == true && captured.GetArray("frame_errors").Count == 0 ? "complete" : "partial";
            Final = document;
            return Task.FromResult(new SubmissionReceipt(true));
        }

        public Task<SubmissionReceipt> FinishSearch(BrowserResults input, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            RequirePage();
            var results = new JsonArray();
            foreach (var item in input.Results)
            {
                var result = new JsonObject { ["url"] = SkillUrlValue.Write(item.Url.Value, "web"), ["title"] = item.Title };
                if (item.Snippet is not null) result["snippet"] = item.Snippet;
                results.AddNode(result);
            }
            Final = new() { ["results"] = results };
            return Task.FromResult(new SubmissionReceipt(true));
        }

        public Task<FailureReceipt> FailRequest(RequestFailure input, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Final = JsonValues.Error(input.Message);
            return Task.FromResult(new FailureReceipt(true));
        }

        public async ValueTask DisposeAsync()
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            try { await port.Browser(id, "browser_close", new(), cleanup.Token); }
            catch (Exception) { }
        }
    }

    internal async Task<JsonObject> RunTask(AgentSession session, string input, CancellationToken token)
    {
        await using var job = new BrowserJob(port, WorkspaceIds.New(), session, null);
        return await session.Run(session.Template.Instructions, input, BrowserSkill.Bind(job, "fetch", required: true), token);
    }

    private async Task<JsonObject> RunBrowser(string system, string input, string? searchUrl,
        CancellationToken ct, AgentAssets.ResearchScope? research)
    {
        var id = JsonValues.NewId();
        using var session = openSession(id, research?.Turn.Agent);
        await using var job = new BrowserJob(port, id, session, searchUrl);
        var instructions = AgentSession.TemplateSlot + "\n" + system;
        var turn = research?.Turn.ForBrowser(session);
        if (turn is not null)
            instructions += "\nUse the Browser skill for local navigation. Use the Research cache library to look up or update saved pages and results.";
        var skills = new List<AgentSkill>
        {
            BrowserSkill.Bind(job, "fetch", required: true),
            searchUrl is null ? BrowserFetchWorkflowSkill.Bind(job, "fetch", required: true)
                : BrowserSearchWorkflowSkill.Bind(job, "fetch", required: true)
        };
        if (research is not null) skills.Add(research.Turn.RepliesFrom(session));
        Task<JsonObject> Ask() => session.RunTurn(instructions, input, skills, ct, submitted: () => job.Final is not null);
        if (research is not null && turn is not null)
            await SearchAgent.InResearch(session, turn, research.Source, Ask);
        else
            await Ask();
        ct.ThrowIfCancellationRequested();
        var final = job.Final ?? throw new IOException("No browser result was submitted.");
        if (final.ContainsKey("error")) throw new IOException(final.GetString("error"));
        if (turn is not null) research!.Turn.RetainBrowser(turn);
        return final;
    }
}
