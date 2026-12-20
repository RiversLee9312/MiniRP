# MiniRP Alpine ARM64 guest corresponding source

Android ARM64, Windows x64, Linux x64 and macOS ARM64 share the Alpine Linux
3.25 AArch64 userland. Desktop QEMU uses the included kernel, initrd and
SquashFS; Android PRoot uses the userland extracted from the SquashFS.
Match the installed desktop image against image.sha256. The actual APK package database is recorded in
alpine-packages.tsv, including package licenses, source origins and exact
aports revisions.

The source directories contain each pinned aports recipe and revision,
including local source files, build configuration and patches. GPL, LGPL
and MPL corresponding upstream sources are included. Unmodified independent
sources under permissive licenses can be fetched from the exact URLs in
upstream.json and verified against the recorded APKBUILD SHA-512 sums.

To rebuild a distribution package, extract its recipe.tar.gz and enter
the directory containing APKBUILD on an AArch64 Alpine build host. Install
alpine-sdk and the listed build dependencies, configure the abuild user,
provide the verified upstream source files through SRCDEST and run abuild.
See https://wiki.alpinelinux.org/wiki/Creating_an_Alpine_package.
The linux-lts recipe contains the configuration for the linux-virt kernel.

To assemble MiniRP's guest, run eng/container/build-image.sh with an empty
output directory. Use an AArch64 Linux builder, or an x64 Linux builder
with a compatible AArch64 user emulator in a dedicated build namespace
so the target programs can execute in the build chroot. To reconstruct
the recorded image, use a verified Alpine package repository snapshot
matching the inventory. The current online v3.25 repositories may advance.
The included build-musl.sh applies the recorded musl patches and changes
the default pthread stack to 8 MiB. The compiler runtime license and
precise GCC source reference are in musl-compiler-runtime-notice.txt.

The included build-9p-module.sh reconstructs the pinned Alpine 9p module and
compiles workspace-gate.c with the matching Alpine AArch64 compiler and musl.
The gate's source checksum is recorded in workspace-gate-source.sha256.
The guest stores ordinary workspace files in a persistent directory backed by
LayerFS history. The archive contains the MiniRP guest protocol, boot and
image build scripts and checksums. No workspace disks or user data are needed
to rebuild the guest.
