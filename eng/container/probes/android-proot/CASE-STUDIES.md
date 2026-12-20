# Android PRoot 与应用内隔离实现调研

本次为公开上游文档、源码和已发表运行记录的只读调研，没有执行项目、设备探针或安全测试。源码链接固定到查询时的提交。重点区分 PRoot 用户空间兼容、同应用纵深防护、真正的 OS UID/SELinux 隔离，以及 FD/IPC 数据代理。

本页结论用于正式接入前的方案比较。随后实现的可信任务模式使用 [MiniRP 单 APK PRoot 后端](../../proot/README.md)，其中包括实际设备验收。以下源代码和实验主张仍以各上游固定快照为准。

## 结论

PRoot 可以让原生 Android 应用运行普通 Linux 用户空间并管理多个 rootfs。已核实的小小容器、Nix-on-Droid、AnLinux、LinuxOnAndroid、Local Desktop 与 Nexo/Locus 的 PRoot 路径都可为兼容性、工作目录管理及终端生命周期提供经验。其各自独立的磁盘目录、来宾 UID、脚本/进程树均没有自动产生相互独立的 Android UID 或安全域。Locus 是最贴近 MiniRP 的已实现纵深防护案例，但其作者明确将同 UID Linux 环境作为共同信任区。

可公开复用的严格进程方案是 Android `isolatedProcess` 与显式 FD/Binder broker，Chromium 和 Nexo 的 QuickJS 插件都有实际源码。正常 PRoot 需要按 POSIX 路径打开可写 rootfs，而 Android isolated app 的 SELinux 明确禁止直接打开宿主 app data。它可以通过已打开文件 FD 做明确的数据 I/O，无法直接继承常规 PRoot 文件树的访问语义。没有找到可信的、现有现代 Android 单 APK 内使用 PRoot 加 `isolatedProcess` 实现任意不可信 Linux 命令、持久可写 rootfs、工作区互斥和受控网络的完整公开实证。

## 代表项目及真实实现

### 小小电脑 / 小小容器 Tiny Container

原 `Cateners/tiny_computer` 现在由官方 GitHub 重定向 `Cateners/tiny_container`，当前 HEAD `5f15dd1986b2a0569791f42e3838a823049206d1`。项目为独立 Android APK，现支持 Debian 13、多个可安装容器配置以及桌面。实际安装后每个容器使用 `datadir/<code>/` 及各自 `config.yaml`，启动时取对应 rootfs 和配置，使用 APK native library 目录中的 PRoot 与 loader、PTY。应用自身确实不需要外装 Termux。

- [官方 README 与构建来源](https://github.com/Cateners/tiny_container/blob/5f15dd1986b2a0569791f42e3838a823049206d1/README.md)
- [多容器配置目录](https://github.com/Cateners/tiny_container/blob/5f15dd1986b2a0569791f42e3838a823049206d1/app/src/main/java/com/fct/tc4/ui/misc/ConfigManager.kt#L25-L45)
- [native launcher、实际 rootfs 及启动](https://github.com/Cateners/tiny_container/blob/5f15dd1986b2a0569791f42e3838a823049206d1/app/src/main/java/com/fct/tc4/ui/page/ContainerMainViewModel.kt#L180-L236)
- [官方镜像 PRoot 启动配置](https://github.com/tiny-computer/images/blob/3139f83007e633fd637d3578037d1a444759a378/proot-distro.en.tiny.yaml#L255-L277)
- [Android manifest](https://github.com/Cateners/tiny_container/blob/5f15dd1986b2a0569791f42e3838a823049206d1/app/src/main/AndroidManifest.xml)

实际 `--change-id=1000:1000` 为来宾身份映射。manifest 请求网络、存储等能力，没有声明 PRoot worker 的 `isolatedProcess`。默认镜像配置把所选共享数据目录暴露给来宾，网络沿用应用 UID；没有看到每容器 OS 权限/网络 ACL。`Global.terminalSession` 是单个当前会话，切换时结束旧会话并建立新会话。关闭时终止所属进程组（SIGQUIT）、停止 X11/音频等附件服务、重建终端并进行 host 清理。因而可借鉴多容器注册表、APK 内 native 资产及可终止会话，但不能把 UI 层的多个容器称为彼此独立的安全域，也不能仅据此认定多个容器长期并发。[终止流程](https://github.com/Cateners/tiny_container/blob/5f15dd1986b2a0569791f42e3838a823049206d1/app/src/main/java/com/fct/tc4/ui/page/ContainerMainViewModel.kt#L133-L150) [Global 终端与公共目录](https://github.com/Cateners/tiny_container/blob/5f15dd1986b2a0569791f42e3838a823049206d1/app/src/main/java/com/fct/tc4/ui/misc/Global.kt#L162-L209)

### Nexo（中文 Android AI 智能体工作台）

当前 HEAD `5eef06b2e6a5a69799c63ea2e7ee6c32be8786b2`。Nexo 在实际应用代码中将 native PRoot 终端和独立 QuickJS 插件 worker 分开。其 `ProotCommandBuilder` 明确记载来宾 root 是虚拟身份，实际 PRoot 保留应用 UID。对要求内核只读挂载的请求，在当前 PRoot 后端直接拒绝。默认工作区位于 app 私有目录，普通/root 身份复用；其 rootfs 与共享目录映射按参数选择。关闭附加 host storage 映射能够减少暴露，但该构造器的 `restrictDirectNetwork` 只是设置来宾 resolver 和环境标记，不能证明对所有网络 I/O 的 OS 强制限制。启动带 `--kill-on-exit`，这是经源码核实的停止机制；本轮未核实 PRoot 后端所有取消和异常清理路径。

- [PRoot uid/只读挂载兼容约束](https://github.com/147258369zhh-lgtm/Nexo/blob/5eef06b2e6a5a69799c63ea2e7ee6c32be8786b2/app/src/main/kotlin/io/github/mangi/nexo/agent/terminal/ProotCommandBuilder.kt#L5-L58)
- [工作目录、挂载和 network 参数实际行为](https://github.com/147258369zhh-lgtm/Nexo/blob/5eef06b2e6a5a69799c63ea2e7ee6c32be8786b2/app/src/main/kotlin/io/github/mangi/nexo/agent/terminal/ProotCommandBuilder.kt#L59-L138)
- [应用私有工作区](https://github.com/147258369zhh-lgtm/Nexo/blob/5eef06b2e6a5a69799c63ea2e7ee6c32be8786b2/app/src/main/kotlin/io/github/mangi/nexo/agent/terminal/TerminalRuntime.kt#L80-L104)

真正的 `isolatedProcess` 声明属于 `Plugin2SandboxService`。它接收 Binder 传递的 `ParcelFileDescriptor`，读取明确的 JS 执行载荷，在 QuickJS native runtime 中运行，通过受控 HostBridge 向宿主请求能力。该独立服务与 PRoot builder 分离。源码可作为 MiniRP 现有插件执行分工和 broker 边界的直接参考，不能证明完整 Linux 终端也进入该安全域。[manifest](https://github.com/147258369zhh-lgtm/Nexo/blob/5eef06b2e6a5a69799c63ea2e7ee6c32be8786b2/app/src/main/AndroidManifest.xml#L155-L159) [独立执行服务](https://github.com/147258369zhh-lgtm/Nexo/blob/5eef06b2e6a5a69799c63ea2e7ee6c32be8786b2/app/src/main/kotlin/io/github/mangi/nexo/agent/plugin2/Plugin2SandboxService.kt#L21-L80) [QuickJS 及 HostBridge](https://github.com/147258369zhh-lgtm/Nexo/blob/5eef06b2e6a5a69799c63ea2e7ee6c32be8786b2/app/src/main/kotlin/io/github/mangi/nexo/agent/plugin2/Plugin2SandboxService.kt#L120-L145)

### Locus（最接近 MiniRP 的 PRoot + 纵深防护）

当前 HEAD `b927afb7d0349517ec6caeddad34d3d89c11a2e5`。Android 编程智能体以 Alpine 3.24.3 ARM64 PRoot 为可选 Linux CLI。其 2026 年 11 月公开设计记录了真实设备隔离审核、四层修复，以及权限完整性、文件描述符和环境隔离的后续增强。相关增强已纳入 0.1.4–0.1.6 版本，本文仅核实上游记录和源码，没有独立重做其真机实验。

目前实际实现分为以下层次。

1. 主 Android 进程启动时使用公开 `PR_SET_DUMPABLE` 标记，利用内核 ptrace 权限检查限制同 UID 的其他进程访问受保护进程状态。源码在 `LocusApplication.attachBaseContext` 与 `LinuxEnvironment` 施加。第一个调用失败时日志告警、环境准备调用结果未作为强制启动门槛，这点若借鉴应按 MiniRP 安全需求显式验证成功才启动。
2. PRoot 仅映射 rootfs、选定 workspace、临时目录及有限的兼容路径，对敏感设备和特定进程状态做进一步可见性约束。子进程按固定环境启动，工具参数不会直接写入宿主 loader 环境；标准 stdin/out/err 是主要数据通道。原生规范的 SIGQUIT/有界停止配合 `--kill-on-exit` 处理进程树、服务和 PTY。
3. Android Keystore 保护权限配置及敏感控制记录的完整性；宿主对可被 Linux 写入的文件树使用明确的文件访问校验与不跟随符号链接策略。这些是 broker 侧必须有的可信数据边界，降低 PRoot 之外宿主处理资源时的风险。
4. 作者将 Linux 命令、服务和同 UID guest 会话整体列为一个信任区。workspace、临时目录、网络以及其他 guest 会话缺少内核级主体分离；涉及独立凭据服务或路径完整性的个别边界仍依赖额外措施，不能据此承诺每个来宾彼此安全隔离。作者考虑但尚未实现独立 companion APK 或 `isolatedProcess` 版完整 Linux，认为其文件系统和网络代理代价需另行设计。

- [完整设计及当前风险、公开真机证据](https://github.com/springmusk026/locus/blob/b927afb7d0349517ec6caeddad34d3d89c11a2e5/docs/design/linux-isolation.md)
- [主进程初始化](https://github.com/springmusk026/locus/blob/b927afb7d0349517ec6caeddad34d3d89c11a2e5/app/src/main/kotlin/dev/locus/LocusApplication.kt#L45-L52)
- [内核 non-dumpable 调用](https://github.com/springmusk026/locus/blob/b927afb7d0349517ec6caeddad34d3d89c11a2e5/core/linux/src/main/kotlin/dev/locus/core/linux/ProcIsolation.kt#L22-L38)
- [受控映射实际代码](https://github.com/springmusk026/locus/blob/b927afb7d0349517ec6caeddad34d3d89c11a2e5/core/linux/src/main/kotlin/dev/locus/core/linux/ProcIsolation.kt#L129-L146)
- [统一 PRoot 启动环境](https://github.com/springmusk026/locus/blob/b927afb7d0349517ec6caeddad34d3d89c11a2e5/core/linux/src/main/kotlin/dev/locus/core/linux/LinuxEnvironment.kt#L125-L127) 与 [停止](https://github.com/springmusk026/locus/blob/b927afb7d0349517ec6caeddad34d3d89c11a2e5/core/linux/src/main/kotlin/dev/locus/core/linux/LinuxEnvironment.kt#L837-L852)
- [受控文件 I/O](https://github.com/springmusk026/locus/blob/b927afb7d0349517ec6caeddad34d3d89c11a2e5/core/model/src/main/kotlin/dev/locus/core/model/NoFollowFiles.kt) 与 [现有产品架构](https://github.com/springmusk026/locus/blob/b927afb7d0349517ec6caeddad34d3d89c11a2e5/docs/ARCHITECTURE.md)

MiniRP 可从该案例复用的工程原则是可信宿主/API 与执行环境分层、最小 FD、启动参数与环境分层、受控根目录和路径、停止生命周期、关键控制记录的完整性、明确不能支持的权限语义。若目标是每个 Room/Preset 的不可信任意 Linux 命令具有强隔离，该项目公开承认的单 UID 风险仍不符合所需的独立主体边界。

### 其他 PRoot 实例的区别

| 项目 | 实现事实 | 可借鉴与安全边界 |
|---|---|---|
| AnLinux | 给 Termux 用户生成或分发发行版安装脚本，下载、解压 rootfs 后由 Termux 运行 PRoot。 | 适合参考 rootfs 镜像、软件包与桌面安装流程。没有独立 PRoot APK worker 或跨工作区强隔离。见 [AnLinux-Adfree README](https://github.com/EXALAB/AnLinux-Adfree/blob/f4d0f065f3d5447ffa2c15c7ce3f7336aa1cec63/README.md)，[实际 Alpine install script](https://github.com/EXALAB/AnLinux-Resources/blob/4d6d1b61da3ab4da3140514c74c42d86a265698e/Scripts/Installer/Alpine/alpine.sh)。 |
| Nix-on-Droid | 自带 Termux terminal fork 和 Nix bootstrap、固定 PRoot build；动态构建或更新登录配置并提供 Nix 用户空间，并非完整 NixOS。 | 适合借鉴预构建依赖、可复现工具链和渐进更新。来宾启动脚本仍依赖同 App UID 的 PRoot 路径，Nix store / profile 可复现性不等于不同 workspace 的内核隔离。见 [README](https://github.com/nix-community/nix-on-droid/blob/3264519d7df25f82e716e83607acf5e61f89b1ea/README.md)，[login 源码](https://github.com/nix-community/nix-on-droid/blob/3264519d7df25f82e716e83607acf5e61f89b1ea/modules/environment/login/login.nix#L16-L63)。 |
| Andronix | 新版 10.1 官方文档称应用内直接运行 PRoot 并显示桌面，不再需要外置 Termux；公开旧仓库是安装脚本和历史后端。 | 新版产品行为可作为 UI 参考，不能据未公开核实的当前 worker 实现推断安全保证。见 [当前官方产品说明](https://docs.andronix.app/start-here/what-is-andronix)，[旧公开项目](https://github.com/AndronixApp/AndronixOrigin)。 |
| LinuxOnAndroid | 真正单 APK 多实例管理，Kotlin `ContainerManager` 每实例独立 rootfs 文件夹，`PRootEngine` 使用实际 native library、PTY、工作目录及命令。 | 适合参考实例生命周期及目录登记；manifest 的普通前台 service 不提供 isolatedProcess，创建独立文件夹不自动创建 OS UID。见 [ContainerManager](https://github.com/devwithzachary/LinuxOnAndroid/blob/3b96e3efad0f9da6fcd98a269e24c7e55b39f4e4/app/src/main/java/com/devwithzachary/completelinuxinstaller/engine/ContainerManager.kt#L423-L456)，[PRootEngine](https://github.com/devwithzachary/LinuxOnAndroid/blob/3b96e3efad0f9da6fcd98a269e24c7e55b39f4e4/app/src/main/java/com/devwithzachary/completelinuxinstaller/engine/PRootEngine.kt)，[manifest](https://github.com/devwithzachary/LinuxOnAndroid/blob/3b96e3efad0f9da6fcd98a269e24c7e55b39f4e4/app/src/main/AndroidManifest.xml)。 |
| Local Desktop | 独立 Android 应用内的 Arch Linux rootfs、自研/派生 Rust PRoot tracer 以及 Wayland compositor。 | 适合参考性能、GUI/PTY 与 POSIX 兼容。项目说明其运行方式是 Android 内部存储上用户空间路径翻译，未找到跨实例独立安全域的可验证承诺。见 [官方架构](https://localdesktop.github.io/docs/developer/understanding-the-architecture/)，[实际源码](https://github.com/localdesktop/localdesktop.github.io/tree/0c2c4d00e4cf0f9e934d03b146ada852b5c28be8/proot)。 |

## Android 官方接口及 FD broker 适用性

- Android 内核应用沙箱将每个已安装应用赋予独立 UID，原生 C/ELF 也受约束。Android 8 引入 app seccomp 基线，Android 9 强化独立 SELinux 沙箱，Android 10 对 targetSdk≥29 的可写 app home 直接执行作限制。[AOSP Application Sandbox](https://source.android.com/docs/security/app-sandbox) [Android 10 行为变化](https://developer.android.com/about/versions/10/behavior-changes-10#execute-permission)
- `android:isolatedProcess` 自 API 16 支持，仅通过 Service API 通信且无本身 app 权限。`Context.bindIsolatedService` 自 API 29 能从同一声明创建多个服务实例；API 34 的 shared isolated process 设施刻意让指定实例共享进程，不应用于要求相互隔离的 workspace。[Service manifest](https://developer.android.com/guide/topics/manifest/service-element#isolated) [bindIsolatedService](https://developer.android.com/reference/android/content/Context#bindIsolatedService(android.content.Intent,int,java.lang.String,java.util.concurrent.Executor,android.content.ServiceConnection)) [Firefox GeckoView 源文档](https://source.firefox.dev/docs/mobile/android/geckoview/project/isolated-process/overview.html)
- Android 16 正式 AOSP 策略允许 isolated app 在受限条件下使用经 Binder/本地 IPC 提供的已打开文件 FD，并允许同域 ptrace 供正常用途；禁止自己按路径 `open` app data，严格限制普通网络 socket 创建和系统服务访问。因此 PRoot tracer 能否运行的探针和 guest rootfs 的文件访问语义是两个独立门槛。仅有 FD 可读写或 ptrace 成功的证据不能证明完整 Linux rootfs 兼容。[Android 16 策略](https://android.googlesource.com/platform/system/sepolicy/+/android16-release/private/isolated_app_all.te)（查询时 blob `43f1ac656f118688bb780ab434b82d13179911ab`）。
- Android 官方 `ParcelFileDescriptor` 提供文件/管道/IPC 通道的公开接口；API 26 的 `StorageManager.openProxyFileDescriptor` 可返回支持定位的单个文件句柄，由可信 callback 处理其 I/O。需要明确每个句柄的 read/write 与授权生命周期，而目录遍历、打开新的路径、rename、chmod、锁与同步、链接等完整 POSIX 文件系统语义并不由该 API 自动提供。[ParcelFileDescriptor](https://developer.android.com/reference/android/os/ParcelFileDescriptor) [openProxyFileDescriptor](https://developer.android.com/reference/android/os/storage/StorageManager#openProxyFileDescriptor(int,android.os.ProxyFileDescriptorCallback,android.os.Handler))
- Chromium Android 是已部署的对照，系统以 isolated service 启动渲染等低权限进程，Binder 传入 FD 初始化 Mojo、保留 Binder 管理进程存续，并有第二层 Seccomp-BPF；GPU 等未隔离进程与宿主共享 UID。App Zygote 的预取共享状态必须严格控制。Chromium 证明受信 broker/子进程的方案可用于明确设计的运行时，不是直接加载任意 Linux CLI 的证明。[官方 Chromium 安全架构](https://chromium.googlesource.com/chromium/src/+/main/docs/security/android-sandbox.md)
- DroidFS 是独立的文件服务参考。它使用 gocryptfs/CryFS 管理加密卷，自有文件浏览器和可选 DocumentsProvider；实际源码 `openDocument` 调用文件提供者，读写借助明确文件 FD/可靠管道管理权限和数据，而非将完整卷挂载成通用 Linux rootfs。未使用 PRoot。[官方仓库](https://github.com/hardcore-sushi/droidfs/blob/727bc79ea0ed78b8804ba6150791a7838b3535c7/README.md) [VolumeProvider](https://github.com/hardcore-sushi/droidfs/blob/727bc79ea0ed78b8804ba6150791a7838b3535c7/app/src/main/java/sushi/hardcore/droidfs/content_providers/VolumeProvider.kt#L222-L246) [EncryptedFileProvider](https://github.com/hardcore-sushi/droidfs/blob/727bc79ea0ed78b8804ba6150791a7838b3535c7/app/src/main/java/sushi/hardcore/droidfs/EncryptedFileProvider.kt#L203-L249)。

### 对 MiniRP 的适用范围

1. PRoot 的性能优点和普通用户空间兼容可以用于经过明确授权的 Linux 工具或受信任环境。借鉴 Locus 可做更严密的同 UID 纵深防御，并明确这一信任区的边界。
2. 单 APK 内 `isolatedProcess` 适合采用固定协议、有限文件或块设备 FD、受控网络 RPC 的执行模块。若要求运行任意 Linux 发行版正常 POSIX 工具，就需要证明可行的文件访问与运行时机制，不能把现有 PRoot 的 path-based mount 原样迁过去。若要发展完整 broker，须处理文件树语义、权限、配额、事务、取消/终止、隔离实例生命周期和权限撤销等实际问题。现有案例中未见该组合已经在现代 Android 普通应用上完成全套实证。
3. 独立 companion APK 可给主应用和 PRoot 环境不同 OS UID，并用经过身份验证的 Binder/FD 管理工作目录、网络请求和终端，但同一个 companion 下多个 PRoot workspace 仍为同一 UID。主应用和 companion 的数据分配、导入/恢复与更新兼容，以及第三个独立 workspace 是否再分配一套系统身份，都需要产品级验证。Locus 文档已把这条路线列为尚未实现的备选，不能算已公开验证的 PRoot+独立工作区方案。

本调研没有改动 MiniRP 正式源码，没有使用设备或执行第三方代码。有关现代 Android 不同 API/OEM 的实际运行兼容与安全边界须以对应规范和受控真机测试的具体证据为准。
