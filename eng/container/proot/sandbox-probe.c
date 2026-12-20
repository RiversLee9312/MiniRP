#define _GNU_SOURCE
#include <errno.h>
#include <fcntl.h>
#include <linux/audit.h>
#include <linux/filter.h>
#include <linux/landlock.h>
#include <linux/seccomp.h>
#include <sched.h>
#include <stddef.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <sys/prctl.h>
#include <sys/stat.h>
#include <sys/syscall.h>
#include <sys/wait.h>
#include <unistd.h>

#ifndef LANDLOCK_ACCESS_FS_TRUNCATE
#define LANDLOCK_ACCESS_FS_TRUNCATE (1ULL << 14)
#endif

static int write_fixture(int dir, const char *name)
{
    int fd = openat(dir, name, O_WRONLY | O_CREAT | O_EXCL | O_CLOEXEC, 0600);
    if (fd < 0)
        return -1;
    int ok = write(fd, "fixture", 7) == 7;
    close(fd);
    return ok ? 0 : -1;
}

static int try_open(int dir, const char *name, int flags)
{
    int fd = openat(dir, name, flags | O_CLOEXEC);
    int e = fd < 0 ? errno : 0;
    if (fd >= 0)
        close(fd);
    return e;
}

static int landlock_test(const char *allowed, const char *other)
{
    errno = 0;
    long abi = syscall(__NR_landlock_create_ruleset, NULL, 0,
                       LANDLOCK_CREATE_RULESET_VERSION);
    printf("LANDLOCK_ABI=%ld errno=%d\n", abi, abi < 0 ? errno : 0);
    if (abi < 1)
        return 3;

    int a = open(allowed, O_PATH | O_DIRECTORY | O_CLOEXEC);
    int b = open(other, O_PATH | O_DIRECTORY | O_CLOEXEC);
    if (a < 0 || b < 0) {
        perror("open probe dirs");
        return 1;
    }
    struct stat ainfo, binfo;
    if (fstat(a, &ainfo) || fstat(b, &binfo) ||
        (ainfo.st_dev == binfo.st_dev && ainfo.st_ino == binfo.st_ino))
        return 1;
    if (write_fixture(a, "allowed-probe") || write_fixture(b, "outside-probe"))
        return 1;

    /* Use a deliberate subset of access rights in this capabilities probe.
       Real restrictions must handle every required right and fail closed. */
    uint64_t handled = LANDLOCK_ACCESS_FS_READ_FILE | LANDLOCK_ACCESS_FS_WRITE_FILE |
                       LANDLOCK_ACCESS_FS_READ_DIR;
    if (abi >= 3)
        handled |= LANDLOCK_ACCESS_FS_TRUNCATE;
    struct landlock_ruleset_attr rule = { .handled_access_fs = handled };
    int rs = (int)syscall(__NR_landlock_create_ruleset, &rule, sizeof(rule), 0);
    if (rs < 0) {
        perror("create ruleset");
        return 1;
    }
    struct landlock_path_beneath_attr path = {
        .allowed_access = handled,
        .parent_fd = a
    };
    if (syscall(__NR_landlock_add_rule, rs, LANDLOCK_RULE_PATH_BENEATH, &path, 0) ||
        prctl(PR_SET_NO_NEW_PRIVS, 1, 0, 0, 0) ||
        syscall(__NR_landlock_restrict_self, rs, 0)) {
        perror("enforce ruleset");
        return 1;
    }
    close(rs);
    int allowed_read = try_open(a, "allowed-probe", O_RDONLY);
    int allowed_write = try_open(a, "allowed-probe", O_WRONLY);
    int denied_read = try_open(b, "outside-probe", O_RDONLY);
    int denied_write = try_open(b, "outside-probe", O_WRONLY);
    printf("LANDLOCK_ACCESS allowed_read=%d allowed_write=%d outside_read=%d outside_write=%d\n",
           allowed_read, allowed_write, denied_read, denied_write);
    close(a);
    close(b);
    if (allowed_read || allowed_write || denied_read != EACCES || denied_write != EACCES)
        return 1;
    puts("LANDLOCK_PATH_RESTRICTION_PASS");
    return 0;
}

static int seccomp_test(void)
{
    errno = 0;
    int old_mode = prctl(PR_GET_SECCOMP);
    printf("BASE_SECCOMP_MODE=%d errno=%d\n", old_mode, old_mode < 0 ? errno : 0);
    if (prctl(PR_SET_NO_NEW_PRIVS, 1, 0, 0, 0)) {
        perror("PR_SET_NO_NEW_PRIVS");
        return 1;
    }
    struct sock_filter insns[] = {
        BPF_STMT(BPF_LD | BPF_W | BPF_ABS, offsetof(struct seccomp_data, nr)),
        BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, __NR_getppid, 0, 1),
        BPF_STMT(BPF_RET | BPF_K, SECCOMP_RET_ERRNO | EPERM),
        BPF_STMT(BPF_RET | BPF_K, SECCOMP_RET_ALLOW)
    };
    struct sock_fprog program = {
        .len = (unsigned short)(sizeof(insns) / sizeof(insns[0])), .filter = insns
    };
    if (prctl(PR_SET_SECCOMP, SECCOMP_MODE_FILTER, &program)) {
        perror("add seccomp filter");
        return 1;
    }
    errno = 0;
    long rc = syscall(__NR_getppid);
    printf("SECCOMP_ADD_FILTER getppid=%ld errno=%d\n", rc, errno);
    return rc == -1 && errno == EPERM ? 0 : 1;
}

static int close_range_test(void)
{
#ifdef __NR_close_range
    int fd = open("/dev/null", O_RDONLY | O_CLOEXEC);
    if (fd < 3)
        return 1;
    errno = 0;
    long result = syscall(__NR_close_range, 3U, ~0U, 0U);
    int error = result < 0 ? errno : 0;
    errno = 0;
    int is_closed = fcntl(fd, F_GETFD) < 0 && errno == EBADF;
    printf("CLOSE_RANGE r=%ld errno=%d closed=%d\n", result, error, is_closed);
    return result == 0 && is_closed ? 0 : 3;
#else
    puts("CLOSE_RANGE unavailable at compile time");
    return 3;
#endif
}

static int pidfd_test(void)
{
#ifdef __NR_pidfd_open
    errno = 0;
    int fd = (int)syscall(__NR_pidfd_open, getpid(), 0);
    printf("PIDFD_OPEN supported=%d errno=%d\n", fd >= 0, fd < 0 ? errno : 0);
    if (fd >= 0) {
        close(fd);
        return 0;
    }
#endif
    return 3;
}

static int namespace_test(void)
{
    /* No UID mapping, mounts, or change to an existing namespace. This child
       only checks if creation of a new user namespace is supported. */
    errno = 0;
    int result = unshare(CLONE_NEWUSER);
    printf("USER_NAMESPACE r=%d errno=%d\n", result, result < 0 ? errno : 0);
    return result == 0 ? 0 : 3;
}

static int notification_test(void)
{
#ifdef __NR_seccomp
    uint32_t action = SECCOMP_RET_USER_NOTIF;
    errno = 0;
    long result = syscall(__NR_seccomp, SECCOMP_GET_ACTION_AVAIL, 0, &action);
    printf("SECCOMP_USER_NOTIF_AVAILABLE r=%ld errno=%d\n", result, result < 0 ? errno : 0);
    return result == 0 ? 0 : 3;
#else
    return 3;
#endif
}

static int run_case(const char *label, int which, const char *allowed, const char *other)
{
    pid_t child = fork();
    if (child < 0) {
        perror("fork probe");
        return 1;
    }
    if (child == 0) {
        int rc;
        if (which == 0)
            rc = landlock_test(allowed, other);
        else if (which == 1)
            rc = seccomp_test();
        else if (which == 2)
            rc = close_range_test();
        else if (which == 3)
            rc = pidfd_test();
        else if (which == 4)
            rc = namespace_test();
        else
            rc = notification_test();
        _exit(rc);
    }
    int status;
    while (waitpid(child, &status, 0) < 0) {
        if (errno != EINTR)
            return 1;
    }
    if (WIFSIGNALED(status))
        printf("CASE %s signal=%d\n", label, WTERMSIG(status));
    else
        printf("CASE %s exit=%d\n", label, WEXITSTATUS(status));
    return 0;
}

int main(int argc, char **argv)
{
    if (argc != 3) {
        fprintf(stderr, "Usage: sandbox-probe <new scratch allowed directory> <new scratch outside directory>\n");
        return 2;
    }
    setvbuf(stdout, NULL, _IONBF, 0);
    return run_case("landlock", 0, argv[1], argv[2]) ||
           run_case("seccomp", 1, argv[1], argv[2]) ||
           run_case("close_range", 2, argv[1], argv[2]) ||
           run_case("pidfd", 3, argv[1], argv[2]) ||
           run_case("user_namespace", 4, argv[1], argv[2]) ||
           run_case("seccomp_notification", 5, argv[1], argv[2]);
}

