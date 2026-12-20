using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed record CardSelection(SkillURL Skill, string Id);
internal sealed record CardReceipt(bool Shown, string Id);

[Skill("OpenUI", "Display an authorized card or preview a draft.", SkillAccess.Private,
    "chat", "env", "preset", "copilot", "plugin", "temporary")]
internal interface IOpenUI
{
    [Action("Show a card by its exporting SkillURL and card ID using the current authorized state. Activate the exporting Skill first. Read its URL and card IDs with Skills.inspect.")]
    Task<CardReceipt> Show(CardSelection input, CancellationToken token);
}

public sealed partial class AgentSkill
{
    internal string? ResourceOwner { get; init; }
    internal sealed record StateView(Action RequireAccess, Func<CancellationToken, LibraryDb> Connect)
    {
        public AgentLibraryBridge.Resource Resource(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            RequireAccess();
            return new([], Authorize: writing =>
            {
                if (writing) throw new UnauthorizedAccessException("Plugin state is read-only.");
                RequireAccess();
            }, Connect: () => Connect(token));
        }

        // Only an explicit Asset download requires a serialized SQLite file.
        public PluginRuntime.AssetContent Download()
        {
            RequireAccess();
            return new("application/vnd.sqlite3", null, token =>
            {
                using var db = Connect(token);
                return PluginRuntime.ReadBytes(db.Image(), token);
            }, Authorize: RequireAccess);
        }
    }

    internal StateView? StateLibrary { get; init; }
    internal Func<PluginRuntime.AssetContent>? OpenStateLibrary => StateLibrary is { } view ? view.Download : null;
    internal Func<PluginRuntime.AssetContent>? OpenCatalog { get; init; }
    internal JsonArray? CardIds { get; init; }
    internal Func<string, CardReceipt>? ShowCard { get; init; }
    internal JsonObject? PreviewDefinition { get; init; }
    internal Func<JsonObject, CancellationToken, Task<JsonNode?>>? Preview { get; init; }
    private string ResourceUrl(string kind) => ReferencePrefix + ReferenceId(Name + "/" + ResourceOwner + "/" + ActionUrl + "/" + kind);

    internal sealed partial class Turn
    {
        internal Task<AgentLibraryBridge.Resource?> StateResource(string url, CancellationToken token)
        {
            var owner = CodeSkillIds.Select(id => catalog[id]).FirstOrDefault(skill =>
                skill.StateLibrary is not null && url == skill.ResourceUrl("state"));
            return Task.FromResult(owner?.StateLibrary?.Resource(token));
        }

        // Build a fresh surface from the capabilities actually offered for this turn.
        // The card renderer belongs to the exporting service, never to a model-provided URL.
        private void BindOpenUI(string streamInstructions)
        {
            var cards = catalog.Values.Where(s => IsActive(s.Name) && s.ShowCard is not null).ToArray();
            var developer = catalog.Values.SingleOrDefault(s => IsActive(s.Name) && s.Preview is not null);
            if (cards.Length == 0 && developer is null && streamInstructions.Length == 0) return;
            var actions = new Dictionary<string, SkillAction>(StringComparer.Ordinal);
            if (cards.Length != 0)
            {
                var show = OpenUISkill.MethodShow.Bind((input, ct) =>
                {
                    ct.ThrowIfCancellationRequested();
                    var owner = FindSkill(VisibleSkills, input.Skill.Value);
                    if (owner?.ShowCard is null || !IsActive(owner.Name))
                        throw new UnauthorizedAccessException("Activate the Skill that exports this card.");
                    return Task.FromResult(owner.ShowCard(input.Id));
                });
                actions.Add(show.Name, show);
            }
            if (developer is not null)
            {
                var definition = new JsonObject { ["type"] = "function", ["function"] = developer.PreviewDefinition!.DeepClone() };
                var returns = developer.PreviewDefinition.GetObject("returns");
                actions.Add("preview", new("preview", definition, new(Result: SkillResult.CardPreview), async (input, token) =>
                {
                    var result = await developer.Preview!(input, token);
                    ToolArguments.ValidateResult(result, returns);
                    return result;
                }));
            }
            var description = streamInstructions.Length == 0
                ? "Display authorized OpenUI cards or preview the active draft."
                : "Compose inline OpenUI surfaces and display authorized cards. Activate OpenUI before emitting streaming surfaces.";
            var hasActions = actions.Count != 0;
            catalog.Add("OpenUI", new("OpenUI", description,
                new JsonArray(actions.Values.Select(action => (JsonNode)action.Definition).ToArray()),
                (method, args, ct) => actions[method].Execute(args, ct), Required: hasActions, Instructions: streamInstructions)
            {
                PublicUrl = OpenUISkill.Contract.SkillUrl,
                ActionUrl = OpenUISkill.Contract.Service,
                OpenCatalog = developer?.OpenCatalog,
                Behavior = name => actions[name].Behavior
            });
            if (hasActions || streamInstructions.Length > 0 && OpenUiExplicitlyActivated)
                active.TryAdd("OpenUI", 0);
        }
    }
}
