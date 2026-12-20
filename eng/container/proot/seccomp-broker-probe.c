#define _GNU_SOURCE
#include <errno.h>
#include <fcntl.h>
#include <linux/filter.h>
#include <linux/seccomp.h>
#include <poll.h>
#include <signal.h>
#include <stddef.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/ioctl.h>
#include <sys/prctl.h>
#include <sys/socket.h>
#include <sys/syscall.h>
#include <sys/wait.h>
#include <unistd.h>

/* This is a feature probe, not a syscall sandbox. The synthetic request uses
 * scalar capability IDs, and the broker never dereferences a guest pointer or
 * authorizes a requested pathname. */

static int set_listener(void)
{
    struct sock_filter instructions[] = {
        BPF_STMT(BPF_LD | BPF_W | BPF_ABS, offsetof(struct seccomp_data, nr)),
        BPF_JUMP(BPF_JMP | BPF_JEQ | BPF_K, __NR_getppid, 0, 1),
        BPF_STMT(BPF_RET | BPF_K, SECCOMP_RET_USER_NOTIF),
        BPF_STMT(BPF_RET | BPF_K, SECCOMP_RET_ALLOW)
    };
    struct sock_fprog program = {
        .len = sizeof(instructions) / sizeof(instructions[0]),
        .filter = instructions
    };
    if (prctl(PR_SET_NO_NEW_PRIVS, 1, 0, 0, 0) < 0)
        return -1;
    return syscall(__NR_seccomp, SECCOMP_SET_MODE_FILTER,
                   SECCOMP_FILTER_FLAG_NEW_LISTENER, &program);
}

static int transport_listener(int socket, int listener)
{
    unsigned char marker = 1;
    struct iovec payload = { .iov_base = &marker, .iov_len = sizeof(marker) };
    char control[CMSG_SPACE(sizeof(int))] = {0};
    struct msghdr message = {
        .msg_iov = &payload, .msg_iovlen = 1,
        .msg_control = control, .msg_controllen = sizeof(control)
    };
    struct cmsghdr *header = CMSG_FIRSTHDR(&message);
    header->cmsg_level = SOL_SOCKET;
    header->cmsg_type = SCM_RIGHTS;
    header->cmsg_len = CMSG_LEN(sizeof(listener));
    memcpy(CMSG_DATA(header), &listener, sizeof(listener));
    return sendmsg(socket, &message, MSG_NOSIGNAL) == 1 ? 0 : -1;
}

static int bounded_ready(int fd)
{
    struct pollfd source = { .fd = fd, .events = POLLIN };
    return poll(&source, 1, 5000) == 1 && (source.revents & POLLIN) ? 0 : -1;
}

static int receive_listener(int socket)
{
    if (bounded_ready(socket))
        return -1;
    unsigned char marker;
    struct iovec payload = { .iov_base = &marker, .iov_len = sizeof(marker) };
    char control[CMSG_SPACE(sizeof(int))] = {0};
    struct msghdr message = {
        .msg_iov = &payload, .msg_iovlen = 1,
        .msg_control = control, .msg_controllen = sizeof(control)
    };
    if (recvmsg(socket, &message, MSG_CMSG_CLOEXEC) != 1 || marker != 1 ||
        (message.msg_flags & MSG_CTRUNC))
        return -1;
    struct cmsghdr *header = CMSG_FIRSTHDR(&message);
    if (!header || header->cmsg_level != SOL_SOCKET ||
        header->cmsg_type != SCM_RIGHTS || header->cmsg_len != CMSG_LEN(sizeof(int)))
        return -1;
    int fd;
    memcpy(&fd, CMSG_DATA(header), sizeof(fd));
    return fd;
}

static int requester(int socket)
{
    int listener = set_listener();
    if (listener < 0) {
        perror("SECCOMP_NEW_LISTENER");
        return 3;
    }
    if (transport_listener(socket, listener))
        return 1;
    close(listener);
    close(socket);

    long allowed_fd = syscall(__NR_getppid, 1UL);
    if (allowed_fd < 0) {
        perror("allowed capability");
        return 1;
    }
    char buffer[8] = {0};
    int count = read((int)allowed_fd, buffer, 7);
    int cloexec = fcntl((int)allowed_fd, F_GETFD);
    errno = 0;
    int denied_write = write((int)allowed_fd, "x", 1) < 0 && errno == EBADF;
    close((int)allowed_fd);

    errno = 0;
    long denied = syscall(__NR_getppid, 2UL);
    int deny_errno = errno;
    int ok = count == 7 && !memcmp(buffer, "fixture", 7) &&
             cloexec >= 0 && (cloexec & FD_CLOEXEC) && denied_write &&
             denied == -1 && deny_errno == EACCES;
    printf("BROKER granted_fd_read=%d readonly=%d cloexec=%d refused=%d\n",
           count == 7 && !memcmp(buffer, "fixture", 7), denied_write,
           cloexec >= 0 && !!(cloexec & FD_CLOEXEC), denied == -1 && deny_errno == EACCES);
    return ok ? 0 : 1;
}

static int broker(int listener, pid_t child, int fixture)
{
    struct seccomp_notif_sizes sizes;
    if (syscall(__NR_seccomp, SECCOMP_GET_NOTIF_SIZES, 0, &sizes) ||
        sizes.seccomp_notif < sizeof(struct seccomp_notif) ||
        sizes.seccomp_notif_resp < sizeof(struct seccomp_notif_resp))
        return -1;
    struct seccomp_notif *request = calloc(1, sizes.seccomp_notif);
    struct seccomp_notif_resp *response = calloc(1, sizes.seccomp_notif_resp);
    if (!request || !response) {
        free(request);
        free(response);
        return -1;
    }

    int result = -1;
    for (unsigned long expected = 1; expected <= 2; expected++) {
        if (bounded_ready(listener))
            goto done;
        memset(request, 0, sizes.seccomp_notif);
        if (ioctl(listener, SECCOMP_IOCTL_NOTIF_RECV, request) ||
            request->pid != (uint32_t)child || request->data.nr != __NR_getppid ||
            request->data.args[0] != expected ||
            ioctl(listener, SECCOMP_IOCTL_NOTIF_ID_VALID, &request->id))
            goto done;
        if (expected == 1) {
            struct seccomp_notif_addfd grant = {
                .id = request->id,
                .flags = SECCOMP_ADDFD_FLAG_SEND,
                .srcfd = (uint32_t)fixture,
                .newfd_flags = O_CLOEXEC
            };
            if (ioctl(listener, SECCOMP_IOCTL_NOTIF_ADDFD, &grant) < 0) {
                perror("SECCOMP_NOTIF_ADDFD");
                goto done;
            }
        } else {
            memset(response, 0, sizes.seccomp_notif_resp);
            response->id = request->id;
            response->error = -EACCES;
            if (ioctl(listener, SECCOMP_IOCTL_NOTIF_SEND, response))
                goto done;
        }
    }
    result = 0;
done:
    free(request);
    free(response);
    return result;
}

int main(int argc, char **argv)
{
    if (argc != 2) {
        fprintf(stderr, "Usage: seccomp-broker-probe <new synthetic fixture directory>\n");
        return 2;
    }
    setvbuf(stdout, NULL, _IONBF, 0);

    int directory = open(argv[1], O_DIRECTORY | O_RDONLY | O_CLOEXEC);
    if (directory < 0)
        return 1;
    int created = openat(directory, "broker-fixture", O_CREAT | O_EXCL | O_WRONLY | O_CLOEXEC, 0600);
    if (created < 0) {
        close(directory);
        return 1;
    }
    int filled = write(created, "fixture", 7) == 7;
    close(created);
    int fixture = filled ? openat(directory, "broker-fixture", O_RDONLY | O_CLOEXEC) : -1;
    unlinkat(directory, "broker-fixture", 0);
    close(directory);
    if (fixture < 0)
        return 1;

    int transport[2];
    if (socketpair(AF_UNIX, SOCK_SEQPACKET | SOCK_CLOEXEC, 0, transport)) {
        close(fixture);
        return 1;
    }
    pid_t child = fork();
    if (child == 0) {
        close(transport[0]);
        close(fixture);
        _exit(requester(transport[1]));
    }
    close(transport[1]);
    if (child < 0) {
        close(transport[0]);
        close(fixture);
        return 1;
    }
    int listener = receive_listener(transport[0]);
    close(transport[0]);
    int result = listener < 0 ? -1 : broker(listener, child, fixture);
    if (listener >= 0)
        close(listener);
    close(fixture);

    /* On an unavailable/rejected listener, this exact disposable child must
     * not remain indefinitely waiting for a response. */
    if (result)
        kill(child, SIGKILL);
    int status;
    pid_t waited;
    do {
        waited = waitpid(child, &status, 0);
    } while (waited < 0 && errno == EINTR);
    if (waited != child)
        return 1;
    printf("BROKER listener=%d result=%d child_exit=%d child_signal=%d\n",
           listener >= 0, result, WIFEXITED(status) ? WEXITSTATUS(status) : -1,
           WIFSIGNALED(status) ? WTERMSIG(status) : 0);
    return result == 0 && WIFEXITED(status) && WEXITSTATUS(status) == 0 ? 0 : 3;
}
