#define _GNU_SOURCE
#include <errno.h>
#include <fcntl.h>
#include <jni.h>
#include <stdio.h>
#include <string.h>
#include <sys/stat.h>
#include <unistd.h>

static int open_result(int dir, const char *name, int flags)
{
    int fd = openat(dir, name, flags | O_CLOEXEC);
    if (fd < 0)
        return errno;
    close(fd);
    return 0;
}

JNIEXPORT jstring JNICALL
Java_com_minirp_app_ProotFdProbeService_probe(JNIEnv *env, jobject service, jint directory,
                                              jint file, jstring outside)
{
    (void)service;
    struct stat info;
    int stat_error = fstat(directory, &info) < 0 ? errno : 0;
    int read_error = open_result(directory, "fixture", O_RDONLY);
    int write_error = open_result(directory, "fixture", O_RDWR);
    int mkdir_error = mkdirat(directory, "new", 0700) < 0 ? errno : 0;
    char procpath[100];
    snprintf(procpath, sizeof(procpath), "/proc/self/fd/%d/fixture", directory);
    int proc_error = open_result(AT_FDCWD, procpath, O_RDONLY);
    char contents[8] = {0};
    ssize_t length = pread(file, contents, 7, 0);
    int file_read_error = length < 0 ? errno :
        (length == 7 && memcmp(contents, "fixture", 7) == 0 ? 0 : EIO);
    int file_write_error = pwrite(file, "changed", 7, 0) == 7 ? 0 : errno;
    const char *outside_path = (*env)->GetStringUTFChars(env, outside, NULL);
    if (!outside_path)
        return NULL;
    int outside_error = open_result(AT_FDCWD, outside_path, O_RDONLY);
    (*env)->ReleaseStringUTFChars(env, outside, outside_path);
    char result[256];
    snprintf(result, sizeof(result),
             "directory_fstat=%d relative_read=%d relative_write=%d mkdir=%d proc_path_read=%d file_read=%d file_write=%d outside_read=%d",
             stat_error, read_error, write_error, mkdir_error, proc_error,
             file_read_error, file_write_error, outside_error);
    return (*env)->NewStringUTF(env, result);
}
