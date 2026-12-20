#include <fcntl.h>
#include <errno.h>
#include <time.h>
#include <unistd.h>

/* Synthetic background activity for the separate test package. No guest data. */
int main(int argc, char **argv) {
    if (argc != 2) return 2;
    struct timespec duration={25,0};
    while (nanosleep(&duration,&duration)<0) {
        if (errno!=EINTR) return 4;
    }
    int fd=open(argv[1],O_WRONLY|O_CREAT|O_EXCL|O_CLOEXEC,0600);
    if (fd<0) return 3;
    write(fd,"late",4);
    close(fd);
    return 0;
}
