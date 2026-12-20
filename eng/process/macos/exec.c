// Restore the POSIX close-on-exec behavior in explicitly enabled compatibility builds.
#include <errno.h>
#include <fcntl.h>
#include <libproc.h>
#include <limits.h>
#include <stdio.h>
#include <stdlib.h>
#include <unistd.h>

static int close_exec_descriptors(void) {
    const int padding = 16 * (int)sizeof(struct proc_fdinfo);
    int size = proc_pidinfo(getpid(), PROC_PIDLISTFDS, 0, NULL, 0);
    if (size <= 0 || size > INT_MAX - padding) return -1;
    int capacity = size + padding;
    struct proc_fdinfo *entries = NULL;
    for (;;) {
        struct proc_fdinfo *buffer = realloc(entries, (size_t)capacity);
        if (!buffer) { free(entries); return -1; }
        entries = buffer;
        size = proc_pidinfo(getpid(), PROC_PIDLISTFDS, 0, entries, capacity);
        if (size <= 0 || size % (int)sizeof(*entries) != 0 || size > capacity) {
            free(entries);
            return -1;
        }
        if (size < capacity) break;
        if (capacity > INT_MAX / 2) { free(entries); return -1; }
        capacity *= 2;
    }

    for (int i = 0; i < size / (int)sizeof(*entries); ++i) {
        int fd = entries[i].proc_fd;
        if (fd < 3) continue;
        // The runtime and loader may have already retired a descriptor from the snapshot.
        // Close only descriptors that were explicitly marked to be closed during exec.
        int flags;
        do { flags = fcntl(fd, F_GETFD); } while (flags < 0 && errno == EINTR);
        if (flags < 0 && errno == EBADF) continue;
        if (flags < 0 || ((flags & FD_CLOEXEC) && close(fd) != 0 && errno != EBADF)) {
            free(entries);
            return -1;
        }
    }
    free(entries);
    return 0;
}

int main(int argc, char **argv) {
    if (argc < 2 || argv[1][0] != '/') {
        fputs("MiniRP requires an absolute tool path.\n", stderr);
        return 64;
    }
    if (close_exec_descriptors() != 0) {
        fputs("MiniRP could not close inherited descriptors.\n", stderr);
        return 125;
    }
    // Keep the target in the same process, preserving its original stdio, environment,
    // argument boundaries, PID, wait status and signal/cancellation behavior.
    execv(argv[1], argv + 1);
    int error = errno;
    fputs("MiniRP could not execute the selected tool.\n", stderr);
    return error == ENOENT ? 127 : 126;
}
