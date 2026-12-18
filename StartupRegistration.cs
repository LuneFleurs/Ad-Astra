using System;
using System.IO;
using Microsoft.Win32;

namespace AdAstra;

internal sealed class StartupRegistration(RegistryKey user, string executable)
{
    internal const string LoginArgument = "--startup";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = Program.AppName;
    private const string Suffix = "\" " + LoginArgument;
    private readonly string command = $"\"{executable}{Suffix}";
    private readonly string fileName = Path.GetFileName(executable);

    private string? RegisteredCommand()
    {
        using var key = user.OpenSubKey(RunKey);
        if (key?.GetValue(ValueName) is not string value || value.Length <= Suffix.Length + 1 ||
            !value.StartsWith('"') || !value.EndsWith(Suffix, StringComparison.Ordinal)) return null;

        // Recognize our quoted executable and login flag, not just a matching Run value name.
        var path = value.AsSpan()[1..^Suffix.Length];
        return Path.IsPathFullyQualified(path) && !path.Contains('"') &&
            Path.GetFileName(path).Equals(fileName.AsSpan(), StringComparison.OrdinalIgnoreCase) ? value : null;
    }

    internal void UpdatePathIfEnabled()
    {
        if (RegisteredCommand() is string registered && !registered.Equals(command, StringComparison.OrdinalIgnoreCase))
            Enabled = true;
    }

    public bool Enabled
    {
        get => RegisteredCommand() != null;
        set
        {
            if (value)
            {
                using var key = user.CreateSubKey(RunKey);
                key.SetValue(ValueName, command, RegistryValueKind.String);
            }
            else
            {
                using var key = user.OpenSubKey(RunKey, writable: true);
                key?.DeleteValue(ValueName, throwOnMissingValue: false);
            }
        }
    }
}
