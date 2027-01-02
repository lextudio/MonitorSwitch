// The Mac application around MonitorSwitch.Mac.dll, which lies next to the bundle, or inside it in the one of the disk image.
// That one keeps a copy in the folder of the user, which the updates from other computers can change. macOS gives permissions, like the one to
// record the screen, to the application that started a program: with this one they belong to MonitorSwitch, not to dotnet.
#include <copyfile.h>
#include <fcntl.h>
#include <limits.h>
#include <mach-o/dyld.h>
#include <removefile.h>
#include <signal.h>
#include <spawn.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/file.h>
#include <sys/stat.h>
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

// The name of a text in Languages/*.lproj/Localizable.strings; macOS chooses the language.
static void complain(CFStringRef name) {
    CFStringRef text = CFBundleCopyLocalizedString(CFBundleGetMainBundle(), name, name, NULL);
    CFUserNotificationDisplayAlert(0, kCFUserNotificationStopAlertLevel, NULL, NULL, NULL, CFSTR("MonitorSwitch"), text, NULL, NULL, NULL, NULL);
}

// The number in version.txt of a program folder; 0 without one.
static long version(const char *folder) {
    char path[PATH_MAX];
    int major = 0, minor = 0, build = 0;
    snprintf(path, sizeof path, "%s/version.txt", folder);
    FILE *file = fopen(path, "r");
    if (!file) return 0;
    int parts = fscanf(file, "%d.%d.%d", &major, &minor, &build);
    fclose(file);
    return parts < 2 ? 0 : major * 1000000L + minor * 1000L + build;
}

// Puts the program of this application into the folder of the user, unless the one there is as new or runs. 0 when none is there.
static int place(const char *inside, char *folder) {
    char base[PATH_MAX], lock[PATH_MAX], fresh[PATH_MAX], old[PATH_MAX], program[PATH_MAX];
    const char *data = getenv("MONITORSWITCH_DATA"); // for tests, as in the program
    if (data && *data) snprintf(base, sizeof base, "%s", data);
    else snprintf(base, sizeof base, "%s/Library/Application Support/MonitorSwitch", getenv("HOME") ?: "");
    mkdir(base, 0700);
    snprintf(folder, PATH_MAX, "%s/program", base);
    snprintf(lock, sizeof lock, "%s/program.lock", base);
    snprintf(fresh, sizeof fresh, "%s/program.new", base);
    snprintf(old, sizeof old, "%s/program.old", base);
    snprintf(program, sizeof program, "%s/MonitorSwitch.Mac.dll", folder);
    // The programs started from here inherit it, so it is held while one of them runs.
    int held = open(lock, O_CREAT | O_RDWR, 0600);
    if (held >= 0 && flock(held, LOCK_EX | LOCK_NB) == 0 && (access(program, R_OK) != 0 || version(inside) > version(folder))) {
        removefile(fresh, NULL, REMOVEFILE_RECURSIVE);
        removefile(old, NULL, REMOVEFILE_RECURSIVE);
        // Without the extended attributes: one of them says that the files were downloaded.
        if (copyfile(inside, fresh, NULL, COPYFILE_RECURSIVE | COPYFILE_DATA | COPYFILE_STAT) == 0) {
            int had = rename(folder, old) == 0;
            if (rename(fresh, folder) != 0 && had) rename(old, folder);
        }
        removefile(fresh, NULL, REMOVEFILE_RECURSIVE);
        removefile(old, NULL, REMOVEFILE_RECURSIVE);
    }
    return access(program, R_OK) == 0;
}

int main(int count, char **arguments) {
    char own[PATH_MAX], real[PATH_MAX], inside[PATH_MAX], program[PATH_MAX], dotnet[PATH_MAX], home[PATH_MAX];
    uint32_t size = sizeof own;
    if (_NSGetExecutablePath(own, &size) != 0 || !realpath(own, real)) return 1;
    for (int i = 0; i < 4; i++) { // MonitorSwitch.app/Contents/MacOS/MonitorSwitch
        if (i == 3) setenv("MONITORSWITCH_APP", real, 1); // the program shows it in the Finder
        char *slash = strrchr(real, '/');
        if (!slash) return 1;
        *slash = 0;
        if (i == 1) snprintf(inside, sizeof inside, "%s/Resources/program", real);
    }
    if (access(inside, R_OK) == 0 && !place(inside, real)) { complain(CFSTR("NoPlace")); return 1; }
    snprintf(program, sizeof program, "%s/MonitorSwitch.Mac.dll", real);
    if (access(program, R_OK) != 0) { complain(CFSTR("NoProgram")); return 1; }
    snprintf(home, sizeof home, "%s/Library/Application Support/dotnetup/dotnet", getenv("HOME") ?: "");
    if (!usable(getenv("DOTNET_ROOT"), dotnet) && !usable("/usr/local/share/dotnet", dotnet) && !usable(home, dotnet)) {
        complain(CFSTR("NoRuntime"));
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
