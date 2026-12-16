namespace MiniRP.Core;

internal sealed record SearchSelection(string[]? Refs);
internal sealed record PageSelection(string? Ref);
internal sealed record SubmissionReceipt(bool Submitted);
internal sealed record RequestFailure(string Message);
internal sealed record SearchFailure(string Error, string Code);

[Skill("SearchWorkflow", "Submit the selected research or report a failed request.", SkillAccess.Private, "search")]
internal interface ISearchWorkflow
{
    [Action("Submit selected or supplied refs. Ends the request and must be last. An empty list is allowed.", SessionState = true, Terminal = true)]
    Task<SubmissionReceipt> SubmitSearchResults(SearchSelection input, CancellationToken token);

    [Action("Submit the page matching the requested URL. Ends the request and must be last.", SessionState = true, Terminal = true)]
    Task<SubmissionReceipt> SubmitPage(PageSelection input, CancellationToken token);

    [Action("End this request. Previously committed research stays available.", SessionState = true, Terminal = true)]
    Task<SearchFailure> FailRequest(RequestFailure input, CancellationToken token);
}
