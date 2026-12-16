namespace MiniRP.Core;

// Only trusted registration code sets these values. A manifest, tool definition
// or returned JSON object cannot opt into scheduling or a room side effect.
internal enum SkillResult { Native, Contract, Structured, Command, Shell, Verification, CardPreview }

internal readonly record struct SkillBehavior(
    RoomPacing.Effect Effect = RoomPacing.Effect.None,
    bool Terminal = false,
    bool Communication = false,
    bool Attachments = false,
    bool SessionState = false,
    bool SkipPacing = false,
    bool CacheWithinBatch = false,
    SkillResult Result = SkillResult.Native)
{
    internal static SkillBehavior Data => new(Result: SkillResult.Contract);
}
