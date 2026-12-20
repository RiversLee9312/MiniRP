#include <dlfcn.h>
#include <pthread.h>
#include <stdio.h>
#include <string.h>

static void (*stop_window)(void);

static void *watch_input(void *arg) {
    while (getchar() != EOF) { }
    stop_window();
    return NULL;
}

int main(int argc, char **argv) {
    if (argc != 2) return 2;
    void *library = dlopen(argv[1], RTLD_LOCAL | RTLD_NOW);
    if (!library) return 2;
    int (*run_window)(const char *) = (int (*)(const char *))dlsym(library, "minirp_window_run");
    stop_window = (void (*)(void))dlsym(library, "minirp_window_stop");
    if (!run_window || !stop_window) return 2;

    char url[512];
    if (!fgets(url, sizeof(url), stdin)) return 2;
    url[strcspn(url, "\r\n")] = 0;
    pthread_t watcher;
    if (pthread_create(&watcher, NULL, watch_input, NULL) != 0) return 2;
    pthread_detach(watcher);
    return run_window(url);
}
