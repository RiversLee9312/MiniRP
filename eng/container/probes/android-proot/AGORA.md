# Agora 的 Android Linux 运行环境

核对对象为 [Agora v2.4.0](https://github.com/newo-ether/Agora/releases/tag/v2.4.0) 和官方主干快照 [367e255](https://github.com/newo-ether/Agora/tree/367e2552636f446a3c8fb3406219a061298b6c41)。这是 Android BYOK Agent 客户端，包为 `com.newoether.agora`。当前源码为 GPL-3.0，见 [README 许可证说明](https://github.com/newo-ether/Agora/blob/367e2552636f446a3c8fb3406219a061298b6c41/README.md#contributing-and-license)。历史 MIT 版本与当前版本的许可分别适用。

## 实际运行方式

- [Android Gradle 配置](https://github.com/newo-ether/Agora/blob/367e2552636f446a3c8fb3406219a061298b6c41/app/build.gradle.kts#L38) 使用 target SDK 36；[APK 原生库配置](https://github.com/newo-ether/Agora/blob/367e2552636f446a3c8fb3406219a061298b6c41/app/build.gradle.kts#L118-L144) 支持从已解包的 nativeLibraryDir 启动 PRoot ELF。它复用 [Termux PRoot 子模块](https://github.com/termux/proot/tree/a7147b50d708567dbf884d21e0f0c8698bba0d10)，提供 [NDK 构建脚本](https://github.com/newo-ether/Agora/blob/367e2552636f446a3c8fb3406219a061298b6c41/build-proot.sh)。
- [ProotProcessRunner](https://github.com/newo-ether/Agora/blob/367e2552636f446a3c8fb3406219a061298b6c41/app/src/main/java/com/newoether/agora/sandbox/ProotProcessRunner.kt#L16-L44) 用普通 Android ProcessBuilder 启动 PRoot，绑定根目录、共享 home、整个 /dev、/proc、/sys，以及用户选择的共享存储。它使用真实 PRoot 的 loader 参数和 `--kill-on-exit`。JNI 是 [native 库提取占位入口](https://github.com/newo-ether/Agora/blob/367e2552636f446a3c8fb3406219a061298b6c41/app/src/main/cpp/proot_jni.cpp#L4-L16)。
- [ProotRootfsInstaller](https://github.com/newo-ether/Agora/blob/367e2552636f446a3c8fb3406219a061298b6c41/app/src/main/java/com/newoether/agora/sandbox/ProotRootfsInstaller.kt#L34-L65) 验证下载 SHA-256 后解包，支持取消以及暂存恢复。当前根目录选择包括 Alpine 3.21.0、Debian 和 Ubuntu，见 [发行版来源](https://github.com/newo-ether/Agora/blob/367e2552636f446a3c8fb3406219a061298b6c41/app/src/main/java/com/newoether/agora/sandbox/ProotRootfsInstaller.kt#L420-L431)。MiniRP 已有自己的固定 Alpine 3.25.1 镜像，无需采用 Agora 的镜像版本。
- [ProotSandboxManager](https://github.com/newo-ether/Agora/blob/367e2552636f446a3c8fb3406219a061298b6c41/app/src/main/java/com/newoether/agora/sandbox/ProotSandboxManager.kt#L41-L88) 对共享文件树及安装操作加锁。多发行版各有根目录，但共用一个 home。其 [SandboxJobStore](https://github.com/newo-ether/Agora/blob/367e2552636f446a3c8fb3406219a061298b6c41/app/src/main/java/com/newoether/agora/sandbox/SandboxJobStore.kt) 维护任务、输出、取消和恢复。
- [SandboxProcessRunner](https://github.com/newo-ether/Agora/blob/367e2552636f446a3c8fb3406219a061298b6c41/app/src/main/java/com/newoether/agora/sandbox/SandboxProcessRunner.kt#L146-L160) 在超时或取消时使用正常 destroy，最多等两秒后 destroyForcibly。其 [进程身份恢复](https://github.com/newo-ether/Agora/blob/367e2552636f446a3c8fb3406219a061298b6c41/app/src/main/java/com/newoether/agora/sandbox/ProotProcessRunner.kt#L47-L59) 复核 PID 及启动身份和可执行文件。MiniRP 仍单独验证分离进程组的后台任务、停止、冻结及等待所有后代退出。

## MiniRP 可采用的部分

使用同一类 Termux PRoot NDK 构建与 APK 内原生 ELF 启动路径，无需另建 Linux 兼容层。参考 Agora 的输出限额、取消、可信下载、事务式根目录准备与恢复设计。MiniRP 每个运行使用独立根目录、工作区、临时目录及可信进程控制目录，保留原 ext4 检查点，通过固定原生启动接口构造参数和环境，并关闭多余继承 FD。工作文件不导出到共享 Android 存储。

Agora 的 [安全边界说明](https://github.com/newo-ether/Agora/blob/367e2552636f446a3c8fb3406219a061298b6c41/docs/en/sandbox.md#L19-L33) 明确其 Linux 命令拥有应用已授予的权限，且各发行版共享一个 home。普通同 UID PRoot 仍共用 Android 系统身份、宿主内核及网络。其路径转换、任务锁与独立目录用于正常操作隔离，不是能够证明任意不可信代码无权读取同 UID 其他数据的内核边界。MiniRP 保留 QEMU 虚拟机供此类任务使用，PRoot 由用户在本机明确选择。

补充候选 [fake-chroot-ng](https://github.com/sylirre/fake-chroot-ng) 使用同地址空间 seccomp/SIGSYS 处理器和 ELF loader，官方威胁模型仅防误操作；[gvisor-android](https://github.com/RohitKushvaha01/gvisor-android) 的官方仓库明确 Android 移植禁用了大部分隔离层。两者均没有为本项目证明更强权限边界。
