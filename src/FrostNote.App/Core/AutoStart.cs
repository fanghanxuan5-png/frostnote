using System.IO;
using Microsoft.Win32;

namespace FrostNote.App.Core;

/// <summary>
/// 开机自启走 HKCU\...\Run：不需要管理员、不写系统目录，卸载时删值即可。
/// </summary>
public static class AutoStart
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "FrostNote";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
            var value = key?.GetValue(ValueName) as string;
            return !string.IsNullOrWhiteSpace(value);
        }
        catch (Exception ex)
        {
            AppLog.Write("AutoStart.IsEnabled 失败: " + ex.Message);
            return false;
        }
    }

    public static void Set(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
            if (key is null) return;

            if (enabled)
            {
                var exe = Environment.ProcessPath
                          ?? Path.ChangeExtension(typeof(AutoStart).Assembly.Location, ".exe");
                key.SetValue(ValueName, $"\"{exe}\"");
            }
            else if (key.GetValue(ValueName) is not null)
            {
                key.DeleteValue(ValueName, false);
            }
        }
        catch (Exception ex)
        {
            AppLog.Write("AutoStart.Set 失败: " + ex.Message);
        }
    }
}
