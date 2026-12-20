#include <errno.h>
#include <fcntl.h>
#include <signal.h>
#include <stdio.h>
#include <string.h>
#include <unistd.h>

int main(int argc, char **argv) {
    if (argc < 4) return 2;
    if (setsid() < 0) return 3;
    int fd=open(argv[1],O_WRONLY|O_CREAT|O_EXCL|O_CLOEXEC,0600);
    if (fd<0) return 5;
    sigset_t mask;
    if (sigprocmask(SIG_SETMASK,NULL,&mask)<0) return 8;
    if (dprintf(fd,"%ld\nquit_blocked_before=%d term_blocked_before=%d\n",
                (long)getpid(),sigismember(&mask,SIGQUIT),sigismember(&mask,SIGTERM))<=0) return 6;
    // Reset only this freshly created command process's inherited mask. This
    // is normal POSIX launcher initialization and does not touch any Android
    // process or system-wide signal policy.
    if (strcmp(argv[2],"reset")==0) {
        sigemptyset(&mask);
        if (sigprocmask(SIG_SETMASK,&mask,NULL)<0) return 9;
    } else if (strcmp(argv[2],"inherit")!=0) return 10;
    if (sigprocmask(SIG_SETMASK,NULL,&mask)<0) return 11;
    if (dprintf(fd,"quit_blocked_after=%d term_blocked_after=%d\n",
                sigismember(&mask,SIGQUIT),sigismember(&mask,SIGTERM))<=0) return 12;
    if (close(fd)<0) return 7;
    execv(argv[3], argv + 3);
    fprintf(stderr, "group exec failed errno=%d\n", errno);
    return 4;
}
