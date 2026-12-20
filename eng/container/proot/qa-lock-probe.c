/* Test-only native process for the Android host's cross-process lease. */
#define _GNU_SOURCE
#include <errno.h>
#include <fcntl.h>
#include <stdio.h>
#include <stdint.h>
#include <string.h>
#include <sys/stat.h>
#include <sys/vfs.h>
#include <unistd.h>

int main(int argc, char **argv)
{
    if (argc != 5 || (strcmp(argv[4], "held") && strcmp(argv[4], "free")))
        return 2;
    struct statfs tree, store;
    if (statfs(argv[2], &tree) || statfs(argv[3], &store))
        return 3;
    if ((uint32_t)tree.f_type != 0xf2f52010U ||
        (uint32_t)store.f_type != 0xf2f52010U)
        return 4;
    int fd = open(argv[1], O_RDWR | O_NOFOLLOW | O_CLOEXEC);
    struct stat info;
    if (fd < 0 || fstat(fd, &info) || !S_ISREG(info.st_mode))
        return 5;
    struct flock lock = {.l_type = F_WRLCK, .l_whence = SEEK_SET};
    int result = fcntl(fd, F_SETLK, &lock);
    int error = errno;
    close(fd);
    if (!strcmp(argv[4], "held")) {
        if (result != -1 || (error != EACCES && error != EAGAIN))
            return 6;
        puts("F2FS_CROSS_PROCESS_LEASE_HELD_PASS");
    } else {
        if (result != 0)
            return 7;
        puts("F2FS_CROSS_PROCESS_LEASE_RELEASED_PASS");
    }
    return 0;
}
