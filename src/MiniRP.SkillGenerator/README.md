# C# Skill 契约

生成器由 .NET SDK 的 Roslyn 加载。生成的代码直接调用记录构造函数、属性和方法，NativeAOT 无需反射。运行示例见 [RoomActions](../MiniRP.Core/RoomActions.cs)，测试见 [SkillContractTests](../../tests/MiniRP.Core.Tests/SkillContractTests.cs)。

## 声明和绑定

```cs
internal sealed record Input(string Text, string? Hint);
internal sealed record Report(string Summary);

[Skill("Example", "Analyze supplied text.", SkillAccess.Private, "env")]
internal interface IExample
{
    [Action("Return a concise summary.")]
    Task<Report> Analyze(Input input, CancellationToken token);

    [Hook]
    SkillHook<Report> Changed { get; }
}

internal sealed class Example : IExample
{
    public SkillHook<Report> Changed { get; } = ExampleSkill.NewChanged();

    public Task<Report> Analyze(Input input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var report = new Report(input.Text.Trim());
        Changed.Publish(report);
        return Task.FromResult(report);
    }
}
```

1. 会话工厂用当前真实角色调用 `ExampleSkill.Bind(new Example(), role)`，将结果交给已有 Skill 目录。按调用方的作用域创建实例，避免在不同预设或分支之间复用事件源。
2. 调用方用 `new ExampleSkill.Stub(turn)`。方法经 `AgentSkill.Turn.Invoke` 检查激活状态、参数和取消。用 `await foreach (var report in client.Changed.Read(token))` 接收订阅之后的新事件。只读客户端不能发布事件。
3. Code Mode 激活后通过 `api.Example.analyze({text:"Example"})` 或 `(await api.Skills.open("Example")).analyze({text:"Example"})` 调用。打开 `(await api.Skills.inspect("Example")).documentation` 指向的 Library，按名称读取 `actions`、`hooks` 或 `exportedTypes` 中的记录。属性保存在对应类型的 `fields` 中。教程位置由 `metadata/root` 的 `guide.library` 和 `guide.table` 给出。
4. 角色列表限制 Agent 调用方。插件策略通过 `ExampleSkill.Contract.AllowsPlugin(caller, owner)` 检查经过验证的签名身份。Private 仅限同一存储身份，Protected 需要相同组、签名及内置属性，Public 允许已签名插件。契约不会自动向所有插件暴露当前会话，需要宿主在已有授权、作用域和资源检查之后显式绑定。

## 调度和副作用

只有宿主的注册代码可以声明行为。使用 `[Action("Submit a result.", Terminal = true)]` 要求该操作排在批次末尾。需要访问会话内存的操作可指定 `SessionState = true`。改变房间状态的操作按需指定 `Effect = RoomPacing.Effect.Question` 等值。终结操作仍需由业务逻辑确认实际提交成功。

每个回合按 Skill 和方法共同解析行为。合并通信入口时保留原始行为。第三方服务的名称、参数或返回值均不能声明房间副作用、结束当前回合、读取缓存或调用宿主命令的诊断逻辑。只有受信任的只读操作可以在同批次共享结果，修改开始和完成时均清空缓存。

## 数据和变体

参数使用密封位置记录。成员名按 camelCase 映射为字段。可空引用字段在缺省时省略，显式传入 null 不通过字段类型校验。支持 string、bool、double、嵌套记录和数组。byte[]、SkillBuffer、SkillBlob 分别对应 Uint8Array、ArrayBuffer 和 Blob。AssetURL、PathURL、ContainerURL 只描述地址格式，不能替代资源权限检查。

```cs
[Variant(typeof(Text)), Variant(typeof(File))]
internal abstract record Source;
internal sealed record Text(string Value) : Source;
internal sealed record File(AssetURL Asset) : Source;

[Variant(typeof(Ok), "kind", "ok"), Variant(typeof(Failed), "kind", "error")]
internal abstract record Outcome;
internal sealed record Ok(string Summary) : Outcome;
internal sealed record Failed(string Message) : Outcome;
```

参数和结果都可以使用 2 至 32 个变体。每个分支有独占必填字段，或指定共同的判别字段及互异字符串常值。生成器自动写入判别字段，不要在记录里再次声明。未知字段、混用分支和错误标签由 `ToolArguments` 拒绝。

生成器从相同的类型符号产生每个成员可达的类型声明。位置记录映射为接口，记录的 XML 文档 `<summary>` 和 `<param>` 提供类型和字段说明，联合映射为引用各分支的类型别名。声明和引用使用 `package.Skill.Type`，例如任务控制器引用 `minirp.api.CodeMode.TaskController`，额外操作写入 `methods`。普通 Action 记录描述完成后的值，流式 Action 记录描述单次产出的值。客户端接口的每个方法保留完整返回类型，包括 `Promise`、`minirp.api.Hooks.StateFlow` 和 `minirp.api.Hooks.SharedFlow` 包装。

## 编译与验证

Skill 使用唯一 PascalCase 标识，接口是非泛型顶层声明。不要重载导出方法。Hook 是只读属性。重名、未知角色、无效方法签名、可写事件、不可判别变体和不支持的类型会产生 `MRP001`。调整生成器后执行以下测试。

```sh
dotnet run --project tests/MiniRP.Core.Tests -- --filter "FullyQualifiedName~SkillContractTests|FullyQualifiedName~RoomPacingFlowTests|FullyQualifiedName~CopilotConversationTests"
```
