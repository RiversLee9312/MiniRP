#ifndef MINIRP_PROOT_SANDBOX_H
#define MINIRP_PROOT_SANDBOX_H

#include <limits.h>

typedef struct minirp_sandbox_launch {
    char executable[PATH_MAX];
    char root[PATH_MAX];
    char workspace[PATH_MAX];
    char temporary[PATH_MAX];
    char workspace_bind[PATH_MAX + 16];
    char temporary_bind[PATH_MAX + 16];
    char loader_environment[PATH_MAX + 32];
    char control_environment[PATH_MAX + 32];
    char links_environment[PATH_MAX + 32];
    char *argv[40];
    char *envp[8];
} minirp_sandbox_launch;

/* Prepare the application-level PRoot worker boundary. The three arguments
 * must be trusted, independently staged directories of one run, not guest
 * supplied paths. This is not a kernel-enforced multi-tenant file sandbox. */
int minirp_sandbox_prepare(minirp_sandbox_launch *launch, const char *root,
                           const char *workspace, const char *temporary);

/* Called by the trusted single-threaded supervisor before fork/exec. Only the
 * protocol's standard streams may be inherited by the PRoot worker. */
int minirp_sandbox_close_inherited(void);

#endif
