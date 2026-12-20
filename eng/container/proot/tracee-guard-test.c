#define _GNU_SOURCE
#include "proot-tracee-guard.h"
#include <pthread.h>
#include <signal.h>
#include <stdio.h>
#include <sys/syscall.h>
#include <sys/wait.h>
#include <unistd.h>

struct probe {
    const char *name;
    int expected;
};

static const struct probe probes[] = {
    {"clone3", ENOSYS}, {"clone_untraced", EPERM}, {"unshare", EPERM},
    {"pidfd_open", EPERM}, {"process_vm_readv", EPERM},
    {"io_uring_setup", ENOSYS}, {"io_setup", ENOSYS}
};

static long invoke(size_t index)
{
    switch (index) {
    case 0:
        return syscall(__NR_clone3, NULL, 0);
    case 1:
        /* CLONE_SIGHAND without CLONE_VM is invalid. Neither the baseline
         * nor a broken guard should accidentally create another task. */
        return syscall(__NR_clone, CLONE_UNTRACED | CLONE_SIGHAND | SIGCHLD, 0, 0, 0, 0);
    case 2:
        return syscall(__NR_unshare, 0);
    case 3: {
        long fd = syscall(__NR_pidfd_open, getpid(), 0);
        if (fd >= 0)
            close((int)fd);
        return fd;
    }
    case 4:
        return syscall(__NR_process_vm_readv, getpid(), NULL, 0, NULL, 0, 0);
    case 5:
        return syscall(__NR_io_uring_setup, 0, NULL);
    case 6:
        return syscall(__NR_io_setup, 0, NULL);
    default:
        return -1;
    }
}

static int wait_child(pid_t child)
{
    int status;
    if (waitpid(child, &status, 0) != child)
        return -1;
    if (WIFSIGNALED(status))
        return 128 + WTERMSIG(status);
    return WIFEXITED(status) ? WEXITSTATUS(status) : -1;
}

static int run_case(size_t index, int guarded)
{
    pid_t child = fork();
    if (child < 0)
        return -1;
    if (child == 0) {
        if (guarded && minirp_tracee_guard()) {
            perror("minirp_tracee_guard");
            _exit(125);
        }
        errno = 0;
        long result = invoke(index);
        int error = errno;
        printf("GUARD_PROBE %s %s result=%ld errno=%d\n", probes[index].name,
               guarded ? "guarded" : "baseline", result, error);
        _exit(!guarded || (result == -1 && error == probes[index].expected) ? 0 : 1);
    }
    return wait_child(child);
}

static void *thread_test(void *value)
{
    return value;
}

static int positive(void)
{
    if (minirp_tracee_guard()) {
        perror("minirp_tracee_guard");
        return 1;
    }
    pthread_t thread;
    int marker = 42;
    void *returned = NULL;
    if (pthread_create(&thread, NULL, thread_test, &marker) ||
        pthread_join(thread, &returned) || returned != &marker)
        return 1;
    pid_t child = fork();
    if (child < 0)
        return 1;
    if (child == 0)
        _exit(0);
    if (wait_child(child) != 0)
        return 1;
    puts("GUARD ordinary pthread/fork PASS");
    return 0;
}

int main(void)
{
    setvbuf(stdout, NULL, _IONBF, 0);
    size_t enforced = 0, android_traps = 0;
    for (size_t index = 0; index < sizeof(probes) / sizeof(probes[0]); index++) {
        int baseline = run_case(index, 0);
        int guarded = run_case(index, 1);
        printf("GUARD_STATUS %s baseline=%d guarded=%d\n",
               probes[index].name, baseline, guarded);
        if (guarded == 0 && (baseline == 0 || baseline == 128 + SIGSYS)) {
            enforced++;
        } else if (guarded == 128 + SIGSYS && baseline == 128 + SIGSYS) {
            /* Android's existing app filter has higher-priority TRAP
             * behavior on this syscall. Do not misattribute it to ours. */
            android_traps++;
        } else {
            return 1;
        }
    }
    pid_t child = fork();
    if (child < 0)
        return 1;
    if (child == 0)
        _exit(positive());
    if (wait_child(child) != 0 || !enforced)
        return 1;
    printf("MINIRP_PROOT_TRACEE_GUARD_PASS errno_cases=%zu android_sigsys_cases=%zu\n",
           enforced, android_traps);
    return 0;
}
