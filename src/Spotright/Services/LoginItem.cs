using Microsoft.Win32;

namespace Spotright.Services;

/// <summary>Start at sign-in through the per-user Run key, launched in the background.</summary>
public static class LoginItem
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
#if DEBUG
    private const string ValueName = "Spotright Dev";
#else
    private const string ValueName = "Spotright";
#endif

    public static void Apply(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        var command = $"\"{Environment.ProcessPath}\" --background";
        if (enabled)
        {
            if (key.GetValue(ValueName) as string != command) key.SetValue(ValueName, command);
        }
        else if (key.GetValue(ValueName) is not null)
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }
}
