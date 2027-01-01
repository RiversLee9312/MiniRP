# Library 开发源

## 离线恢复 ARM64 升级前的容器 checkpoint

关闭 MiniRP，保留原工作区及完整备份。用当前源码工具只读核验指定预设的房间（标准 UUID），或用 `preset` 选择预设共享工作区。核验通过后可创建一个全新的独立工作区副本，将指定会话的磁盘引用恢复到 ARM64 迁移前的旧格式。其他预设、文件及会话保持复制时的状态；不得将副本直接覆盖原工作区。

```sh
dotnet run --project src/MiniRP.Core -p:LibrarySourceTool=true --artifacts-path artifacts/library-tool -- verify-container-rollback "$source" "$preset" "$room"
dotnet run --project src/MiniRP.Core -p:LibrarySourceTool=true --artifacts-path artifacts/library-tool -- recover-container-rollback "$source" "$preset" "$room" "$newWorkspace"
```

`newWorkspace` 必须不存在，且位于原工作区目录之外。恢复工具校验原 checkpoint 的全部数据块，复制工作区并在新副本再次校验后提交该会话的旧引用。遇到损坏、缺失或链接路径即停止；原数据保持可访问。输出包含工作区数据，请按原数据同等保护。需要旧运行时复原时使用该独立副本和匹配的旧版程序；当前 ARM64 程序也能再次迁移此副本。

内置资源、示例和测试夹具以 UTF-8 JSONL 和可选的 Markdown 维护。运行时和签名包只读取编译后的 `.library`。常规 Core 构建会自动调用同一套 `LibraryDb` 编译器，输出到 `artifacts/libraries`，保留源目录层级。SDK 的 `pack examples/<示例>/plugin` 使用该目录的生成结果。编辑源码后请先构建，避免用 `--no-build` 打包过期内容。

开发者手册与 Agent 手册共用 `docs/plugins/`、`docs/presets/` 的 Markdown。其中 codemode、sdk、preset-creation 和 roleplay-dialogue 四篇以 docs/i18n/en 下的英文版为运行时来源。编译时去除语言导航，并将同一份 Code Mode 正文输出到 artifacts/libraries/codemode.md 供核心嵌入。构建工具跳过 README，保留稳定的主题键，把正文、SDK 运行时代码、包元数据和清单 schema 编译到 `artifacts/libraries/manual.library`。运行时以只读方式打开同一份产物。SDK 类型通过相应 Skill 的 `exportedTypes` 和 `importedTypes` 表查阅。用 `Selector.all().select(db.tables.knowledge).result({id: Selector.key()})` 列出主题，按 `id` 读取包含 `title`、`summary`、`content` 和 `order` 的文章。新增页面默认使用文件名作为键，已发布的键改名时在 `ManualSource.cs` 中保留映射。重复键会使构建失败。`verify` 会从源文件重建手册并逐字节比对。

在仓库根目录用项目指定的 .NET SDK 执行以下命令。工具模式不嵌入 Library 资源，因此在没有任何生成文件的源码包中也能启动。

```sh
dotnet run --project src/MiniRP.Core -p:LibrarySourceTool=true --artifacts-path artifacts/library-tool -- build .
dotnet run --project src/MiniRP.Core -p:LibrarySourceTool=true --artifacts-path artifacts/library-tool -- verify .
dotnet run --project src/MiniRP.Core -p:LibrarySourceTool=true --artifacts-path artifacts/library-tool -- compile examples/room-status/plugin/manifest.jsonl artifacts/example.library
dotnet run --project src/MiniRP.Core -p:LibrarySourceTool=true --artifacts-path artifacts/library-tool -- export artifacts/example.library artifacts/example.jsonl
```

`verify` 逐字节比对生成文件和从开发源重新编译的文件。逆向导出要求新的目标路径，并按存储区名称和主键排序。用导出文件重编译可能改变 SQLite 的物理布局，此时 `verify` 比对两份规范导出的 JSONL 及 Markdown 正文，校验版本、索引、键和值。此格式面向静态开发资源，不用于迁移运行中的用户数据库或备份自增序列。

## Skill 契约 v5 文档 Library

每个 Skill 使用独立的 Library，固定包含 `metadata`、`exportedTypes`、`importedTypes`、`actions`、`hooks` 和 `cards`。唯一的 `metadata/root` 记录给出名称、正整数版本、标题、摘要、访问规则和可选的提示、教程位置。类型以 `package.Skill.Type` 为 `id` 和记录键。Action 和 Hook 按名称查找，卡片按 `id` 存储。方法重载与属性保存在导出类型的 `methods` 和 `fields` 中。

教程使用独立的 Knowledge Library。由 `metadata/root.guide.library` 指向只读 AssetURL，`guide.table` 指定表名。一张表可含多篇教程。每篇的键与 `id` 相同，另须提供 `title`、`summary` 和 `content`，可选整数 `order`。打包器写入 `skillContractVersion: 5`。外包类型必须提供签名证书指纹、Skill 契约版本和摘要，详见 [Skill 契约](../../docs/plugins/foundations.md)。旧签名包通过显式的离线迁移命令处理。

```jsonl
{"format":"minirp.library/1","version":1}
{"store":"knowledge","options":{},"indexes":{}}
{"key":"overview","value":{}}
{"path":["id"],"value":"overview"}
{"path":["title"],"value":"开始使用"}
{"path":["summary"],"value":"创建第一条记录并读回结果。"}
{"path":["content"],"markdown":"1.md"}
```

首行指定源格式与目标库版本。每个存储区声明后依次写记录，字段路径相对于最近的记录。对象键用字符串，数组下标从 0 连续递增，父容器须先声明。字段可以直接写 JSON 值。长文可引用同名 `.texts/` 目录中的数字文件名，例如 `knowledge.jsonl` 可引用 `knowledge.texts/1.md`，不允许路径跳转或链接。Markdown 的换行也属于字段值。

源码发布需要保留 `eng/LibrarySources/`、各资源目录的 `.jsonl` 和 `.texts/*.md` 以及原有静态资源。请在不含 `artifacts/`、`bin/`、`obj/` 或预编译 Library 的解包目录执行构建、`verify` 和 `LibrarySourceTests`，并核对签名包只包含运行时资源。
