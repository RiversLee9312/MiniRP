/* Control is private to the supervisor and patched tracer. Guest standard
 * streams remain the worker protocol; the tracee never inherits the socket. */
#include <fcntl.h>
#include <poll.h>
#include <stddef.h>
#include <sys/signalfd.h>
#include <sys/socket.h>
#include <sys/un.h>

struct command_control {
    int listener;
    int peer;
    int tracer;
    int tracer_child;
    int signal_fd;
    char pending;
    bool frozen;
    bool stopping;
    pid_t parent;
};

static int control_initialize(struct command_control *control, const char *name, pid_t parent)
{
    *control = (struct command_control){.listener = -1, .peer = -1, .tracer = -1,
        .tracer_child = -1, .signal_fd = -1, .parent = parent};
    struct sockaddr_un address = {.sun_family = AF_UNIX};
    size_t length = strlen(name);
    if (!length || length > sizeof(address.sun_path) - 2 ||
        strspn(name, "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._") != length) {
        errno = EINVAL;
        return -1;
    }
    memcpy(address.sun_path + 1, name, length);
    control->listener = socket(AF_UNIX, SOCK_STREAM | SOCK_CLOEXEC | SOCK_NONBLOCK, 0);
    if (control->listener < 0 || bind(control->listener, (struct sockaddr *)&address,
            offsetof(struct sockaddr_un, sun_path) + 1 + length) < 0 || listen(control->listener, 1) < 0)
        return -1;
    int sockets[2];
    if (socketpair(AF_UNIX, SOCK_SEQPACKET | SOCK_CLOEXEC, 0, sockets) < 0)
        return -1;
    control->tracer = sockets[0];
    control->tracer_child = sockets[1];
    return 0;
}

static int control_tracer_child(struct command_control *control)
{
    close(control->listener);
    close(control->tracer);
    if (control->tracer_child != 3) {
        if (dup3(control->tracer_child, 3, 0) < 0)
            return -1;
        close(control->tracer_child);
    } else if (fcntl(3, F_SETFD, 0) < 0) {
        return -1;
    }
    return 0;
}

static int control_parent(struct command_control *control, sigset_t *signals)
{
    close(control->tracer_child);
    control->tracer_child = -1;
    control->signal_fd = signalfd(-1, signals, SFD_CLOEXEC | SFD_NONBLOCK);
    return control->signal_fd < 0 ? -1 : 0;
}

/* Return an ordinary supervision signal or -1 on a control-protocol error. */
static int control_wait(struct command_control *control, int wait_ms)
{
    struct pollfd items[] = {{.fd = control->signal_fd, .events = POLLIN},
        {.fd = control->listener, .events = POLLIN},
        {.fd = control->peer, .events = POLLIN},
        {.fd = control->tracer, .events = POLLIN}};
    if (poll(items, 4, wait_ms) < 0)
        return errno == EINTR ? 0 : -1;
    if (items[0].revents & POLLIN) {
        struct signalfd_siginfo info;
        if (read(control->signal_fd, &info, sizeof(info)) == sizeof(info))
            return (int)info.ssi_signo;
    }
    if (items[1].revents & POLLIN) {
        int peer = accept4(control->listener, NULL, NULL, SOCK_CLOEXEC | SOCK_NONBLOCK);
        if (peer < 0) {
            if (errno != EAGAIN && errno != EINTR)
                return -1;
        } else {
            struct ucred credential;
            socklen_t size = sizeof(credential);
            if (getsockopt(peer, SOL_SOCKET, SO_PEERCRED, &credential, &size) < 0 ||
                credential.pid != control->parent || credential.uid != geteuid()) {
                close(peer);
            } else {
                control->peer = peer;
                close(control->listener);
                control->listener = -1;
            }
        }
    }
    if (items[2].revents & POLLIN) {
        char command;
        ssize_t size = recv(control->peer, &command, 1, 0);
        if (size != 1 || control->pending || command == '\0')
            return -1;
        if (command == 'S') {
            // No guest thread may run between a committed checkpoint and
            // clean workspace shutdown. The supervisor owns the tracer.
            if (!control->frozen || control->stopping)
                return -1;
            control->stopping = true;
            return SIGTERM;
        }
        if (!strchr("FRBCE", command) || send(control->tracer, &command, 1, MSG_NOSIGNAL) != 1)
            return -1;
        control->pending = command;
    }
    if (items[3].revents & POLLIN) {
        char response;
        ssize_t size = recv(control->tracer, &response, 1, 0);
        if (size == 0 && !control->pending) {
            close(control->tracer);
            control->tracer = -1;
        } else if (size != 1 || !control->pending || response != control->pending ||
                   send(control->peer, &response, 1, MSG_NOSIGNAL) != 1) {
            return -1;
        } else {
            if (response == 'F')
                control->frozen = true;
            else if (response == 'R')
                control->frozen = false;
            control->pending = 0;
        }
    }
    if (items[2].revents & (POLLHUP | POLLERR | POLLNVAL))
        return -1;
    if (items[3].revents & (POLLHUP | POLLERR | POLLNVAL)) {
        if (control->pending)
            return -1;
        if (control->tracer >= 0) {
            close(control->tracer);
            control->tracer = -1;
        }
    }
    return 0;
}
