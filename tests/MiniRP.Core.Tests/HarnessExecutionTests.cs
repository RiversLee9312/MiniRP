namespace MiniRP.Core.Tests;

[TestClass]
public sealed class HarnessExecutionTests
{
    [TestMethod]
    public async Task CapturedContextsCannotReuseExpiredOrCancelledExecutions()
    {
        var parent = HarnessExecution.Agent("owner", "chat");
        using var parentScope = parent.Enter();
        using var cancellation = new CancellationTokenSource();
        var child = HarnessExecution.Agent("child", "temporary");
        Task<HarnessExecution?> late;
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (child.Enter(cancellation.Token))
        {
            Assert.AreSame(child, await AgentRunService.Execute(() => Task.FromResult(HarnessExecution.Current)));
            cancellation.Cancel();
            Assert.IsNull(HarnessExecution.Current);
            Assert.ThrowsExactly<OperationCanceledException>(() => child.Enter(cancellation.Token));
        }
        using (child.Enter())
        {
            late = Task.Run(async () => { await resume.Task; return HarnessExecution.Current; });
        }
        resume.SetResult();
        Assert.IsNull(await late);
        Assert.AreSame(parent, HarnessExecution.Current);
    }

    [TestMethod]
    public void ForkRetainsHistoryButCannotReuseParentIdentityOrIssuer()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var model = new ModelClient(new HostPort(_ => { }), () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("https://fixture.invalid")!, "", "fixture"));
            var parentGroup = PrincipalGroup.Preset(WorkspaceIds.New(), "test.team");
            var childGroup = PrincipalGroup.Preset(WorkspaceIds.New(), "test.team");
            var fork = Path.Combine(folder.FullName, "fork.sqlite");
            using var parent = TestAgentSession.Open("chat", Path.Combine(folder.FullName, "parent.sqlite"), model, _ => { });
            parent.CreatorGroup = () => parentGroup;
            var original = new AgentRun(parent, null);
            original.End(AgentRun.TerminalStatus.Completed);
            parent.Db.SnapshotSession(fork, branchHistory: true, paused: true);
            var source = new PrincipalAccess(original.Execution.Subject, parentGroup);
            string? subject = null;
            for (var attempt = 0; attempt < 2; attempt++)
            {
                using var child = TestAgentSession.Open("chat", fork, model, _ => { });
                child.CreatorGroup = () => childGroup;
                var run = new AgentRun(child, null);
                Assert.IsNotNull(child.Db.Get(AgentRun.Prefix + "runs/" + original.Id));
                subject ??= run.Execution.Subject;
                Assert.AreEqual(subject, run.Execution.Subject);
                Assert.AreEqual(childGroup, run.Execution.Group);
                var target = new PrincipalAccess(run.Execution.Subject, childGroup);
                Assert.IsFalse(source.Allows("private", target));
                Assert.IsFalse(source.Allows("protected", target));
                var samePreset = target with { Group = parentGroup };
                Assert.IsTrue(source.Allows("protected", samePreset));
                Assert.IsFalse(source.Allows("private", samePreset));
                run.End(AgentRun.TerminalStatus.Completed);
            }
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public async Task IndependentAgentContinuationsKeepTheirOwnIdentity()
    {
        await Task.WhenAll(Enumerable.Range(0, 64).Select(async i =>
        {
            var invocation = HarnessExecution.Agent(i.ToString(), "chat");
            using var scope = invocation.Enter();
            await AgentRunService.Execute(async () =>
            {
                await Task.Yield();
                Assert.AreSame(invocation, HarnessExecution.Current);
                return true;
            });
            Assert.AreSame(invocation, HarnessExecution.Current);
        }));
        Assert.IsNull(HarnessExecution.Current);
    }
}
