# Android PRoot 隔离路线研究

## 结论

现有 ARM64 Alpine 可以在 Android ARM64 上通过 PRoot 使用原生指令运行，性能实验已证实其低启动成本。PRoot 的路径映射和模拟 UID 不能保障不同 MiniRP 工作区间的权限隔离。单 APK 的 `isolatedProcess` 提供真实的独立 UID，但当前 stock PRoot 无法在该 UID 内取得所需 rootfs 路径和可写临时目录。

这份研究记录保留正式实施前的 stock PRoot 与伴随 APK 实验。后续 MiniRP 已采用 [单 APK PRoot 后端](../../proot/README.md)，本机设置默认 QEMU，可显式选择 PRoot 执行可信工作负载。实际独立 UID 的目录 FD 仍被 Android 拒绝，单个授权文件 FD 可用。正式 PRoot 采用应用级路径限制和进程保护，独立来宾内核需求仍由 QEMU 满足。

## 独立研究

- [PRoot 真机隔离、性能、退出控制和工作盘实验](README.md)，包含官方 Termux 对应版本源码、实际测试结果、构建指令和待验证的诊断入口。
- [现有 Android PRoot 与应用内隔离项目的实现调研](CASE-STUDIES.md)，核对小小容器、Nexo、Locus、其他 PRoot 项目及 Chromium/Android 的 FD broker 机制。已公开的 PRoot 多 rootfs 仍共用其应用 UID，Locus 采用纵深防护，Nexo 的 `isolatedProcess` 实际用于受控 QuickJS 插件。尚未找到完整 Linux 客体满足独立 workspace 强隔离的公开实现。
- [Agora 单 APK Linux 运行环境](AGORA.md)，核对官方 target SDK 36、Termux PRoot 路径、任务管理与其共享 UID 边界。
- [Termux、UserLAnd 与现代单 APK 工具的源码复核](UPSTREAM-IMPLEMENTATIONS.md)，核对 Termux 主线与新版 Play 版、PRoot-Distro 5.11.0、UserLAnd 历史源码和 easyIDE。PRoot-Distro 当前用 flock FD、进程可见性追踪与分阶段清理来管理会话，但源码明确缺少 `PTRACE_O_EXITKILL`，`/proc` 枚举只尽力执行。现代单 APK easyIDE 也明确采用可信代码的单租户设计，这与本次分离 session 取消失败的实测边界相符。

## 前期 stock PRoot 与独立探针已验证

实验采用 Termux PRoot `5.1.107.105`、Android ARM64 target SDK 36 无权限探针及当前正式 Alpine 3.25.1 根文件系统。原始二进制来自签名的软件包索引，客体使用 aarch64、模拟 UID/GID 1000。

| 合成测试 | 实际结果 |
| --- | --- |
| 普通独立 UID 首次解包 rootfs | 2.535 s |
| PRoot 启动 shell、检查架构和写读文件 | 103 ms |
| Python 导入常用模块、SQLite 插入并提交 | 404 ms |
| 新进程重新打开 SQLite 验证已提交值 | 204 ms |
| 第二逻辑工作目录 | 104 ms，但同一 Android UID 仍可访问两目录 |
| `isolatedProcess` 启动 PRoot 原生程序 | 104–105 ms，通过；真实 Alpine shell 因 rootfs 路径不可访问而失败 |
| `isolatedProcess` 的权限边界 | 两个隔离实例不同 UID；允许读已授予的只读 FD、启动 APK 内 ELF、跟踪其自有子进程；创建私有目录和 AF_INET socket 被拒绝 |
| 命令取消 | 独立进程组内 SIGTERM 约 100 ms，既有编辑保留；分离 session 的后台任务约 4 s 后仍写入，取消失败 |
| ext4 工作盘 | 全量导出再重建丢失 hardlink、稀疏区和 xattr；PC 上对独立原盘副本的 libext2fs 增量写入经 e2fsck 验真，原盘字节和既有关键元数据均保留 |

此前正式 Android QEMU 双容器完整生命周期实测为 42.46 s，包含两个房间/预设和实际持久化工作负载。这与表中的单命令 PRoot 实验口径不同。后续已经完成正式 PRoot 与 QEMU 的同款三轮宿主对照，实际时间及测量边界见 [最终原生后端指南](../../proot/README.md)。

## 前期路线比较与独立 UID 强隔离研究

| 路线 | 目前判断 | 下一验证边界 |
| --- | --- | --- |
| 单 APK、每工作区独立 isolated UID | Android 原生身份隔离真实可用；stock PRoot 的文件路径与网络要求不满足 | 独立 UID 内的受控文件系统/FD broker、限定网络连接、只读 rootfs 和真实 CPU/内存边界；IPC 仅传递明确授权资源 |
| 普通独立 UID 伴随包 | 原生 Alpine 实际可运行；同 UID 内的不同工作区没有隔离 | 若以后批准额外安装，先验证单工作区租约、全进程树终止、前一个 workspace 已停止和其 checkpoint 发布后安全清理、下一 generation 隔离。另一并行房间可继续走 QEMU |
| 同 UID 纵深防护 | Locus 等案例有可借鉴的进程保护、FD/环境整理、路径校验以及控制记录保护 | 仅适用于明确可信的执行区，无法单独满足 MiniRP 不受信 Linux 工作区的主体隔离要求 |
| 现有 ARM64 QEMU | 四平台已验证统一 guest、旧 ext4 checkpoint、分支与真实权限边界 | 保留可用；正式同负载对照已验证 |

对于不可信工作负载，独立主体隔离仍需要内核能够阻止跨工作区访问，并保证取消、工作盘提交与回滚。可信任务的最终单 APK 路线已验证普通路径、取消与检查点协议，不能据此推断同 UID 的任意不可信代码已达到独立内核安全域。权威 checkpoint 始终保留，增量只写经过验证的独立副本。两个后端不可同时打开同一盘。目录型文件系统无法表达或可靠验证的改动必须拒绝，保留可用 QEMU 回退。

## 后续正式验收

独立合成伴随 APK 仅用于前期研究，正式单 APK QA 启用真实产品后端、工作盘和用户设置。其构建方式、目标验收及同负载测试数据见 [正式 Android PRoot 指南](../../proot/README.md)。
