#include <errno.h>
#include <fcntl.h>
#include <poll.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <sys/wait.h>
#include <unistd.h>

static int same_pipe(int fd, const char *inode) {
    struct stat status;
    return fd >= 0 && fstat(fd, &status) == 0 &&
        (unsigned long long)status.st_ino == strtoull(inode, NULL, 10);
}

static int target(char **argv) {
    if (getpid() != atoi(argv[2]) || strcmp(argv[8], "literal; $HOME") != 0 ||
        !getenv("MINIRP_EXEC_FIXTURE") || strcmp(getenv("MINIRP_EXEC_FIXTURE"), "fixture") != 0) return 2;
    if (same_pipe(atoi(argv[3]), argv[5]) || same_pipe(atoi(argv[4]), argv[5])) return 3;
    if (!same_pipe(atoi(argv[6]), argv[7]) || write(atoi(argv[6]), "x", 1) != 1) return 4;
    sleep(2);
    return 23;
}

int main(int argc, char **argv) {
    if (argc == 9 && strcmp(argv[1], "target") == 0) return target(argv);
    if (argc != 2 || argv[0][0] != '/' || argv[1][0] != '/') return 2;
    int marked[2], kept[2];
    if (pipe(marked) || pipe(kept) || fcntl(marked[1], F_SETFD, FD_CLOEXEC)) return 3;
    int high = fcntl(marked[1], F_DUPFD_CLOEXEC, 1100);
    struct stat status;
    if (fstat(marked[1], &status) == -1) return 4;
    char inode[32], keepInode[32], lowFd[16], highFd[16], keepFd[16];
    snprintf(inode, sizeof(inode), "%llu", (unsigned long long)status.st_ino);
    if (fstat(kept[1], &status) == -1) return 4;
    snprintf(keepInode, sizeof(keepInode), "%llu", (unsigned long long)status.st_ino);
    snprintf(lowFd, sizeof(lowFd), "%d", marked[1]);
    snprintf(highFd, sizeof(highFd), "%d", high);
    snprintf(keepFd, sizeof(keepFd), "%d", kept[1]);
    if (setenv("MINIRP_EXEC_FIXTURE", "fixture", 1) != 0) return 5;
    pid_t child = fork();
    if (child < 0) return 6;
    if (child == 0) {
        char pid[16];
        snprintf(pid, sizeof(pid), "%d", getpid());
        close(marked[0]); close(kept[0]);
        execl(argv[1], argv[1], argv[0], "target", pid, lowFd, highFd, inode, keepFd, keepInode, "literal; $HOME", NULL);
        _exit(127);
    }
    close(marked[1]); close(kept[1]);
    if (high >= 0) close(high);
    struct pollfd check = { marked[0], POLLIN | POLLHUP, 0 };
    int receipt;
    char byte;
    int passed = poll(&check, 1, 1500) > 0 && read(marked[0], &byte, 1) == 0 && waitpid(child, &receipt, WNOHANG) == 0;
    if (passed) {
        check = (struct pollfd){ kept[0], POLLIN, 0 };
        passed = poll(&check, 1, 1500) > 0 && read(kept[0], &byte, 1) == 1 && byte == 'x';
    }
    close(marked[0]); close(kept[0]);
    if (waitpid(child, &receipt, 0) != child || !WIFEXITED(receipt) || WEXITSTATUS(receipt) != 23 || !passed) {
        fputs("Compatibility launcher descriptor or child lifecycle test failed.\n", stderr);
        return 7;
    }
    printf("Compatibility launcher preserved PID, argv, environment and inherited pipe; closed marked pipe%s.\n",
        high >= 0 ? " including high descriptor" : "");
    return 0;
}
