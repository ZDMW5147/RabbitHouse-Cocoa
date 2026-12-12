using System;
using Microsoft.Win32;

namespace Cocoa.Desktop;

internal static class StartupRegistration
{
    private const string ValueName = "CocoaRabbitHouse";
    public static void Apply(bool enabled)
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
        if (key == null) throw new InvalidOperationException("无法访问当前用户的启动项");
        if (enabled)
        {
            var path = Program.PublishedLauncher() ?? Environment.ProcessPath
                ?? throw new InvalidOperationException("无法确定程序位置");
            string command = "\"" + path + "\"";
            if (Program.Portable) command += " --portable";
            key.SetValue(ValueName, command, RegistryValueKind.String);
        }
        else if (key.GetValue(ValueName) != null) key.DeleteValue(ValueName, false);
    }
}
