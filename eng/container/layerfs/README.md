# LayerFS workspace storage

MiniRP embeds the headless storage, content, history and SQLite persistence crates of [LayerFS 2.0.0](https://github.com/Ephemeral-AI-Lab/layerfs/tree/1a8d46c24de70d217fa95e510c85beb2575ecfc6) (MIT). `prepare-upstream.py` adapts local process locks, filesystem checks and history import. The upstream object format and revision IDs remain unchanged.

## Build

Use Rust nightly-2026-11-03 and its target standard library. Keep build outputs outside the source tree. `build.sh` verifies the pinned upstream archive, applies the local compatibility changes, uses the checked-in Cargo.lock and builds the stripped release.

```sh
export MINIRP_LAYERFS_BUILD="$BUILD_WORK"
sh eng/container/layerfs/build.sh --target x86_64-unknown-linux-gnu
```

Use the actual target SDK and native compiler:

| Target | Compiler and dependencies |
| --- | --- |
| Linux x64 | Native compiler, pkg-config, OpenSSL development libraries, zlib and SQLite build tooling |
| Windows x64 | Rust MSVC target, Visual C++ and Windows SDK import libraries, MSVC-compatible linker |
| macOS arm64 | Apple arm64 target with macOS 15+ deployment target, Xcode CLT and platform SDK |
| Android arm64 | Android NDK r30, aarch64-linux-android35-clang, vendored OpenSSL, `-Wl,-z,max-page-size=16384` |

Set Cargo's target linker, `CC_<target>` and `AR_<target>` when cross compiling. On Android the output is a PIE executable distributed as `libminirp_layerfs.so` in the APK native-library directory, alongside the read-only legacy converter. It must execute from the installed APK's trusted native path. On desktop copy the two executables and actual notices into the platform runtime directory. Verify the six-member SHA256SUMS with `stage-runtime.py`; package scripts accept `MINIRP_LAYERFS_RUNTIME` or Windows `-LayerfsRuntime`. Include `LayerFS-ThirdPartyLicenses.zip`, `LayerFS-source.txt`, `e2fsprogs-NOTICE.txt`, and `e2fsprogs-source.txt`. Corresponding e2fsprogs migration source is packaged independently with `legacy/package-source.py`.

For redistributable Android builds, use the pinned Cargo crate archive with `build-android-openssl.sh` under the NDK. Set `OPENSSL_NO_VENDOR=1 OPENSSL_STATIC=1`, `OPENSSL_LIB_DIR` to the returned prefix/lib and `OPENSSL_INCLUDE_DIR` to prefix/include. Rust links with `-nodefaultlibs`. The Android linker wrapper must append the official NDK `libclang_rt.builtins-aarch64-android.a` from the clang resource directory so OpenSSL outlined atomics resolve. Keep the target compiler, standard library and compiler-rt ABI consistent.

Use `cargo metadata --locked --format-version 1` and `cargo tree --locked -p minirp-layerfs --target <target> --edges normal --prefix none` inside the prepared upstream workspace to record the exact dependency inventory of the four targets listed above. `collect-licenses.py` accepts the metadata JSON, one `--target-tree` per target, the pinned toolchain's Rust documentation directory (`--rust-docs`), the original objc2 repository license (`--objc2-license`, verified by SHA-256) and `--output LayerFS-ThirdPartyLicenses.zip`. The collector has reproduced every file in the actual license ZIP byte-for-byte.

## Protocol

One JSON request on stdin, one JSON response on stdout. The trusted host supplies absolute private Store and working-directory paths, lowercase UUIDs for project, branch and index, and the complete 66-hex-character LayerFS revision ID. `inspect` returns immutable revision/tree and current branch head. `snapshot-commit` requires the expected head and commits only the frozen working tree. `materialize` applies differences from an optional previous revision; the persistent directory is reused when the host knows the revision is already current. `verify-tree` checks identity and contents using the private index. Read/write counters refer to actual payload operations.

Use `tree_format=qemu-mapped-xattr` on desktop (Darwin uses native mode_t/dev_t widths; Linux and the MiniRP Windows build use the mapped little-endian metadata). Android uses `proot-link2symlink`, including validated co-located hard link groups in the workspace root. Rootfs, working directory and temporary directory are isolated by the execution backend. The Store, indices and transferred archives remain host-private.

The Store must reside on a private local volume: ext4, XFS or Btrfs on Linux, APFS or HFS on macOS, fixed NTFS or ReFS on Windows and the app-private F2FS or ext4 volume on Android. Use a persistent local volume for `--scratch` when running `verify-runtime.py` against the real Linux or Windows CLI. The verification exercises unchanged snapshots, hardlink edits, delta restore, scoped backup and Windows metadata incompatibility rejection.

`backup`, `verify-backup` and `restore` take exact project/branch/revision/tree roots. A backup contains only the selected ancestry and referenced LayerFS graph, never the entire preset database by default. Restore checks the real immutable identities and rejects ambiguous independently evolved histories before replacing data. An explicit archive import seals the destination Store under its interprocess lock, replays the verified archive into a private same-volume copy of that sealed database, then seals and atomically publishes the candidate. Interruption leaves the live Store intact and a retry removes only the private unfinished import stage. Allow temporary disk space for the destination database and incoming archive. Ordinary commits, clean reopens and revision changes do not copy the Store. The original archive remains available. The separate legacy converter reads old ext4 snapshots for migration; ordinary workspaces do not create ext4 disks.

Names that cannot be represented safely on a target, unsupported inode types or privileged metadata are rejected. Failed imports and incomplete materialization remain recoverable from the prior immutable revision. Verify actual target behavior for permissions, hardlinks, xattrs, sparse extents, cancellation, scoped archives and interrupted commits before distribution.
