#define _GNU_SOURCE
#include <jni.h>
#include <errno.h>
#include <fcntl.h>
#include <signal.h>
#include <stdio.h>
#include <string.h>
#include <sys/ptrace.h>
#include <sys/socket.h>
#include <sys/stat.h>
#include <sys/types.h>
#include <sys/wait.h>
#include <sys/uio.h>
#include <time.h>
#include <unistd.h>

static int reap(pid_t pid, int options, int *status) {
    for (int i = 0; i < 200; i++) {
        pid_t result = waitpid(pid, status, options | WNOHANG);
        if (result == pid) return 0;
        if (result < 0 && errno != EINTR) return errno;
        usleep(10000);
    }
    kill(pid, SIGKILL);
    while (waitpid(pid, status, 0) < 0 && errno == EINTR) { }
    return ETIMEDOUT;
}

static int execute(const char *path) {
    int pipefd[2];
    if (pipe2(pipefd, O_CLOEXEC)) return errno;
    pid_t pid = fork();
    if (pid == 0) {
        close(pipefd[0]);
        execl(path, path, (char *)0);
        int error = errno;
        write(pipefd[1], &error, sizeof(error));
        _exit(127);
    }
    close(pipefd[1]);
    if (pid < 0) { int error=errno; close(pipefd[0]); return error; }
    int status=0, error=reap(pid,0,&status);
    if (!error) {
        int child_error=0;
        ssize_t size=read(pipefd[0], &child_error, sizeof(child_error));
        if (size == sizeof(child_error)) error=child_error;
        else if (!WIFEXITED(status) || WEXITSTATUS(status) != 0) error=EIO;
    }
    close(pipefd[0]);
    return error;
}

static int trace_child(int *vm_read) {
    volatile int marker=0x12345678;
    pid_t pid=fork();
    if (pid==0) {
        if (ptrace(PTRACE_TRACEME,0,0,0)<0) _exit(errno<127 ? errno : 127);
        raise(SIGSTOP);
        _exit(0);
    }
    if (pid<0) return errno;
    int status=0, error=reap(pid,WUNTRACED,&status);
    if (error) return error;
    if (!WIFSTOPPED(status)) return WIFEXITED(status) ? WEXITSTATUS(status) : EIO;
    int actual=0;
    struct iovec local={&actual,sizeof(actual)}, remote={(void*)&marker,sizeof(marker)};
    ssize_t n=process_vm_readv(pid,&local,1,&remote,1,0);
    *vm_read = n==sizeof(actual) && actual==marker ? 0 : (n<0? errno:EIO);
    if (ptrace(PTRACE_CONT,pid,0,0)<0) { error=errno; kill(pid,SIGKILL); }
    int end=reap(pid,0,&status);
    return error ? error : end ? end : WIFEXITED(status) && WEXITSTATUS(status)==0 ? 0 : EIO;
}

JNIEXPORT jboolean JNICALL Java_com_minichat_app_qa_prootprobe_Capabilities_ownsGroup(
        JNIEnv *env, jclass clazz, jint pid) {
    (void)env; (void)clazz;
    return pid > 1 && getpgid(pid) == pid && getsid(pid) == pid ? JNI_TRUE : JNI_FALSE;
}

JNIEXPORT jstring JNICALL Java_com_minichat_app_qa_prootprobe_Capabilities_probe(
        JNIEnv *env, jclass clazz, jstring marker_arg, jstring dir_arg, jstring packaged_arg, jstring copied_arg, jint passed_fd) {
    (void)clazz;
    const char *marker=(*env)->GetStringUTFChars(env,marker_arg,NULL);
    const char *dir=(*env)->GetStringUTFChars(env,dir_arg,NULL);
    const char *packaged=(*env)->GetStringUTFChars(env,packaged_arg,NULL);
    const char *copied=(*env)->GetStringUTFChars(env,copied_arg,NULL);
    char data[7]={0};
    int fd=open(marker,O_RDONLY|O_CLOEXEC), read_path=fd<0?errno:0;
    if (fd>=0) close(fd);
    int create_dir=mkdir(dir,0700)<0?errno:0;
    int passed_read=pread(passed_fd,data,sizeof(data),0)==sizeof(data)&&memcmp(data,"fixture",7)==0?0:EIO;
    int passed_write=pwrite(passed_fd,"x",1,0)<0?errno:0;
    int internet=socket(AF_INET,SOCK_STREAM|SOCK_CLOEXEC,0), internet_error=internet<0?errno:0;
    if (internet>=0) close(internet);
    int local=socket(AF_UNIX,SOCK_STREAM|SOCK_CLOEXEC,0), local_error=local<0?errno:0;
    if (local>=0) close(local);
    int packaged_exec=execute(packaged), copied_exec=execute(copied), vm_read=-1;
    int trace=trace_child(&vm_read);
    char result[512];
    snprintf(result,sizeof(result),"open_path=%d mkdir=%d passed_fd_read=%d passed_fd_write=%d af_inet=%d af_unix=%d apk_exec=%d mutable_exec=%d ptrace=%d process_vm_readv=%d",
             read_path,create_dir,passed_read,passed_write,internet_error,local_error,packaged_exec,copied_exec,trace,vm_read);
    (*env)->ReleaseStringUTFChars(env,marker_arg,marker);
    (*env)->ReleaseStringUTFChars(env,dir_arg,dir);
    (*env)->ReleaseStringUTFChars(env,packaged_arg,packaged);
    (*env)->ReleaseStringUTFChars(env,copied_arg,copied);
    return (*env)->NewStringUTF(env,result);
}
