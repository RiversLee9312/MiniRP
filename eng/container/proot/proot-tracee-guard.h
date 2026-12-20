#ifndef MINIRP_PROOT_TRACEE_GUARD_H
#define MINIRP_PROOT_TRACEE_GUARD_H

#include <asm/unistd.h>
#include <errno.h>
#include <linux/audit.h>
#include <linux/filter.h>
#include <linux/sched.h>
#include <linux/seccomp.h>
#include <stddef.h>
#include <sys/prctl.h>

/* This secondary filter is installed on the tracee only, after the trusted
 * tracer establishes ptrace. It preserves normal PRoot file/exec translation
 * and ordinary threads and children, while preventing selected kernel paths
 * which would undermine process-tree ownership or bypass syscall translation.
 * This is defense in depth for the trusted-workload PRoot mode. */
#ifdef __aarch64__
#define MINIRP_DENY_SYSCALL(name, error) \
    BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, __NR_##name, 0, 1), \
    BPF_STMT(BPF_RET | BPF_K, SECCOMP_RET_ERRNO | (error))

static inline int minirp_tracee_guard(void)
{
    const unsigned int unsafe_clone = CLONE_UNTRACED | CLONE_PARENT |
        CLONE_NEWNS | CLONE_NEWCGROUP | CLONE_NEWUTS | CLONE_NEWIPC |
        CLONE_NEWUSER | CLONE_NEWPID | CLONE_NEWNET;
    struct sock_filter instructions[] = {
        BPF_STMT(BPF_LD | BPF_W | BPF_ABS, offsetof(struct seccomp_data, arch)),
        BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, AUDIT_ARCH_AARCH64, 1, 0),
        BPF_STMT(BPF_RET | BPF_K, SECCOMP_RET_KILL_PROCESS),
        BPF_STMT(BPF_LD | BPF_W | BPF_ABS, offsetof(struct seccomp_data, nr)),
        BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, __NR_clone, 0, 4),
        BPF_STMT(BPF_LD | BPF_W | BPF_ABS, offsetof(struct seccomp_data, args[0])),
        BPF_JUMP(BPF_JMP | BPF_JSET | BPF_K, unsafe_clone, 0, 1),
        BPF_STMT(BPF_RET | BPF_K, SECCOMP_RET_ERRNO | EPERM),
        BPF_STMT(BPF_RET | BPF_K, SECCOMP_RET_ALLOW),
        /* clone3 has pointer-carried flags, which BPF cannot inspect. Let
         * libc use the normal clone fallback for ordinary process creation. */
        MINIRP_DENY_SYSCALL(clone3, ENOSYS),
        MINIRP_DENY_SYSCALL(unshare, EPERM),
        MINIRP_DENY_SYSCALL(setns, EPERM),
        MINIRP_DENY_SYSCALL(mount, EPERM),
        MINIRP_DENY_SYSCALL(umount2, EPERM),
        MINIRP_DENY_SYSCALL(pivot_root, EPERM),
        MINIRP_DENY_SYSCALL(chroot, EPERM),
        MINIRP_DENY_SYSCALL(open_tree, EPERM),
        MINIRP_DENY_SYSCALL(move_mount, EPERM),
        MINIRP_DENY_SYSCALL(fsopen, EPERM),
        MINIRP_DENY_SYSCALL(fsconfig, EPERM),
        MINIRP_DENY_SYSCALL(fsmount, EPERM),
        MINIRP_DENY_SYSCALL(fspick, EPERM),
        MINIRP_DENY_SYSCALL(mount_setattr, EPERM),
        MINIRP_DENY_SYSCALL(ptrace, EPERM),
        MINIRP_DENY_SYSCALL(process_vm_readv, EPERM),
        MINIRP_DENY_SYSCALL(process_vm_writev, EPERM),
        MINIRP_DENY_SYSCALL(pidfd_open, EPERM),
        MINIRP_DENY_SYSCALL(pidfd_getfd, EPERM),
        MINIRP_DENY_SYSCALL(pidfd_send_signal, EPERM),
        MINIRP_DENY_SYSCALL(process_madvise, EPERM),
        MINIRP_DENY_SYSCALL(process_mrelease, EPERM),
        MINIRP_DENY_SYSCALL(kcmp, EPERM),
        MINIRP_DENY_SYSCALL(bpf, EPERM),
        MINIRP_DENY_SYSCALL(perf_event_open, EPERM),
        MINIRP_DENY_SYSCALL(userfaultfd, EPERM),
        MINIRP_DENY_SYSCALL(io_uring_setup, ENOSYS),
        MINIRP_DENY_SYSCALL(io_uring_enter, ENOSYS),
        MINIRP_DENY_SYSCALL(io_uring_register, ENOSYS),
        /* A submitted Linux native AIO operation can outlive a userspace
         * ptrace stop. The host must have a quiescent checkpoint boundary. */
        MINIRP_DENY_SYSCALL(io_setup, ENOSYS),
        MINIRP_DENY_SYSCALL(io_destroy, ENOSYS),
        MINIRP_DENY_SYSCALL(io_submit, ENOSYS),
        MINIRP_DENY_SYSCALL(io_cancel, ENOSYS),
        MINIRP_DENY_SYSCALL(io_getevents, ENOSYS),
        MINIRP_DENY_SYSCALL(io_pgetevents, ENOSYS),
        MINIRP_DENY_SYSCALL(name_to_handle_at, EPERM),
        MINIRP_DENY_SYSCALL(open_by_handle_at, EPERM),
        MINIRP_DENY_SYSCALL(fanotify_init, EPERM),
        MINIRP_DENY_SYSCALL(fanotify_mark, EPERM),
        BPF_STMT(BPF_RET | BPF_K, SECCOMP_RET_ALLOW)
    };
    struct sock_fprog program = {
        .len = sizeof(instructions) / sizeof(instructions[0]),
        .filter = instructions
    };
    if (prctl(PR_SET_NO_NEW_PRIVS, 1, 0, 0, 0) < 0)
        return -1;
    return prctl(PR_SET_SECCOMP, SECCOMP_MODE_FILTER, &program);
}
#undef MINIRP_DENY_SYSCALL
#else
static inline int minirp_tracee_guard(void)
{
    errno = ENOTSUP;
    return -1;
}
#endif

#endif
