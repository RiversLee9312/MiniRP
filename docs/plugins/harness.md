# Harness API

## Harness

`api.Harness.selfUUID` 是当前主体的稳定标识，`callerUUID` 标识直接调用方。`execution` 和 `callerExecution` 分别标识双方本次执行。Agent 同一次 Run 中的每次 `exec` 都有独立的 `execution`，其直接调用方是该 Run。嵌套调用不会继承上游权限。`getCaller()` 返回直接调用方的信息，`getExecution(id)` 只接受当前执行或直接调用方的执行 ID，省略时查询当前执行。

## Sessions

排队回执包含 `request`。使用 `watchCommand`、`waitCommand` 和 `cancelCommand` 观察或控制一条请求。工作区命令回调不能等待自身队列。宿主重新检查发起预设、目标预设和签名安装身份。群像角色启停返回独立的转换请求，EnvAgent 通过 `EnsembleManagement.watchLifecycle`、`waitLifecycle`、`cancelLifecycle` 观察或撤销未确认的转换。已确认的角色状态保留。

排队成功只表示宿主已接收请求。执行前，宿主会复核来源预设和目标预设的授权。任一授权被撤销，原请求就会失效，即使随后恢复授权也需要重新提交。

插件的 `api.Sessions` 只展示已授权的方法。宿主在调用时重新检查权限。通过 `api.Storage.getLibraryAssetURL("sessions", scope)` 读取已授权的数据视图。

所有函数均返回 Promise。可省略的目标 ID 默认取 `environment`，缺少所需上下文时会拒绝。读接口用 `offset`（从 0 开始）和 `limit`（默认 30，范围 1–100）。消息结构为 `{role,agent,text}`，只返回用户、助手及系统消息；分页只由 `offset` 和 `limit` 决定，不截断单条文本。

Preset、Room 和 Chat 都使用标准小写 UUID，例如 `7844467a-14ae-48eb-8ef7-9c34d21b484d`。普通对话的 Room 和 Chat 共享一个 UUID；群像中的每条 Chat 都有自己的 UUID，Room 由独立 UUID 标识。插件应从当前回调的 `api.environment` 或 `sessions` Library 的授权列表取得实际 ID。SDK 的 `workspaceId(value)` 可对已保存或外部传入的值做格式校验。插件接口会拒绝旧短 ID，人类可读的名称适合展示和由用户选择。

| API | 权限 | 参数与结果 |
| --- | --- | --- |
| `api.Sessions.watchCommand` | `harness.write` | `{request} → StateFlow<WorkspaceCommandUpdate>` |
| `api.Sessions.waitCommand` | `harness.write` | `{request} → Promise<WorkspaceCommandUpdate>` |
| `api.Sessions.cancelCommand` | `harness.write` | `{request} → Promise<{requested:boolean}>` |
| `api.Sessions.getSessionInfo()` | `harness.read` | 当前回调绑定到模型会话时，返回 `{model,provider,contextWindow,usedTokens,remainingTokens}`。没有已计算上下文的会话时返回 `null`。 |
| `api.Sessions.createChat` | `harness.write` | `{preset?}` → 在普通预设中新建聊天并选中。 |
| `api.Sessions.createRoom` | `harness.write` | `{preset?}` → 在群像预设中新建 Room，用预设定义初始化角色和 Chat。EnvAgent 可以创建、调整和归档 Room 内的群聊。 |
| `api.Sessions.createPreset` | `harness.write` | `{name?}` → 新建预设草稿，省略时用默认名称。打开后由 PresetAgent 完成设置。 |
| `api.Sessions.send` | `harness.write` | `{chat?,room?,agent?,text?,role?,stage?,attachments?}` → 发送并请求模型回复。智能体可选 `chat`、`env`、`preset`。EnvAgent 根据请求和预设规则判断是否推进。旧插件的 `stage:true` 仍可用来提示 EnvAgent 考虑推进。群像聊天发送给 `chat` 时提供房间，事件有房间时可沿用。附件必须由当前调用获得授权。 |
| `api.Sessions.steer` | `harness.write` | `{room?,chat?,agent?,text,system?}` → `{accepted:true}`。向当前房间的 Agent 收件箱投递消息。群像中按指定 Chat 投递给已参与且启用的角色。若模型正在生成，打断当前流，已启动的工具仍可完成。PresetAgent 须已在生成中。 |
| `api.Sessions.insertSystemMessage` | `harness.write` | `{chat?,room?,participant?,agent?,text}` → 普通智能体生成时可插入系统消息，返回 `{accepted:true}`。空闲时入队写入历史。群像模式给 `chat` 发消息时用 `participant` 选择单个角色，或用 `room` 通知房间。 |
| `api.Sessions.branchChat` | `harness.write` | `{chat?,block}` → 从带检查点的用户消息 ID 分支并重新执行该条消息。生成的重试变体沿用源会话标题，在侧栏合并到原会话的重试入口，可从原消息切换。 |
| `api.Sessions.createTemporarySession` | `harness.write` | `{}` → `{id}`。使用当前 Chat 模型创建内存会话，不进入会话列表。宿主总数上限 16。 |
| `api.Sessions.runTemporary` | `harness.write` | `{id,text,system?}` → `{text}`。在插件自己的临时会话中运行，保留同一临时会话的前文。 |
| `api.Sessions.closeTemporary` | `harness.write` | `{id}` → `{closed:true}`。释放会话，后续不能再使用该 ID。 |
| `api.Sessions.generate` | `model` | `{text,system?}` → `{text}`。使用 Chat 模型做独立生成，最多 384 输出 token，无会话和工具。 |

对可能重复投递的事件，先按业务 ID 检查是否已处理。应用重开或回执丢失时，先核对已保存的状态和宿主事件，再决定是否重发。

写操作通常返回 `{queued:true,request}`。该结果表示进入工作区队列，完成情况从对应宿主事件或之后的读取确认。普通消息文本上限 64,000 字符。发送系统角色消息会发起生成，空闲时插入系统消息只写入历史。

### 推进群像房间

在群像 Room 的剧情事件里，用 `api.Sessions.send` 给 EnvAgent 发送推进指令。EnvAgent 可以检查群聊及成员，创建群聊、替换成员或归档已退出剧情的群聊。插件应描述已经发生的剧情和希望调整的群聊。用 `api.Storage.getLibraryAssetURL("sessions", {view: "chats"})` 核对变更结果。归档的群聊保留在 Room 存档中，活动列表与普通聊天读取使用当前有效的群聊。

```js
async function closeStation(event, api) {
  return api.Sessions.send({
    room: event.room,
    agent: "env",
    text: "The observatory has closed. Archive the Observatory chat. Open a Workshop chat for Ada and Bryn.",
  });
}
```

剧情需要让某个角色暂停或重新参与时，由插件通过同一个 `api.Sessions.send` 指导 EnvAgent。现有 `EnsembleManagement` Skill 提供 `api.EnsembleManagement.disableChatAgent({ participant })` 和 `api.EnsembleManagement.enableChatAgent({ participant, message? })`。工具异步返回 `accepted`、`requested` 和当前 `lifecycle`。禁用要求角色处于 `enabled`，启用要求角色处于 `disabled`。重复请求、过渡期间的请求和其他非法状态都会立即返回工具错误。用 `chats` Library 的 `directory.agents` 查看角色的 `lifecycle`（`enabled`、`stopping`、`disabled` 或 `starting`）。状态随 Room 保存。剧情条件、触发时机和用户交互由插件实现。

- 请求禁用时，宿主停止接收新的回复任务，并将正在处理的消息及待回复消息汇总到一条系统通知。角色有正在运行的轮次时，宿主通过 steer 投递。角色决定处理或放下这些消息，通过临时 `ChatAgentLifecycle` Skill 的 `confirmChatAgentStopped` 确认后才正式禁用。私聊和公开聊天继续遵循各自的可见性边界。
- 请求启用时，角色使用同一个 Skill 的 `confirmChatAgentEnabled` 确认。确认后收尾该轮并移除临时 Skill。宿主把已启用的系统通知写入角色会话，附加 EnvAgent 可选的 `message`，并从空回复队列接收新消息。群聊成员关系、私聊和历史会保留。

`getSessionInfo()` 不接收目标参数。它返回触发回调的会话快照，例如工具调用或模型轮次的 Hook。`model` 是模型 ID，`provider` 是宿主配置的提供商 ID。`contextWindow` 是整个模型窗口，`usedTokens` 沿用上下文压缩估算，并在提供商返回输入用量时校准。`remainingTokens` 是窗口减去当前用量，下限为 0。这个数字尚未扣除为模型输出预留的空间。

日期按 Room 保存。为剧情事件指定下一日期时，先读当前日期，再提交更新。可以从 `world.changed` 的 `calendar` 和 `request` 确认已生效的变更。

通过 `api.Storage.getLibraryAssetURL("sessions", {view, ...target, offset, limit})` 打开受权限和作用域限制的页面，再用 `api.Library.read` 访问 `records`。`view` 可取 `presets`、`rooms`、`chats`、`room`、`chat`、`worldDate` 或 `session`；列表使用 `Selector.all().select(db.tables.records).result()`，单项使用 `Selector.where(Selector.key().eq("value")).select(db.tables.records).result()`。每页最多 100 条，列表键按页内顺序排列。只允许修改单项的 `name` 或日期的 `date`，提交后由宿主排队执行并再次校验；过期页面会被拒绝。只有写权限的插件可在单项视图指定 `writeOnly: true`，然后写入 `name` 或 `date`，不读取现有值。

```js
async function finishScene({ nextDate }, api) {
  const url = await api.Storage.getLibraryAssetURL("sessions", { view: "worldDate" })
  await using edit = await api.Library.modify(url)
  const clock = (await Selector.where(Selector.key().eq("value")).select(edit.tables.records).result())[0]
  if (clock.mode === "plugin" && clock.date !== nextDate) {
    await Transform.set(Selector.value(), {...clock, date: nextDate}).apply(Selector.where(Selector.key().eq("value")).select(edit.tables.records))
    await edit.finish()
  }
}
```

<!-- doc-languages -->
**简体中文** · [繁體中文](../i18n/zh-TW/plugins/harness.md) · [English](../i18n/en/plugins/harness.md) · [日本語](../i18n/ja/plugins/harness.md) · [한국어](../i18n/ko/plugins/harness.md) · [Español](../i18n/es/plugins/harness.md) · [Français](../i18n/fr/plugins/harness.md) · [Deutsch](../i18n/de/plugins/harness.md)
<!-- /doc-languages -->
