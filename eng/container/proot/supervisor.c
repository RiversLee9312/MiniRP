#define _GNU_SOURCE
#include <errno.h>
#include <signal.h>
#include <stdbool.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/prctl.h>
#include <sys/types.h>
#include <sys/wait.h>
#include <time.h>
#include <unistd.h>

#ifndef MINIRP_PROOT_TEST
#include "sandbox.h"
#include "supervisor-control.h"
#endif

static int failure(const char *operation)
{
    perror(operation);
    return 125;
}

static int child_status(int status)
{
    if (WIFEXITED(status))
        return WEXITSTATUS(status);
    if (WIFSIGNALED(status))
        return 128 + WTERMSIG(status);
    return 125;
}

static long long milliseconds(void)
{
    struct timespec now;
    if (clock_gettime(CLOCK_MONOTONIC, &now) != 0)
        return -1;
    return (long long)now.tv_sec * 1000 + now.tv_nsec / 1000000;
}

int main(int argc, char **argv)
{
#ifdef MINIRP_PROOT_TEST
    if (argc < 3 || strcmp(argv[1], "--") || argv[2][0] != '/')
#else
    if (argc != 6 || strcmp(argv[1], "--worker"))
#endif
        return 2;

#ifndef MINIRP_PROOT_TEST
    if (minirp_sandbox_close_inherited() < 0)
        return failure("close inherited descriptors");
#endif

    sigset_t signals;
    sigemptyset(&signals);
    sigaddset(&signals, SIGCHLD);
    sigaddset(&signals, SIGTERM);
    sigaddset(&signals, SIGINT);
    sigaddset(&signals, SIGHUP);
    const struct sigaction defaults = {.sa_handler = SIG_DFL};
    for (int signal = 1; signal < NSIG; ++signal) {
        if (sigismember(&signals, signal) == 1 && sigaction(signal, &defaults, NULL) < 0)
            return failure("sigaction");
    }
    if (sigprocmask(SIG_SETMASK, &signals, NULL) < 0)
        return failure("sigprocmask");

    /* Child adoption is important even though the patched tracer has
     * EXITKILL. A successful cancellation includes observing that no
     * descendants remain waitable in this command's process tree. */
    pid_t parent = getppid();
    if (prctl(PR_SET_CHILD_SUBREAPER, 1, 0, 0, 0) < 0)
        return failure("PR_SET_CHILD_SUBREAPER");
    if (prctl(PR_SET_PDEATHSIG, SIGTERM, 0, 0, 0) < 0 || getppid() != parent)
        return failure("PR_SET_PDEATHSIG");

#ifndef MINIRP_PROOT_TEST
    struct command_control control;
    if (control_initialize(&control, argv[5], parent) < 0)
        return failure("initialize control socket");
    if (dprintf(STDOUT_FILENO, "MINIRP_PROOT_SUPERVISOR %ld\n", (long)getpid()) < 0)
        return failure("announce supervisor identity");
#endif

    pid_t supervisor = getpid();
    pid_t tracer = fork();
    if (tracer < 0)
        return failure("fork");
    if (tracer == 0) {
        if (setsid() < 0)
            _exit(failure("setsid"));
        if (prctl(PR_SET_PDEATHSIG, SIGKILL, 0, 0, 0) < 0 || getppid() != supervisor)
            _exit(failure("child PR_SET_PDEATHSIG"));
        sigset_t empty;
        sigemptyset(&empty);
        if (sigprocmask(SIG_SETMASK, &empty, NULL) < 0)
            _exit(failure("child signal mask"));
#ifdef MINIRP_PROOT_TEST
        execv(argv[2], argv + 2);
#else
        struct minirp_sandbox_launch launch;
        if (minirp_sandbox_prepare(&launch, argv[2], argv[3], argv[4]) < 0)
            _exit(failure("prepare PRoot worker"));
        if (control_tracer_child(&control) < 0)
            _exit(failure("prepare tracer control socket"));
        size_t count = 0;
        while (launch.envp[count])
            ++count;
        if (count + 1 >= sizeof(launch.envp) / sizeof(launch.envp[0]))
            _exit(125);
        launch.envp[count++] = "MINIRP_PROOT_CONTROL_FD=3";
        launch.envp[count] = NULL;
        execve(launch.argv[0], launch.argv, launch.envp);
#endif
        _exit(failure("execv"));
    }

#ifndef MINIRP_PROOT_TEST
    if (control_parent(&control, &signals) < 0) {
        kill(tracer, SIGKILL);
        return failure("prepare supervisor control");
    }
    bool control_failed = false;
#endif

    bool tracer_reaped = false;
    bool cancelling = false;
    int result = 125;
    long long cleanup_deadline = -1;
    for (;;) {
        int status;
        pid_t reaped;
        while ((reaped = waitpid(-1, &status, WNOHANG)) > 0) {
            if (reaped == tracer) {
                tracer_reaped = true;
                result = child_status(status);
                long long now = milliseconds();
                if (now < 0)
                    return failure("clock_gettime");
                cleanup_deadline = now + 5000;
            }
        }
        if (reaped < 0 && errno == ECHILD) {
#ifndef MINIRP_PROOT_TEST
            if (control_failed)
                return 125;
            if (control.stopping) {
                // Acknowledge only after the frozen tracer was killed and
                // every adopted tracee was reaped. Normal signal cancellation
                // retains its distinct exit status.
                if (!tracer_reaped || !cancelling || result != 128 + SIGKILL ||
                    send(control.peer, "S", 1, MSG_NOSIGNAL) != 1)
                    return 125;
                return 0;
            }
#endif
            return tracer_reaped ? (cancelling ? 143 : result) : 125;
        }
        if (reaped < 0 && errno != EINTR)
            return failure("waitpid");

        int signal;
#ifndef MINIRP_PROOT_TEST
        if (!cancelling && !tracer_reaped) {
            signal = control_wait(&control, -1);
            if (signal < 0) {
                control_failed = true;
                signal = SIGTERM;
            }
        } else
#endif
        if (cleanup_deadline < 0) {
            signal = sigwaitinfo(&signals, NULL);
        } else {
            long long now = milliseconds();
            if (now < 0 || now >= cleanup_deadline) {
                fprintf(stderr, "The command's child processes did not stop in time.\n");
                return 125;
            }
            struct timespec timeout = {.tv_nsec = 100000000};
            signal = sigtimedwait(&signals, NULL, &timeout);
        }
        if (signal == SIGTERM || signal == SIGINT || signal == SIGHUP) {
            if (!cancelling) {
                cancelling = true;
                long long now = milliseconds();
                if (now < 0)
                    return failure("clock_gettime");
                cleanup_deadline = now + 5000;
                /* The actual, known child is still unreaped, so its PID
                 * cannot have been reused. Its ptrace EXITKILL applies to
                 * traced descendants even after ordinary setsid(). */
                if (!tracer_reaped && kill(tracer, SIGKILL) < 0 && errno != ESRCH)
                    return failure("cancel tracer");
            }
        } else if (signal < 0 && errno != EINTR && errno != EAGAIN) {
            return failure("sigtimedwait");
        }
    }
}
