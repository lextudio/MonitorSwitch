// The Mac application around MonitorSwitch.Mac.dll, which lies next to the bundle. macOS gives permissions, like the one to
// record the screen, to the application that started a program: with this one they belong to MonitorSwitch, not to dotnet.
#include <fcntl.h>
#include <limits.h>
#include <mach-o/dyld.h>
#include <signal.h>
#include <spawn.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/wait.h>
#include <unistd.h>
#include <CoreFoundation/CoreFoundation.h>

extern char **environ;
static pid_t child;

// Without the program it started there is only the one after an update, which ends by itself.
static void stop(int number) { if (child > 0) kill(child, number); else _exit(0); }

// A dotnet whose folder has a .NET 10 runtime.
static int usable(const char *root, char *dotnet) {
    char command[PATH_MAX + 64];
    if (!root || !*root) return 0;
    snprintf(dotnet, PATH_MAX, "%s/dotnet", root);
    snprintf(command, sizeof command, "%s/shared/Microsoft.NETCore.App", root);
    if (access(dotnet, X_OK) != 0) return 0;
    CFURLRef folder = CFURLCreateFromFileSystemRepresentation(NULL, (const UInt8 *)command, (CFIndex)strlen(command), true);
    CFURLEnumeratorRef items = CFURLEnumeratorCreateForDirectoryURL(NULL, folder, kCFURLEnumeratorDefaultBehavior, NULL);
    CFURLRef item;
    int found = 0;
    while (!found && CFURLEnumeratorGetNextURL(items, &item, NULL) == kCFURLEnumeratorSuccess) {
        char path[PATH_MAX];
        if (CFURLGetFileSystemRepresentation(item, true, (UInt8 *)path, sizeof path)) {
            const char *name = strrchr(path, '/');
            found = name && strncmp(name, "/10.", 4) == 0;
        }
    }
    CFRelease(items);
    CFRelease(folder);
    return found;
}

static void complain(CFStringRef text) {
    CFUserNotificationDisplayAlert(0, kCFUserNotificationStopAlertLevel, NULL, NULL, NULL, CFSTR("MonitorSwitch"), text, NULL, NULL, NULL, NULL);
}

int main(int count, char **arguments) {
    char own[PATH_MAX], real[PATH_MAX], program[PATH_MAX], dotnet[PATH_MAX], home[PATH_MAX];
    uint32_t size = sizeof own;
    if (_NSGetExecutablePath(own, &size) != 0 || !realpath(own, real)) return 1;
    for (int i = 0; i < 4; i++) { // MonitorSwitch.app/Contents/MacOS/MonitorSwitch
        char *slash = strrchr(real, '/');
        if (!slash) return 1;
        *slash = 0;
    }
    snprintf(program, sizeof program, "%s/MonitorSwitch.Mac.dll", real);
    if (access(program, R_OK) != 0) { complain(CFSTR("找不到 MonitorSwitch.Mac.dll。请把 MonitorSwitch.app 和其他文件放在同一个文件夹里。")); return 1; }
    snprintf(home, sizeof home, "%s/Library/Application Support/dotnetup/dotnet", getenv("HOME") ?: "");
    if (!usable(getenv("DOTNET_ROOT"), dotnet) && !usable("/usr/local/share/dotnet", dotnet) && !usable(home, dotnet)) {
        complain(CFSTR("需要 .NET 10 运行时。请从 dotnet.microsoft.com 下载安装，再打开 MonitorSwitch。"));
        return 1;
    }
    char **all = calloc((size_t)count + 2, sizeof *all);
    all[0] = dotnet;
    all[1] = program;
    for (int i = 1; i < count; i++) all[i + 1] = arguments[i];
    signal(SIGTERM, stop);
    signal(SIGINT, stop);
    // After an update the program is started again by the one before it, and the permissions stay only while this one runs. All of
    // them inherit this pipe, which ends with the last.
    int line[2];
    if (pipe(line) != 0) return 1;
    fcntl(line[0], F_SETFD, FD_CLOEXEC);
    if (posix_spawn(&child, dotnet, NULL, NULL, all, environ) != 0) return 1;
    close(line[1]);
    int status = 0;
    while (waitpid(child, &status, 0) < 0) { }
    child = 0;
    char byte;
    while (read(line[0], &byte, 1) != 0) { }
    return WIFEXITED(status) ? WEXITSTATUS(status) : 1;
}
