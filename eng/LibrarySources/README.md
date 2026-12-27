# Library 开发源

## 离线恢复 ARM64 升级前的容器 checkpoint

关闭 MiniRP，保留原工作区及完整备份。用当前源码工具只读核验指定预设的房间（标准 UUID），或用 `preset` 选择预设共享工作区。核验通过后可创建一个全新的独立工作区副本，将指定会话的磁盘引用恢复到 ARM64 迁移前的旧格式。其他预设、文件及会话保持复制时的状态；不得将副本直接覆盖原工作区。

```sh
dotnet run --project src/MiniRP.Core -p:LibrarySourceTool=true --artifacts-path artifacts/library-tool -- verify-container-rollback "$source" "$preset" "$room"
dotnet run --project src/MiniRP.Core -p:LibrarySourceTool=true --artifacts-path artifacts/library-tool -- recover-container-rollback "$source" "$preset" "$room" "$newWorkspace"
```

`newWorkspace` 必须不存在，且位于原工作区目录之外。恢复工具校验原 checkpoint 的全部数据块，复制工作区并在新副本再次校验后提交该会话的旧引用。遇到损坏、缺失或链接路径即停止；原数据保持可访问。输出包含工作区数据，请按原数据同等保护。需要旧运行时复原时使用该独立副本和匹配的旧版程序；当前 ARM64 程序也能再次迁移此副本。

内置资源、示例和测试夹具以 UTF-8 JSONL 和可选的 Markdown 维护。运行时和签名包只读取编译后的 `.library`。常规 Core 构建会自动调用同一套 `LibraryDb` 编译器，输出到 `artifacts/libraries`，保留源目录层级。SDK 的 `pack examples/<示例>/plugin` 使用该目录的生成结果。编辑源码后请先构建，避免用 `--no-build` 打包过期内容。

开发者手册与 Agent 手册共用 `docs/plugins/`、`docs/presets/` 的 Markdown。其中 codemode、sdk、preset-creation 和 roleplay-dialogue 四篇以 docs/i18n/en 下的英文版为运行时来源。编译时去除语言导航，并将同一份 Code Mode 正文输出到 artifacts/libraries/codemode.md 供核心嵌入。构建工具跳过 README，保留稳定的主题键，把正文、SDK 和清单 schema 编译到 `artifacts/libraries/manual.library`。运行时以只读方式打开同一份产物。先查 `index/root` 的标题和章节，再按键读取 `topics`。新增页面默认使用文件名作为键，已发布的键改名时在 `ManualSource.cs` 中保留映射。重复键会使构建失败。`verify` 会从源文件重建手册并逐字节比对。

在仓库根目录用项目指定的 .NET SDK 执行以下命令。工具模式不嵌入 Library 资源，因此在没有任何生成文件的源码包中也能启动。

```sh
dotnet run --project src/MiniRP.Core -p:LibrarySourceTool=true --artifacts-path artifacts/library-tool -- build .
dotnet run --project src/MiniRP.Core -p:LibrarySourceTool=true --artifacts-path artifacts/library-tool -- verify .
dotnet run --project src/MiniRP.Core -p:LibrarySourceTool=true --artifacts-path artifacts/library-tool -- compile examples/room-status/plugin/manifest.jsonl artifacts/example.library
dotnet run --project src/MiniRP.Core -p:LibrarySourceTool=true --artifacts-path artifacts/library-tool -- export artifacts/example.library artifacts/example.jsonl
```

`verify` 比对生成文件、重新编译的文件和逆向导出再编译的文件。逆向导出要求新的目标路径。原始数据库经过重建时物理布局可能改变，编译器按存储区名称和主键排序导出，保留版本、索引、键和值。此格式面向静态开发资源，不用于迁移运行中的用户数据库或备份自增序列。

## Skill 契约 v3 文档 Library

`skillContractVersion: 3` 的 Skill 文档 Library 只能包含 `documentation`、`actions`、`hooks`、`properties` 四个仓库，记录键分别是 `root`、Action 名称、Hook 字段名（不带 `event:` 前缀）和属性名。`documentation/root` 保存非空的用法说明；其余记录保存 `description`、可选 `usage` 和字符串数组 `examples`。发布器从 TypeScript 编译结果写入 `name`、`signature`、`parameters`、`returns`、`data`、`url`、`kind` 等契约字段，拒绝缺项、多项、改名或与契约不符的文档；旧的 `methods` 布局不提供兼容视图。

打包器始终写入 `skillContractVersion: 3`，草稿声明其他版本会直接失败。普通运行时和包读取同样只接受版本 3；签名旧包在解析旧 guide 或执行 JavaScript 之前被停用并保留身份，只有原签名者可以发布新版替换，其他预设不受影响。显式把旧签名包转换为草稿由独立迁移入口处理，不进入普通运行时。

```jsonl
{"format":"minirp.library/1","version":1}
{"store":"manifest","options":{},"indexes":{}}
{"key":"root","value":{}}
{"path":["id"],"value":"sample"}
{"path":["labels"],"value":[]}
{"path":["labels",0],"value":"Example"}
{"path":["guide"],"markdown":"1.md"}
```

首行指定源格式与目标库版本。每个存储区声明后依次写记录，字段路径相对于最近的记录。对象键用字符串，数组下标从 0 连续递增，父容器须先声明。字段可以直接写 JSON 值。长文可引用同名 `.texts/` 目录中的数字文件名，例如 `manifest.texts/1.md`，不允许路径跳转或链接。Markdown 的换行也属于字段值。

源码发布需要保留 `eng/LibrarySources/`、各资源目录的 `.jsonl` 和 `.texts/*.md` 以及原有静态资源。请在不含 `artifacts/`、`bin/`、`obj/` 或预编译 Library 的解包目录执行构建、`verify` 和 `LibrarySourceTests`，并核对签名包只包含运行时资源。
