#define _GNU_SOURCE
#include "sandbox.h"

#include <assert.h>
#include <errno.h>
#include <fcntl.h>
#include <stdio.h>
#include <string.h>
#include <sys/stat.h>
#include <sys/wait.h>
#include <unistd.h>

int main(int argc, char **argv)
{
    assert(argc == 5);
    minirp_sandbox_launch launch;
    assert(minirp_sandbox_prepare(&launch, argv[1], argv[2], argv[3]) == 0);
    assert(!strcmp(launch.argv[1], "--kill-on-exit"));
    assert(!strcmp(launch.argv[2], "--link2symlink"));
    assert(!strcmp(launch.argv[3], "-r"));
    assert(!strcmp(launch.argv[4], argv[1]));
    int worker = 0;
    int reset_environment = 0;
    unsigned int device_binds = 0;
    for (char **argument = launch.argv; *argument; ++argument) {
        assert(strcmp(*argument, "/proc"));
        assert(strcmp(*argument, "/sys"));
        assert(strcmp(*argument, "/dev"));
        assert(strcmp(*argument, "/sdcard"));
        if (!strcmp(*argument, "/usr/share/minirp/worker.py"))
            ++worker;
        if (!strcmp(*argument, "/usr/bin/env") && argument[1] && !strcmp(argument[1], "-i"))
            ++reset_environment;
        if (!strcmp(*argument, "-b") && argument[1] && !strncmp(argument[1], "/dev/", 5))
            ++device_binds;
    }
    assert(worker == 1 && reset_environment == 1 && device_binds == 4);
    unsigned int backing = 0;
    for (char **env = launch.envp; *env; ++env) {
        assert(strncmp(*env, "SECRET=", 7));
        assert(strncmp(*env, "LD_PRELOAD=", 11));
        assert(strncmp(*env, "LD_LIBRARY_PATH=", 16));
        if (!strncmp(*env, "PROOT_L2S_DIR=", 14)) {
            assert(!strcmp(*env + 14, argv[2]));
            ++backing;
        }
    }
    assert(backing == 1);
    assert(strstr(launch.control_environment, "/proot-control-"));
    assert(minirp_sandbox_prepare(&launch, argv[1], argv[4], argv[3]) < 0);
    assert(minirp_sandbox_prepare(&launch, argv[1], argv[1], argv[3]) < 0);
    printf("MINIRP_PROOT_SANDBOX_LAYOUT_PASS\n");

    pid_t child = fork();
    assert(child >= 0);
    if (child == 0) {
        int fd = open("/dev/null", O_RDONLY);
        assert(fd >= 3);
        assert(minirp_sandbox_close_inherited() == 0);
        assert(fcntl(fd, F_GETFD) < 0 && errno == EBADF);
        _exit(0);
    }
    int status;
    assert(waitpid(child, &status, 0) == child);
    assert(WIFEXITED(status) && WEXITSTATUS(status) == 0);
    puts("MINIRP_PROOT_SANDBOX_FD_PASS");
    return 0;
}
