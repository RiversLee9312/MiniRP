# Android PRoot 原生运行时

本目录构建单 APK 中唯一的 Android ARM64 Linux 运行时。PRoot 使用普通应用 UID，共享 Android 内核与宿主网络（包括回环地址）。独立根目录、持久工作目录、临时区、受控路径和进程生命周期限制服务于信任的命令与已授权插件。Android 不再包含 QEMU 或运行环境切换页面。桌面端仍使用独立 QEMU 来宾。

## 来源与构建

锁定 Termux PRoot 5.1.107.105、talloc 2.6.0、libandroid-shmem 0.7。使用 [官方 PRoot fork](https://github.com/termux/proot/tree/v5.1.107.105) 和已验证的 Termux 签名软件包索引。`build-android.sh` 用真实 Android NDK r30 Bionic 工具链从相应源码构建 PRoot，复用签名软件包内匹配的 talloc 与 Android shmem 原生库。原始包及上游源码单独保留。`collect-source.py` 校验三者的源码哈希和原 Termux 构建配方 Git blob，生成独立对应源码 ZIP。

本项目的增量针对进程生命周期、真实元数据和固定宿主边界。`proot-exitkill.patch` 要求 Linux `PTRACE_O_EXITKILL`，并保护第一次 tracee 停止前的启动交接。`supervisor.c` 使用内核 subreaper 接管失去父进程的命令后代，清理结果只有在 `waitpid` 确认全部退出后才返回。常驻 worker 的独立控制 socket 根据可信宿主请求冻结、恢复和按 shell 执行取消跟踪的进程，只有等待实际停止事件后才确认冻结。正常后台工作可以继续存活于同一工作区。`proot-real-metadata.patch` 保留内核返回的权限错误。`sandbox.c` 固定同一运行目录中的三个独立子目录、最小 `/dev` 映射、启动参数和环境，并收口继承 FD。追加 seccomp 规则拒绝多种超出工作容器所需的系统操作。参见 [ptrace(2)](https://man7.org/linux/man-pages/man2/ptrace.2.html) 与 [完整研究记录](../probes/android-proot/RESEARCH.md)。

从 Linux 或 WSL 的全新独立构建目录开始：

```sh
ANDROID_NDK_ROOT="$NDK_ROOT" \
MINIRP_PROOT_WORK="$BUILD_WORK" \
MINIRP_PROOT_RUNTIME="$RUNTIME_OUTPUT" \
MINIRP_CONTAINER_IMAGE="$VERIFIED_ARM64_IMAGE" \
MINIRP_PROOT_PATCHELF="$PATCHELF" \
sh eng/container/proot/build-android.sh

python3 eng/container/proot/collect-source.py \
  --cache artifacts/proot-android-qa/upstream \
  --output "$SOURCE_ARCHIVE"
```

`RUNTIME_OUTPUT` 生成 ARM64 JNI 原生组件、`assets/proot/rootfs.tar.gz`、许可、对应源码和校验清单。APK 资源打包器将 gzip 资产作为 `proot/rootfs.tar` 提供。根文件系统来自包含 `LAYERFS_WORKSPACE` 标记的正式 Alpine ARM64 镜像。加入固定可信 worker。正常工作区使用持久文件目录，通过真实 LayerFS Commit 保存历史，冻结后增量提交。Termux link2symlink 为 Android 文件系统上实际允许的普通符号链接提供逻辑硬链接；后备文件固定于当前工作目录根，校验完整引用关系，禁止跨工作区链接、直接操作后备名称或伪造逃逸路径。异常链拒绝提交。旧 ext4 只由独立只读迁移工具导入，无常规 ext4 工作盘。

按照 [LayerFS 构建说明](../layerfs/README.md) 准备已验证 Android bridge 与旧盘只读迁移器，再生成 APK 运行时：
```sh
python3 eng/container/stage-android-layerfs.py "$VERIFIED_BRIDGE" "$VERIFIED_LEGACY_READER" "$LAYERFS_RUNTIME"
```

正式 Gradle 使用 `-Pminirp.prootRuntime=<目录> -Pminirp.layerfsRuntime=<目录>`，或 `eng/build-android.ps1 -ProotRuntime <目录> -LayerfsRuntime <目录>`。运行时校验清单须覆盖实际二进制及许可。主机端运行 `python3 eng/container/proot/check-sandbox.py` 验证固定启动目录、参数、环境和继承 FD。

## QA 入口

使用 JDK 25 与正常隔离安装参数 `-Pminirp.isolatedTest=true`。仅在 isolated QA debug 构建中传入 `-Pminirp.prootProbeRuntime=<验证后的探针目录>` 激活额外实验原生库。`libminirp_proot_sandbox_probe.so`、`libminirp_proot_seccomp_broker_probe.so`、`libminirp_proot_tracee_guard_test.so` 和 `libminirp_proot_fd_probe.so` 由同目录所附 C 源文件用 NDK API26 编译，前三项为 Android ELF PIE，最后一项为 JNI shared library。全部使用 `-Wl,-z,max-page-size=16384`，最后一项使用 `-fPIC -shared`。单独编译 `supervisor.c -DMINIRP_PROOT_TEST=1` 生成仅供合成命令直跑的 `libminirp_proot_test_exec.so`。这些探针只访问独立合成文件、目录和显式 FD。

以下原生能力、直跑与性能测试均需显式参数，不会随普通回归执行：

```powershell
adb -s $Device shell am instrument -w -r `
  -e class com.minirp.app.ProotSandboxCapabilitiesTest `
  -e prootCapabilities true `
  com.minichat.app.qa.test/androidx.test.runner.AndroidJUnitRunner

adb -s $Device shell am instrument -w -r `
  -e class com.minirp.app.ProotNativeRuntimeTest `
  -e prootNativeRuntime true `
  com.minichat.app.qa.test/androidx.test.runner.AndroidJUnitRunner

adb -s $Device shell am instrument -w -r `
  -e class com.minirp.app.ContainerBackendTimingProbe `
  -e containerBackendTiming true `
  com.minichat.app.qa.test/androidx.test.runner.AndroidJUnitRunner
```

直跑 PRoot 测试使用 QA 专用 supervisor 与实际 native libminirp_proot，检查输入目录、shell、后台任务、取消和文件完整性。正式宿主测试使用当前 PRoot-only 的 `ContainerPortabilityTest` 及 LayerFS 文件级版本、历史恢复、隔离与增量计数。

## 历史性能基线（旧 ext4 版本）

以下为迁移到 LayerFS 前双后端的历史数据。当前 Android 没有后端选择，指标不代表当前实现的新测量结果。

正式单 APK 隔离 QA 版在 Android ARM64 真机验证原生与设置 7/7，包括内核能力、FD broker、实际 tracee guard、独立 session 取消、ext4 往返和设置的导航与持久化。独立 UID 可读明确授予的只读文件 FD，但即使调整合成目录权限，Binder 也拒绝传递目录 FD。普通 UID 的 Landlock 不可用；seccomp FD 通知与实际进程限制通过对应探针验证。PRoot 仍是可信任务使用的应用级模式。

同一已安装 QA APK、同一 ARM64 Alpine 镜像及相同宿主工作负载，每个后端三轮均成功。每轮建立独立的新工作区和空工作盘，未主动清除系统缓存。下面为三轮墙钟时间的中位数：

| 测量项目 | PRoot | QEMU |
| --- | ---: | ---: |
| 宿主启动新工作区至 ready（ms） | 2717 | 13228 |
| shell 文件读写及回执（ms） | 255 | 582 |
| Python 导入、SQLite 提交及回执（ms） | 1131 | 8579 |
| 同一运行内重新打开 SQLite 并验证（ms） | 368 | 1179 |
| 完整 instrumentation 测试（s） | 16.18 | 45.378 |

启动时间从宿主 container_run 发起至 ready，不包含应用冷启动、APK 安装和先行的运行时协商。shell/SQLite 时间包含宿主真实 mailbox 回执、所需的冻结及 ext4 同步，但未经过 Core 的检查点内容去重打包到长期存储。重新打开操作为同一正在运行工作区内的新 Python 进程重新读取数据库。完整测试另外覆盖 Asset 读写、后台执行、取消与关停。此前 stock PRoot 单命令和独立伴随 APK 数据见 [历史能力实验](../probes/android-proot/README.md)，不能与上述完整测试混用。
