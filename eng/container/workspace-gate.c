#define _DEFAULT_SOURCE
#include <errno.h>
#include <fcntl.h>
#include <grp.h>
#include <limits.h>
#include <stdio.h>
#include <stdlib.h>
#include <unistd.h>

/* The privileged guest supervisor is the only process holding the write end
 * of this pipe. No user command or login shell runs before the supervisor has
 * verified membership in its managed workspace cgroup. */
int main(int argc, char **argv)
{
    if (argc != 3 || geteuid() != 0)
        return 125;
    char *end = NULL;
    errno = 0;
    long number = strtol(argv[1], &end, 10);
    if (errno || !end || *end || number < 3 || number > INT_MAX)
        return 125;
    int gate = (int)number;
    if (fcntl(gate, F_GETFD) < 0)
        return 125;
    char permit;
    ssize_t count;
    do {
        count = read(gate, &permit, 1);
    } while (count < 0 && errno == EINTR);
    close(gate);
    if (count != 1 || permit != '1')
        return 125;

    if (setgroups(0, NULL) < 0 || setgid(1000) < 0 || setuid(1000) < 0 ||
        getuid() != 1000 || geteuid() != 1000 || getgid() != 1000 || getegid() != 1000) {
        fputs("Managed workspace launcher could not drop privileges.\n", stderr);
        return 125;
    }
    execl("/bin/bash", "/bin/bash", "-lc", argv[2], (char *)NULL);
    fputs("Managed workspace launcher could not execute Bash.\n", stderr);
    return 125;
}
