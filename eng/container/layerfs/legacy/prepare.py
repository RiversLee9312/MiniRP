#!/usr/bin/env python3
"""Narrow, version-checked integration into the pinned upstream checker."""
from pathlib import Path
import shutil
import sys

source = Path(sys.argv[1])
if not source.is_dir():
    raise SystemExit("Expected extracted e2fsprogs source")
converter = Path(__file__).with_name("convert.c")

def edit(name, before, after, count=1):
    path = source / name
    data = path.read_text(encoding="utf-8")
    if data.count(before) != count:
        raise SystemExit(f"Unexpected upstream source: {name}")
    path.write_text(data.replace(before, after), encoding="utf-8")

edit("e2fsck/unix.c", "int main (int argc, char *argv[])",
     "int minirp_verified_fsck(int argc, char *argv[])")
edit("e2fsck/unix.c", '#include "e2fsck.h"', '#include "e2fsck.h"\nextern io_manager minirp_migration_io;')
edit("e2fsck/unix.c", "profile_init(config_fn, &ctx->profile);", "profile_init(NULL, &ctx->profile);")
# Include the alternate-superblock path and the normal default. The original
# ext2 I/O manager is never allowed to open the source for journal writes.
edit("e2fsck/unix.c", "unix_io_manager", "minirp_migration_io", count=3)
edit("e2fsck/journal.c", '#include "jfs_user.h"', '#include "jfs_user.h"\nextern io_manager minirp_migration_io;')
edit("e2fsck/journal.c", "unix_io_manager", "minirp_migration_io")
edit("e2fsck/problem.c",
     "if (!(ptr->flags & PR_CONFIG)) {",
     """/* Only ordinary journal replay and removal of a verified-empty
         * orphan-present flag are allowed in the private migration view.
         * Any repair request concerning actual user data fails closed. */
        if (ptr->prompt != PROMPT_NONE && !(ptr->flags & PR_NOT_A_FIX) &&
            code != PR_0_JOURNAL_RUN && code != PR_0_JOURNAL_RUN_DEFAULT &&
            code != PR_6_ORPHAN_PRESENT_CLEAN_FILE) {
                fprintf(stderr, "Legacy filesystem requires repair (0x%x).\\n", code);
                exit(4);
        }
        if (!(ptr->flags & PR_CONFIG)) {""")
edit("e2fsck/Makefile.in", "OBJS= unix.o ", "OBJS= minirp_legacy.o unix.o ")
# The Win32 build has the upstream ext2fs disk format code, but not POSIX
# signal delivery. Preserve ordinary CRT cancellation and fatal error status.
edit("e2fsck/unix.c", '#include "config.h"',
     '#include "config.h"\n#ifdef _WIN32\n#ifndef NAME_MAX\n#define NAME_MAX 255\n#endif\n#endif')
edit("e2fsck/unix.c", "#ifdef HAVE_SIGNAL_H\n\tstruct sigaction\tsa;",
     "#if defined(HAVE_SIGNAL_H) && !defined(_WIN32)\n\tstruct sigaction\tsa;")
edit("e2fsck/unix.c", "#ifdef HAVE_SIGNAL_H\n\t/*\n\t * Set up signal action",
     "#ifdef _WIN32\n\tsignal(SIGINT, signal_cancel);\n\tsignal(SIGTERM, signal_cancel);\n#elif defined(HAVE_SIGNAL_H)\n\t/*\n\t * Set up signal action")
edit("e2fsck/sigcatcher.c", '#include "e2fsck.h"',
     """#include "e2fsck.h"
#ifdef _WIN32
static void migration_fatal_signal(int signal_number) {
    (void)signal_number;
    _Exit(FSCK_ERROR);
}
void sigcatcher_setup(void) {
    signal(SIGABRT, migration_fatal_signal);
    signal(SIGFPE, migration_fatal_signal);
    signal(SIGILL, migration_fatal_signal);
    signal(SIGSEGV, migration_fatal_signal);
}
#else""")
with (source / "e2fsck/sigcatcher.c").open("a", encoding="utf-8") as file:
    file.write("\n#endif /* _WIN32 */\n")
edit("e2fsck/pass5.c", "#include <sys/ioctl.h>", "#ifdef HAVE_SYS_IOCTL_H\n#include <sys/ioctl.h>\n#endif")
edit("e2fsck/util.c", "#include <sys/resource.h>", "#ifdef HAVE_SYS_RESOURCE_H\n#include <sys/resource.h>\n#endif")
edit("e2fsck/e2fsck.h", "#define RESOURCE_TRACK", "#ifndef _WIN32\n#define RESOURCE_TRACK\n#endif")
for filename in ("ehandler.c", "problem.c", "message.c"):
    edit(f"e2fsck/{filename}", "#include <termios.h>", "#ifndef _WIN32\n#include <termios.h>\n#endif")
edit("e2fsck/ehandler.c", "#include <sys/resource.h>", "#ifdef HAVE_SYS_RESOURCE_H\n#include <sys/resource.h>\n#endif")
edit("e2fsck/logfile.c", '#include "e2fsck.h"',
     '#include "e2fsck.h"\n#ifdef _WIN32\nvoid set_up_logging(e2fsck_t ctx) { (void)ctx; }\n#else')
with (source / "e2fsck/logfile.c").open("a", encoding="utf-8") as file:
    file.write("\n#endif /* _WIN32 */\n")
edit("lib/support/sort_r.h", "defined __MINGW32__ || defined __GLIBC__", "defined __GLIBC__")
edit("e2fsck/unix.c", 'fd = open("/dev/null", O_RDWR);', '#ifdef _WIN32\n        fd = open("NUL", O_RDWR);\n#else\n        fd = open("/dev/null", O_RDWR);\n#endif')
shutil.copyfile(converter, source / "e2fsck/minirp_legacy.c")
