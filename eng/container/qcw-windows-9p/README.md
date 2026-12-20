# QEMU Windows host VirtFS

These upstream GPL patches are from QCW's exact [83ee417adfe182ba374c1aab30f19fd62bf5d73b revision](https://github.com/arixmkii/qcw/tree/83ee417adfe182ba374c1aab30f19fd62bf5d73b/patches/qemu) for QEMU 11.1.4.

| Patch | SHA-256 |
| --- | --- |
| 0001 | 898fb0ef20b7cab7568e513429ec7be0df6c5b03300cf648b60ed3ead29b0143 |
| 0002 | 72cd0999aeed72b8d98b29bf9eb64edb2cadb2044fce21d8fe0ce4331c8bb0e8 |
| 0003 | 5610b0ad975ee9f5799c1a51008d999f178e53f112b584962f80aa532e8c30f0 |

MiniRP applies these in order, followed by its `qemu-windows-9p-fixes.patch`. The changes belong to the Windows VirtFS runtime: use canonical local NTFS paths and UTF-16 Win32 file APIs, preserve mapped-xattr ADS metadata with explicit fixed widths, return actual errors, preserve hardlinks and sparse files, and use full native identities and 100ns file times. Virtual symlinks are represented by mapped metadata plus file contents. Native reparse points and guest alternate-stream path syntax are refused. The QEMU guest has only its own shared working tree; the Store and other working directories are outside the export.

Use `sh eng/container/build-qemu.sh windows <verified-QEMU-source> <build-directory>` with MinGW-w64 and the matching dependencies. Verify the actual QEMU binary, recursive DLL closure and full guest `verify-layerfs-guest.py` before packaging. Do not replace this runtime with a binary that lacks the patched VirtFS backend.
