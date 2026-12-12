#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <wchar.h>

static int report_launch_error(void)
{
    MessageBoxW(NULL,
        L"无法启动心爱桌宠。请完整解压发布包，并保留启动程序旁的 runtime 文件夹。",
        L"心爱桌宠", MB_OK | MB_ICONERROR);
    return 1;
}

int WINAPI wWinMain(HINSTANCE instance, HINSTANCE previous, PWSTR arguments, int show)
{
    (void)instance;
    (void)previous;
    (void)show;

    static const wchar_t child_name[] = L"\\runtime\\Cocoa.Desktop.exe";
    wchar_t child_path[32768];
    const DWORD length = GetModuleFileNameW(NULL, child_path, ARRAYSIZE(child_path));
    if (!length || length == ARRAYSIZE(child_path))
        return report_launch_error();

    wchar_t *directory_end = wcsrchr(child_path, L'\\');
    if (!directory_end || (size_t)(directory_end - child_path) + ARRAYSIZE(child_name) > ARRAYSIZE(child_path))
        return report_launch_error();
    wcscpy(directory_end, child_name);

    // Preserve the caller's original quoting and let the child parse exactly the same argument tail.
    const size_t command_size = wcslen(child_path) + wcslen(arguments) + 4;
    if (command_size > 32767)
        return report_launch_error();
    wchar_t *command = HeapAlloc(GetProcessHeap(), 0, command_size * sizeof(*command));
    if (!command)
        return report_launch_error();
    wcscpy(command, L"\"");
    wcscat(command, child_path);
    wcscat(command, L"\" ");
    wcscat(command, arguments);

    STARTUPINFOW startup = {0};
    startup.cb = sizeof(startup);
    PROCESS_INFORMATION process = {0};
    const BOOL started = CreateProcessW(child_path, command, NULL, NULL, FALSE, 0, NULL, NULL, &startup, &process);
    HeapFree(GetProcessHeap(), 0, command);
    if (!started)
        return report_launch_error();

    CloseHandle(process.hThread);
    DWORD exit_code = 1;
    if (WaitForSingleObject(process.hProcess, INFINITE) == WAIT_OBJECT_0)
        GetExitCodeProcess(process.hProcess, &exit_code);
    CloseHandle(process.hProcess);
    return (int)exit_code;
}
