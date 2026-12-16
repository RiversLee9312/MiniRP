namespace MiniRP.Core;

internal sealed record SearchSelection(string[]? Refs);
internal sealed record PageSelection(string? Ref);
internal sealed record SubmissionReceipt(bool Submitted);
internal sealed record RequestFailure(string Message);
internal sealed record SearchFailure(string Error, string Code);

[Skill("SearchWorkflow", "Submit the selected research or report a failed request.", SkillAccess.Private, "search")]
internal interface ISearchWorkflow
{
    [Action("Submit selected or supplied result refs for the current search request. Returns submitted and ends the request. Call last. An empty refs list is allowed when no results are suitable.", SessionState = true, Terminal = true)]
    Task<SubmissionReceipt> SubmitSearchResults(SearchSelection input, CancellationToken token);

    [Action("Submit the page ref matching the requested URL. Returns submitted and ends the request. Call last; an unrelated or unknown ref is rejected.", SessionState = true, Terminal = true)]
    Task<SubmissionReceipt> SubmitPage(PageSelection input, CancellationToken token);

    [Action("End the current research request with a truthful message. Returns error and code. Previously committed research remains available. Call last.", SessionState = true, Terminal = true)]
    Task<SearchFailure> FailRequest(RequestFailure input, CancellationToken token);
}
