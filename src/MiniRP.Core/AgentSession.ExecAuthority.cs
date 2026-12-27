using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class AgentSession
{
    /// <summary>
    /// Rebuilds the current role/scope/resource catalog from the host session.
    /// Detached exec calls use this instead of trusting the accepting turn's
    /// frozen AgentSkill.Turn after activation, scope, role or plugin changes.
    /// </summary>
    internal AgentSkill.Turn CurrentAuthorizedExecTurn(AgentRun run, bool allowActivation = true)
    {
        var provider = model.SelectedProvider;
        var locale = bindings.Locale();
        IEnumerable<AgentSkill> Skills()
        {
            // Turn-injected transient skills (for example a per-turn preset
            // editor backed by a disposed container) are never re-granted from
            // the old authorization snapshot. Only host-reconstructible current
            // role/plugin/session skills are enumerated for background calls.
            yield return run.Communications();
            yield return run.Outbox();
            if (profile.Memory) yield return SessionLibrary(false);
            foreach (var extra in bindings.Skills(provider, _ => { }, locale, null)) yield return extra;
        }
        var active = ActiveRun?.CurrentSkills?.SavedActivations.ToArray()
            ?? instructionState.GetArray("active").Select(item => JsonValues.GetText(item)).ToArray();
        return new AgentSkill.Turn(Skills(), active, locale,
            allowActivation: allowActivation,
            openUiInstructions: profile.InteractiveUi ? bindings.OpenUi() : "");
    }
}
