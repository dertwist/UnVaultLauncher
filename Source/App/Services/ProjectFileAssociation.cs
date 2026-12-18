using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace UnVault.App.Services;

/// <summary>Offer UnVault for this user only. Windows owns the user's choice of default app.</summary>
[SupportedOSPlatform("windows")]
internal static class ProjectFileAssociation
{
    private const string ProgId = "UnVaultLauncher.Project";
    private const string OpenWith = @".uproject\OpenWithProgids";
    private const string Switch = @"SystemFileAssociations\.uproject\shell\UnVaultSwitchVersion";
    private const string OpenCommand = ProgId + @"\shell\open\command";

    internal static bool IsRegistered()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Classes\" + OpenCommand);
        return string.Equals(key?.GetValue(null) as string, $"\"{Environment.ProcessPath}\" \"%1\"", StringComparison.OrdinalIgnoreCase);
    }

    internal static void SetEnabled(bool enabled)
    {
        using var classes = Registry.CurrentUser.CreateSubKey(@"Software\Classes");
        SetEnabled(classes, Environment.ProcessPath!, enabled);
        SHChangeNotify(0x08000000, 0, 0, 0); // SHCNE_ASSOCCHANGED
    }

    internal static void SetEnabled(RegistryKey classes, string exe, bool enabled)
    {
        if (!enabled)
        {
            using var handlers = classes.OpenSubKey(OpenWith, writable: true);
            handlers?.DeleteValue(ProgId, throwOnMissingValue: false);
            classes.DeleteSubKeyTree(Switch, throwOnMissingSubKey: false);
            classes.DeleteSubKeyTree(ProgId, throwOnMissingSubKey: false);
            return;
        }

        using var project = classes.CreateSubKey(ProgId);
        project.SetValue("", Strings.UnrealProjectFileType);
        using var icon = project.CreateSubKey("DefaultIcon");
        icon.SetValue("", $"\"{exe}\",0");
        using var openWith = classes.CreateSubKey(OpenWith);
        openWith.SetValue(ProgId, "");
        using var verb = classes.CreateSubKey(Switch);
        verb.SetValue("", Strings.SwitchEngineVersion + " (UnVault)");
        verb.SetValue("Icon", $"\"{exe}\",0");
        using var command = verb.CreateSubKey("command");
        command.SetValue("", $"\"{exe}\" --switch-version \"%1\"");
        using var open = classes.CreateSubKey(OpenCommand);
        open.SetValue("", $"\"{exe}\" \"%1\"");
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, nint item1, nint item2);
}
