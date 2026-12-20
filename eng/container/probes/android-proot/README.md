# Android PRoot 隔离能力实验

本目录记录正式接入之前的独立合成 QA 和相关源码研究。伴随 APK 仅用于复验；正式单 APK PRoot 后端现位于 [eng/container/proot](../../proot/README.md)，并复用本目录的上游签名下载校验工具。Android 设置默认 QEMU，可显式选择 PRoot 执行可信工作负载。当前正式实现与真机验收见该构建指南。

[研究综述](RESEARCH.md) 汇集前期结果及强隔离的边界，[Agora 源码参考](AGORA.md) 记录现成 Termux PRoot 运行路径。以下未修补 PRoot 的时间和故障数据均为历史实验口径。

## 前期实测环境与来源

Android ARM64 真机的普通机主用户，测试 APK 为 `com.minichat.app.qa.prootprobe`，targetSdk 36，独立应用 UID，不申请任何 Android 权限。测试应用中没有用户配置、凭据或真实工作区。两个隔离服务使用正常 `Context.bindIsolatedService` 创建不同 UID。

锁定 Termux PRoot `5.1.107.105`、libtalloc `2.6.0`、libandroid-shmem `0.7`。`fetch-upstream.py` 取得 Termux 官方 `termux-autobuilds.gpg` 并核对指纹 `CC72CF8BA7DBFA0182877D045A897D96E57CF20C`，验证签名 `InRelease` 后再检查对应 `Packages.gz`、目标架构、版本和三个 `.deb` 的长度与 SHA256。PRoot 对应源 v5.1.107.105 ZIP SHA256 为 `d41ccba799f2998b19f13b89cf1bcc756cdd1f264f8d74f41fbf6bcf77990971`，与官方配方一致。已验证的原始输入缓存应保留。若远程旧包下架，使用保存的原始签名索引和原件；升级版本须重新锁定并复验。

- [Termux PRoot 官方构建配方](https://github.com/termux/termux-packages/blob/master/packages/proot/build.sh)
- [Termux PRoot 5.1.107.105 对应源码](https://github.com/termux/proot/tree/v5.1.107.105)
- [Termux PRoot-Distro 固定版本说明](https://github.com/termux/proot-distro/blob/97fca3bf73e4ffcb96ee7b4e25dc6560d95bdf72/README.md)

## 已核对的 PRoot 实现与可复用机制

以下均使用实际测试的 Termux fork `v5.1.107.105`，并以固定 PRoot-Distro commit `97fca3bf73e4ffcb96ee7b4e25dc6560d95bdf72` 核对包装器行为。

| 选项或机制 | 可以复用的行为与当前边界 |
| --- | --- |
| `--rootfs`、显式 `--bind`、包装器 `--isolated`/`--minimal` | 限制正常可见的路径及继承环境。`--isolated` 省略常见 Android 主机目录绑定，`--minimal` 进一步减少绑定，但仍包含 `/dev`、`/proc`、`/sys`。这些选项基于路径重写，不建立内核安全边界。本实验仅绑定合成 workspace 与 `/dev/null`、`/dev/zero`、`/dev/urandom`，显式清空父环境。常规 `-R`/`-S` alias 会额外绑定主机常用目录（包括 `$HOME`），不直接用于 MiniRP 工作容器。 |
| `--change-id 1000:1000` | 实际验证客体所看到的 UID/GID 值与现有 shell 接口相同。真正的 OS 访问检查仍按 Android UID 与 SELinux 实施，不能以 fake-root 或 fake-id 代替实际权限。 |
| `--kill-on-exit` | 官方实现仅在标记的 tracee 终止时终止已记录 tracee，并非通用外部取消信号。已实测的同进程组 SIGTERM 可取消普通前台任务，分离 session 后台的 SIGQUIT 对照仍失败。后续必须验证正常信号初始化及内核/全树停止语义。 |
| `--link2symlink` 和 `PROOT_L2S_DIR` | 解决 Android 普通文件系统中 hardlink 创建受 SELinux 限制的兼容问题。当前源码明确使用打开的 backing 目录 FD 与 `O_NOFOLLOW`，避免重复按目录名解析；符号链接内部仍记录 backing 目录的绝对主机路径。可用于受控 disposable rootfs 的 hardlink 逻辑，但不能直接保存这些内部链接到可携带的 Linux checkpoint，须将同一内容组重新映射真实 ext4 inode、核验迁移和 rename/unlink。也不为没有实际可写/可打开目录的 isolated UID 提供 rootfs。 |
| `--sysvipc`、`--ashmem-memfd` | 提供 System V IPC 与部分 Android shared memory 兼容语义。前者为 PRoot 实例内模拟对象隔离，不能等同内核 IPC、PID、网络 namespace 或 cgroup 隔离。未在本轮申请新 Android 权限。 |
| `PROOT_LOADER`、`PROOT_TMP_DIR` | 精确复用官方静态 loader 的指定路径机制，真正执行 Android ARM64 原生客体。临时文件实现仍需要实际 `realpath`、`mkstemp`/可写目录；这解释了 isolated UID 虽可执行 PRoot binary、却不能直接装载真实 rootfs 的现场结果。 |
| `--kernel-release`、`-H` 等兼容选项 | 内核版本投影及隐藏内部文件是应用兼容机制，不是 Linux guest 独立内核或存储/CPU/内存的配额限制。现有 PRoot 不是 cgroup/namespace 管理器，不能声称现有 QEMU 2 GiB 限制、真正的只读根盘、虚拟设备权限或网络策略在 stock PRoot 中等价。 |

实现参考：[根路径与绑定 alias](https://github.com/termux/proot/blob/v5.1.107.105/src/cli/proot.h#L96-L137)、[退出行为](https://github.com/termux/proot/blob/v5.1.107.105/src/tracee/tracee.c#L361-L371)、[信号处理](https://github.com/termux/proot/blob/v5.1.107.105/src/tracee/event.c#L325-L361)、[身份和 hardlink/IPC 选项](https://github.com/termux/proot/blob/v5.1.107.105/src/cli/proot.h#L223-L270)、[hardlink backing 路径与 FD](https://github.com/termux/proot/blob/v5.1.107.105/src/extension/link2symlink/link2symlink.c#L109-L190)、[loader](https://github.com/termux/proot/blob/v5.1.107.105/src/execve/enter.c#L563-L586)、[临时目录](https://github.com/termux/proot/blob/v5.1.107.105/src/path/temp.c#L16-L44)、[创建临时文件](https://github.com/termux/proot/blob/v5.1.107.105/src/path/temp.c#L318-L341)。

包装器的 [Android 绑定与环境规则](https://github.com/termux/proot-distro/blob/97fca3bf73e4ffcb96ee7b4e25dc6560d95bdf72/README.md#host-bindings-termux-default-mode) 和 [限制说明](https://github.com/termux/proot-distro/blob/97fca3bf73e4ffcb96ee7b4e25dc6560d95bdf72/README.md#proot-limitations) 对上述边界有直接说明。可复用的部分是原生 CPU 执行、路径投影、受控环境和部分 syscall 兼容层。这些是前期实验确定的设计边界。后续正式实现及验证见 [原生运行时指南](../../proot/README.md)。

为了测试 Android 包管理器允许的 native 工具位置，保留原 `.deb`，在实验副本上修正 ELF 的 `.so` 依赖名和 `$ORIGIN` RUNPATH、保留原静态 PRoot loader，并以 APK native library 方式打包。未改设备 SELinux、进程权限、应用 target SDK 或任何 Android 安全配置。实验 rootfs 来自已经 SHA256 校验的正式 Alpine 3.25.1 ARM64 `root.squashfs` (`e67d6a1cf84d61cf33b97339af605ccfb033073cc150998dfb217aa908ff2edd`)。Android 解包时，唯一 `/usr/bin/zipinfo` 硬链接创建因为系统权限限制失败；仅实验包使用 tar `--hard-dereference` 将相同内容写成普通文件，正式共享镜像保持原始字节和元数据；最终 PRoot 独立根树构建也采用该兼容方式。

## 前期 stock PRoot 现场结果（Android ARM64 真机）

退出码/errno 下表中 0 代表操作成功，2 为 ENOENT，1 为 EPERM，9 为 EBADF，13 为 EACCES。两个隔离实例 UID 不同，也与普通伴随应用的 UID 不同。

| 合成操作 | 普通无权限 UID | 隔离 UID（两个实例相同） |
| --- | --- | --- |
| 打开伴随应用自身的合成文件 | 0 | 2 |
| 创建指定私有目录 | 0 | 2 |
| Binder 接收只读 FD 后读取 | 0 | 0 |
| 同一只读 FD 写入 | 9 | 9 |
| 新建 AF_INET socket | 1 | 13 |
| AF_UNIX socket | 0 | 0 |
| APK 原生目录内 ELF 启动 | 0 | 0 |
| 可写数据目录中 chmod+x ELF 启动 | 13 | 2 |
| 仅跟踪自身合成子进程的 ptrace | 0 | 0 |
| 读取该被跟踪子进程的合成内存 | 0 | 0 |
| 实际 PRoot `--version` | 103 ms，成功 | 104–105 ms，成功 |
| 实际 PRoot 装载 Alpine `/bin/sh` | 成功 | 107–108 ms，失败（rootfs-path） |

普通独立 UID 真正运行 Alpine `/bin/sh`，客体显示 aarch64、UID/GID 1000，并执行以下合成工作负载（单轮实测，未做统计分布）：

| 操作 | 墙钟时间 |
| --- | ---: |
| 首次 rootfs 资产复制及解包 | 2535 ms |
| 新 PRoot 调用，shell、架构身份校验和文件写读 | 103 ms |
| Python asyncio/sqlite3/ssl/zipfile/pip/csv 导入，SQLite 实际创建、插入和提交 | 404 ms |
| 新 PRoot 调用重新打开 SQLite 并校验持久值 | 204 ms |
| 另一逻辑工作目录写入，原目录文件保持 | 104 ms |

普通伴随 UID 仍可直接访问其两份工作目录。这证明 PRoot 路径投影不构成房间安全边界。stock PRoot 在隔离服务内启动自身成功，但不能读取伴随应用或主应用的实际 rootfs 路径，也不能自行创建必要的临时目录。真实数据访问限制由 Android 独立 UID 与 SELinux 实施。

取消对照：stock PRoot `--kill-on-exit` 加 `Process.destroy()` 对 tracer 的 SIGTERM 延迟约 4108 ms，原本应取消的后台工作实际完成。随后使用自有 launcher 创建独立进程组并确认 PGID 等于已知 child PID，普通同组 POSIX SIGTERM 100 ms 退出，已写入文件 retained、迟到写入不存在，成功。正常 `setsid` 后台 job 的 tracer SIGQUIT 对照仍延迟约 4002 ms 且迟到写入实际发生，不能宣称完整进程树取消。上述结果来自当时已签名 APK v4 `D549D3B2F61DA13A4DCC64803A491CF90B655BA6E5D69F888F46B168128573D9` 与 v6 `33938FABAEAFD8A6BE390649B824691CFEC761E69776DFE47A8A2C3DCD5B`。

该历史实验之后追加了 launcher 的信号 mask 诊断。正式实现随后采用 `PTRACE_O_EXITKILL`、subreaper、独立控制通道和按执行追踪的取消，分别验证了普通与独立 session 后台命令的终止，并验证取消后没有迟到写入。官方未修补 PRoot 的旧故障数据仍用于解释这些修复。

### 对照真实 QEMU 工作负载

正式 Android ARM64 QEMU 已通过实际 room/preset 双工作容器和旧 Windows x86 ext4 检查点恢复、并行分支、网络、后台和超时输出回归。此前真实双 VM 的生产宿主用例 42.46 s（含两个工作容器完整生命周期、文件和 Python 测试）。这个总体耗时与上面的 PRoot 单次命令不等价，不能计算准确加速倍率。

另有显式启用的目标测试 `ContainerBackendTimingProbe.qemuGuestShellSqliteAndReopenTiming`，使用实际 Android `ContainerHost`、正式已验镜像、QEMU 参数和 guest mailbox，采用与上述 PRoot 相同的三个命令，分开测 QEMU 启动、shell、Python/SQLite 和重新打开。命令回执包含真实 guest filesystem freeze，未计算 Core 写 checkpoint 到存储的时间。此前只完成编译的对照，后续已在正式隔离 QA APK 上分别运行 PRoot 与 QEMU 三轮同款测试。复验时可按 [当前正式命令与数据口径](../../proot/README.md) 分别选择后端；以下为 QEMU 入口：

```powershell
adb -s $Device shell am instrument -w -r `
  -e class 'com.minirp.app.ContainerBackendTimingProbe#qemuGuestShellSqliteAndReopenTiming' `
  -e containerBackendTiming true `
  com.minichat.app.qa.test/androidx.test.runner.AndroidJUnitRunner
```

其他正常测试不启用该基准。以最终同一 ARM64 镜像和对应该产品 APK 的已验证 NativeAOT/Android QA 构建作为输入。

## 工作盘安全与持久化判定

两个实际 PC 的合成 ext4 实验都保持输入原盘 SHA256，并用全新独立临时目录产生分支盘。`check-ext4-staging.py` 证实 `debugfs rdump` 后全量 `mke2fs -d` 可恢复普通字节、mode/uid/gid、符号链接及 SQLite，却丢失真实 hardlink 同一 inode、稀疏区域和 xattr。该方式不能用于不受限的正式 checkpoint 迁移。

`check-ext4-incremental.py` 配合 `ext4-edit-probe.c` 通过匹配版 libext2fs 对已核验原盘的**独立 copy**直接修改既有 inode，再增量添加分支文件；真实 e2fsck `-fn` 通过，原盘 SHA/原文件保留，两 hardlink 同一 inode 和 xattr保留，未修改的稀疏 inode/extent、符号链接 inode、SQLite inode及内容逐项一致。这项早期宿主 libext2fs 实验证明既有 inode 的增量修改可行。正式 Android 适配器后来接入了独立 staged tree、冻结同步、e2fsck 和读回验证。Android 数据树不能无损表达硬链接、扩展属性等时，正式后端仍拒绝提交。

```sh
# Linux/WSL；使用本机已验证的配套 libext2fs 和其开发头文件。
python3 eng/container/probes/android-proot/check-ext4-staging.py
cc -O2 -Wall -Wextra -Werror -I "$EXT2FS_HEADERS" \
  eng/container/probes/android-proot/ext4-edit-probe.c -l:libext2fs.so.2 \
  -o "$TEST_BUILD/ext4-edit-probe"
python3 eng/container/probes/android-proot/check-ext4-incremental.py "$TEST_BUILD/ext4-edit-probe"
```

实现时应沿用旧及当前版本 raw ext4 的权威 checkpoint。Core 对旧盘恢复到独立临时副本，验证读写、数据和元数据后才发布新引用，永久保留旧回退。若 PRoot目录中的沙箱文件系统无法表示某个 inode/hardlink/xattr/稀疏洞/权限，或无法取得一个静止且一致的文件树，拒绝提交并由 QEMU 使用旧盘。增量修改目标必须是独立且经过校验的副本，禁止直接打开原权威盘为可写，也禁止 PRoot 和 QEMU 同时打开同一工作容器。

## 历史候选方案与内核级隔离的研究边界

- **单 APK。** `isolatedProcess` + `bindIsolatedService` 真实隔离多个 UID，可授予仅特定文件已打开的只读或读写 FD，但 AOSP 明确拒绝隔离进程直接打开私有应用数据路径以及创建 AF_INET 等新 socket。stock PRoot 必须能够换写文件真实路径、打开 rootfs/工作目录并建立临时路径，因此需要重新设计受控 VFS、临时数据和网络 broker，不能直接拿一个 FD 当目录或让主应用替其执行不可信命令。主应用的权限、真实目录和密钥不能传给容器。[Android isolatedProcess](https://developer.android.com/guide/topics/manifest/service-element#isolated)；[AOSP isolated_app_all.te](https://android.googlesource.com/platform/system/sepolicy/+/refs/heads/main/private/isolated_app_all.te)；[AOSP isolated_app.te](https://android.googlesource.com/platform/system/sepolicy/+/refs/heads/main/private/isolated_app.te)。
- **可选独立伴随包。** 普通独立 UID 可保护 MiniRP 主应用数据，但该伴随 UID 内的 stock PRoot 无法保障不同 workspace 隔离、实际 read-only rootfs 或任意分离后台进程终止。若用户授权额外安装，需明确单 workspace lease、跨包签名且绑定确切调用UID/身份的受控IPC；只有该次独立数据副本可传给伴随包，无用户密钥、其他房间数据、任意 host 文件路径。另一个同时存在的 workspace 仍可由 QEMU 独立处理。绝不可让两个后端同时打开同一工作盘。
- **回收与切换。** 首先安全取消所拥有命令，等待真实全部进程停止，保留已提交工作数据，再验证并发布 checkpoint。 `ActivityManager.clearApplicationUserData()` 是标准 Android 自清接口，可擦除自己的动态应用数据，撤销运行期许可；绝不能以清数据替代正常命令取消或丢弃已提交的工作目录。若以同一个伴随 UID 进行严格串行任务切换，需宿主实际观察系统保护的 `ACTION_PACKAGE_DATA_CLEARED`、确认前一任务退出且没有后续进程仍可访问它，然后用新隔离 generation 供给另一工作区，并验证真实清除的实现语义和全部边界。该伴随 UID 自清方案保留为前期独立研究，正式单 APK PRoot 不依赖清除应用数据。[清除自身应用数据](https://developer.android.com/reference/android/app/ActivityManager#clearApplicationUserData())；[系统 data-cleared 广播](https://developer.android.com/reference/android/content/Intent#ACTION_PACKAGE_DATA_CLEARED)。
- **网络和命令。** 无权限 companion 的新 AF_INET socket 已实测拒绝；若用户接受只含普通 INTERNET permission 的额外伴随包，仍需验证实际网络/loopback与授权行为。隔离UID路径需受控网络 broker，只交付明确授权连接/FD。若要求内核级隔离，不可将该设计用于与凭据服务共享 UID 的不可信任务。最后采用的本机 PRoot 选项明确限定可信工作负载，并保留 QEMU 默认独立来宾。不得通过降低 targetSdk、root 设备、放宽 SELinux 或 Android 系统权限模拟容器能力。

## 复验步骤

本机输出放在 ignored `artifacts/proot-android-qa`。需要 Linux/WSL 的 `gpgv`、`dpkg-deb`、`unsquashfs`、`patchelf`、`tar`、`gzip`，以及实际已验证统一 ARM64 镜像。以下两个工作目录必须选择全新路径，默认只读复用已下载验证缓存。

```sh
python3 eng/container/probes/android-proot/fetch-upstream.py
MINIRP_PROOT_WORK="$PROBE_WORK" \
MINIRP_CONTAINER_IMAGE="$FINAL_ARM64_IMAGE" \
sh eng/container/probes/android-proot/prepare-proot.sh
```

Windows 使用 JDK25、Android SDK Build Tools 36.0.0、NDK 30.0.16248370。`JAVA_HOME`、`ANDROID_HOME`、`ANDROID_NDK_ROOT` 可显式指定。只为隔离测试构建与安装此伴随 APK，保持目标产品和其他设备不动。指定实际设备，确认机主用户 0，以及电量有安全余量后操作。

```powershell
& eng/container/probes/android-proot/build.ps1 -OutputName qa-pr-root
adb -s $Device install -r --user 0 artifacts/proot-android-qa/qa-pr-root/probe.apk
adb -s $Device shell am start -W -n com.minichat.app.qa.prootprobe/.ProbeActivity
adb -s $Device shell run-as com.minichat.app.qa.prootprobe cat files/capability-report.txt
```

先确认 `state=complete` 和普通合成 SQLite fixture 成功，再运行附加取消对照。该 Activity 对应前一次成功提取的**合成 QA** rootfs，另建新合成工作目录。不读取正式 MiniRP 或其他应用的数据。`-NoRootfs` 可生成不重复附带根镜像的诊断更新 APK，以减少后续传输；不得在未完成初次 rootfs 解包的全新安装上单独使用。

```powershell
adb -s $Device shell am start -W -n com.minichat.app.qa.prootprobe/.CancelActivity
adb -s $Device shell run-as com.minichat.app.qa.prootprobe cat files/cancel-report.txt
```

`ResetProbeActivity` 是独立的待验收测试入口，只允许此固定 synthetic QA package 清除它自己新增的测试目录及数据，不能接收目标应用包名，要求显式准备及确认。只有先把实验结果复制到电脑、确认该伴随包不保存用户数据、设备条件稳定后才运行。此操作会清除此伴随包的**全部测试数据**，之后需重新准备 rootfs。第一阶段记录自己新启动的合成子进程 PID；第二阶段正常自清后查看该 PID 已不存活且测试 marker 不存在。不得将它用作命令取消或正式 MiniRP 迁移入口。

```powershell
adb -s $Device shell am start -W -n com.minichat.app.qa.prootprobe/.ResetProbeActivity --es step prepare-synthetic-reset
adb -s $Device shell run-as com.minichat.app.qa.prootprobe cat files/reset-probe/child.pid
adb -s $Device shell am start -W -n com.minichat.app.qa.prootprobe/.ResetProbeActivity --es step clear-synthetic-reset --es confirm clear-synthetic-probe
adb -s $Device shell run-as com.minichat.app.qa.prootprobe test ! -e files/reset-probe/fixture
```

前期伴随 APK v6/v8 只为获得系统能力实测而构建。最终实现采用同一正式产品 APK 的本机设置和原生宿主，测试在独立 QA 安装中完成。标准入口、最终校验及对照数据见 [PRoot 原生运行时](../../proot/README.md)。
