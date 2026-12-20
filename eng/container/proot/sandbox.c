#define _GNU_SOURCE
#include "sandbox.h"

#include <dirent.h>
#include <errno.h>
#include <fcntl.h>
#include <stdbool.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <sys/syscall.h>
#include <unistd.h>

static int invalid(void)
{
    errno = EINVAL;
    return -1;
}

static int join(char *output, size_t capacity, const char *prefix, const char *suffix)
{
    int length = snprintf(output, capacity, "%s%s", prefix, suffix);
    if (length < 0 || (size_t)length >= capacity) {
        errno = ENAMETOOLONG;
        return -1;
    }
    return 0;
}

static int safe_path(const char *path)
{
    if (!path || path[0] != '/' || path[1] == '\0')
        return invalid();
    /* The colon is PRoot's bind separator. Refuse control characters also
     * so that these trusted paths have unambiguous syntax. Spaces are fine. */
    for (const unsigned char *p = (const unsigned char *)path; *p; p++)
        if (*p == ':' || *p < 32 || *p == 127)
            return invalid();
    return 0;
}

static int owned_directory(const char *path, bool protect_mode)
{
    struct stat info;
    if (lstat(path, &info) < 0)
        return -1;
    if (!S_ISDIR(info.st_mode) || info.st_uid != geteuid() ||
        (protect_mode && (info.st_mode & (S_IWGRP | S_IWOTH)))) {
        errno = EACCES;
        return -1;
    }
    return 0;
}

/* The private working tree and per-run resources share a workspace parent.
 * Validate exactly these trusted bind sources. Requiring actual directories
 * and canonical paths prevents a misplaced bind source or symlink from
 * accidentally mapping some other host directory into this worker. */
static int canonical_directory(const char *input, char output[PATH_MAX], bool protect_mode)
{
    if (safe_path(input) || owned_directory(input, protect_mode) || !realpath(input, output))
        return -1;
    if (strcmp(input, output))
        return invalid();
    return 0;
}

static int executable_file(const char *path)
{
    struct stat info;
    if (lstat(path, &info) < 0)
        return -1;
    if (!S_ISREG(info.st_mode) || !(info.st_mode & S_IXUSR) ||
        (info.st_mode & (S_IWGRP | S_IWOTH))) {
        errno = EACCES;
        return -1;
    }
    return 0;
}

static int runtime_directory(char path[PATH_MAX])
{
    ssize_t length = readlink("/proc/self/exe", path, PATH_MAX - 1);
    if (length < 0)
        return -1;
    if (length == PATH_MAX - 1) {
        errno = ENAMETOOLONG;
        return -1;
    }
    path[length] = '\0';
    if (safe_path(path) || executable_file(path))
        return -1;
    char *separator = strrchr(path, '/');
    if (!separator || separator == path)
        return invalid();
    *separator = '\0';
    return 0;
}

int minirp_sandbox_prepare(minirp_sandbox_launch *launch, const char *root,
                           const char *workspace, const char *temporary)
{
    if (!launch)
        return invalid();
    memset(launch, 0, sizeof(*launch));
    if (canonical_directory(root, launch->root, true) ||
        canonical_directory(workspace, launch->workspace, false) ||
        canonical_directory(temporary, launch->temporary, true))
        return -1;

    char parent[PATH_MAX];
    strcpy(parent, launch->root);
    char *name = strrchr(parent, '/');
    if (!name || name == parent || strcmp(name + 1, "proot-root"))
        return invalid();
    *name = '\0';
    if (owned_directory(parent, true))
        return -1;

    char expected[PATH_MAX];
    if (join(expected, sizeof(expected), parent, "/guest-workspace"))
        return -1;
    if (strcmp(expected, launch->workspace))
        return invalid();
    if (join(expected, sizeof(expected), parent, "/guest-tmp"))
        return -1;
    if (strcmp(expected, launch->temporary))
        return invalid();

    char native[PATH_MAX];
    char loader[PATH_MAX];
    if (runtime_directory(native) ||
        join(launch->executable, sizeof(launch->executable), native, "/libminirp_proot.so") ||
        join(loader, sizeof(loader), native, "/libminirp_proot_loader.so") ||
        executable_file(launch->executable) || executable_file(loader) ||
        join(launch->loader_environment, sizeof(launch->loader_environment), "PROOT_LOADER=", loader) ||
        join(launch->workspace_bind, sizeof(launch->workspace_bind), launch->workspace, ":/workspace") ||
        join(launch->temporary_bind, sizeof(launch->temporary_bind), launch->temporary, ":/tmp"))
        return -1;

    /* PRoot control files are distinct from the guest's writable /tmp.
     * These are freshly created per worker and removed after it stops. */
    char control[PATH_MAX];
    if (join(control, sizeof(control), parent, "/proot-control-XXXXXX") ||
        !mkdtemp(control) ||
        join(launch->control_environment, sizeof(launch->control_environment), "PROOT_TMP_DIR=", control))
        return -1;
    if (join(launch->links_environment, sizeof(launch->links_environment), "PROOT_L2S_DIR=", launch->workspace))
        return -1;

    char *arguments[] = {
        launch->executable,
        "--kill-on-exit",
        "--link2symlink",
        "-r", launch->root,
        "-i", "1000:1000",
        "-w", "/workspace",
        "-b", launch->workspace_bind,
        "-b", launch->temporary_bind,
        "-b", "/dev/null",
        "-b", "/dev/zero",
        "-b", "/dev/random",
        "-b", "/dev/urandom",
        /* Clear tracer-specific and Android environment variables inside the
         * guest before the trusted worker reads the request from stdin. */
        "/usr/bin/env", "-i",
        "PATH=/usr/local/bin:/usr/bin:/bin",
        "HOME=/workspace",
        "USER=agent",
        "LOGNAME=agent",
        "TMPDIR=/tmp",
        "LANG=C.UTF-8",
        "LC_ALL=C.UTF-8",
        "/usr/bin/python3", "-B", "-u", "/usr/share/minirp/worker.py",
        NULL
    };
    char *environment[] = {
        launch->loader_environment,
        launch->control_environment,
        launch->links_environment,
        "PATH=/usr/local/bin:/usr/bin:/bin",
        "TMPDIR=/tmp",
        "LANG=C.UTF-8",
        NULL
    };
    _Static_assert(sizeof(arguments) <= sizeof(launch->argv), "Too many worker arguments");
    _Static_assert(sizeof(environment) <= sizeof(launch->envp), "Too many worker environment entries");
    memcpy(launch->argv, arguments, sizeof(arguments));
    memcpy(launch->envp, environment, sizeof(environment));
    return 0;
}

int minirp_sandbox_close_inherited(void)
{
#ifdef __NR_close_range
    if (syscall(__NR_close_range, 3U, ~0U, 0U) == 0)
        return 0;
    if (errno != ENOSYS && errno != EINVAL)
        return -1;
#endif
    /* Older Android kernels may lack close_range. The trusted supervisor is
     * single-threaded, so descriptor enumeration cannot race another thread. */
    DIR *directory = opendir("/proc/self/fd");
    if (!directory)
        return -1;
    int enumeration = dirfd(directory);
    int failure = 0;
    for (;;) {
        errno = 0;
        struct dirent *item = readdir(directory);
        if (!item) {
            failure = errno;
            break;
        }
        char *end;
        errno = 0;
        long fd = strtol(item->d_name, &end, 10);
        if (!errno && *item->d_name && !*end && fd >= 3 && fd <= INT_MAX && fd != enumeration)
            (void)close((int)fd);
    }
    if (closedir(directory) < 0 && !failure)
        failure = errno;
    if (failure) {
        errno = failure;
        return -1;
    }
    return 0;
}
