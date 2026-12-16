// A menu-bar app can receive a group hangup from a short-lived terminal.
// Keep the Central in its own session. The panel still owns its stdin pipe.
#include <limits.h>
#include <mach-o/dyld.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>

int main(void) {
    char self[PATH_MAX], root[PATH_MAX], electron[PATH_MAX], ui[PATH_MAX];
    uint32_t length = sizeof self;
    if (_NSGetExecutablePath(self, &length) || !realpath(self, root)) return 1;
    char *slash = strrchr(root, '/');
    if (!slash) return 1;
    *slash = 0;
    if (snprintf(electron, sizeof electron, "%s/../Helpers/Electron.app/Contents/MacOS/Electron", root) >= PATH_MAX ||
        snprintf(ui, sizeof ui, "%s/../Resources/central", root) >= PATH_MAX) return 1;
    if (getpgrp() != getpid() && setsid() < 0) return 1;
    execl(electron, electron, ui, (char *)NULL);
    perror("QuotaDesk Central");
    return 1;
}
