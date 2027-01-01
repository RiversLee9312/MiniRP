# 维护 JavaScript SDK

插件开发指南见 [插件与 Skill](../../docs/plugins/foundations.md)。这里说明如何修改仓库中的 SDK。

1. 在 [declarations](declarations/) 下按职责维护 TypeScript 声明。模块间用 `import type { AssetURL } from "./common.js"` 引用同名类型，生成器会把模块合成对外发布的单文件 `index.d.ts`。
2. 在 [skill-types.mjs](skill-types.mjs) 中为新类型指定所属 Skill。生成器在结构化契约中使用 `package.Skill.Type`，共享类型和插件类型用 `minirp.api`，Code Mode 专用类型用 `minirp.base`。基础公共类型归 CodeMode。运行时模块导出的函数和脚本全局变量分别归入 `SdkModule` 和 `ScriptGlobals`，按调用环境公开。
3. 在仓库根目录运行以下命令，更新生成文件并检查源模块、公开声明、结构化契约和示例。

```sh
npm --prefix sdk/javascript ci
npm --prefix sdk/javascript run generate
npm --prefix sdk/javascript run check
```

内置 Agent Skill 的签名由 C# 注册信息生成。修改对应的 C# 声明后，`generate` 会通过 MiniRP.Plugin.Tool 更新 `declarations/generated-skills.d.ts` 的标记区，再重新生成完整 SDK。请把生成结果和对应的源文件一起提交。
