using Microsoft.Win32;

namespace Unity.Desktop;

internal static class StartupSettings
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run", Name = "UnityWindows";
    public static bool Enabled
    {
        get { using var key = Registry.CurrentUser.OpenSubKey(Key); return key?.GetValue(Name) is string command && command == Command; }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(Key);
            if (value) key.SetValue(Name, Command); else key.DeleteValue(Name, false);
        }
    }
    private static string Command => "\"" + Environment.ProcessPath + "\" --background";
}

