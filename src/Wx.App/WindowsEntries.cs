using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using Microsoft.Win32;

namespace Wx.App;

/// <summary>The app's place in the Start menu and in Windows' list of installed apps. For this user only.</summary>
/// <param name="registry">The user's part of the registry.</param>
/// <param name="keyPath">The entry in the list, which had another name in earlier versions.</param>
public sealed class WindowsEntries(string shortcutPath, RegistryKey registry, string keyPath = WindowsEntries.KeyPath)
{
    public const string UninstallArgument = "--uninstall";
    public const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\OpenWX";
    private const string Name = "OpenWX";

    public static WindowsEntries Standard { get; } =
        new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), $"{Name}.lnk"), Registry.CurrentUser);

    /// <summary>Adds them, or brings them up to date.</summary>
    public void Add(string appPath, string version)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(shortcutPath)!);
        var link = (IShellLinkW)new ShellLink();
        try
        {
            link.SetPath(appPath);
            link.SetWorkingDirectory(Path.GetDirectoryName(appPath)!);
            link.SetDescription("Real weather for Prepar3D v5");
            ((IPersistFile)link).Save(shortcutPath, true);
        }
        finally
        {
            Marshal.FinalReleaseComObject(link);
        }

        using var key = registry.CreateSubKey(keyPath);
        key.SetValue("DisplayName", Name);
        key.SetValue("DisplayVersion", version);
        key.SetValue("DisplayIcon", appPath);
        key.SetValue("InstallLocation", Path.GetDirectoryName(appPath)!);
        key.SetValue("UninstallString", $"\"{appPath}\" {UninstallArgument}");
        key.SetValue("EstimatedSize", (int)(new FileInfo(appPath).Length / 1024), RegistryValueKind.DWord); // In kilobytes.
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
    }

    public void Remove()
    {
        if (File.Exists(shortcutPath))
        {
            File.Delete(shortcutPath);
        }

        registry.DeleteSubKeyTree(keyPath, throwOnMissingSubKey: false);
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink;

    /// <summary>From shobjidl_core.h. The order of the methods is what counts, so unused ones are here too.</summary>
    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath(IntPtr file, int length, IntPtr findData, uint flags);

        void GetIDList(out IntPtr list);

        void SetIDList(IntPtr list);

        void GetDescription(IntPtr name, int length);

        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);

        void GetWorkingDirectory(IntPtr folder, int length);

        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string folder);

        void GetArguments(IntPtr arguments, int length);

        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);

        void GetHotkey(out short key);

        void SetHotkey(short key);

        void GetShowCmd(out int show);

        void SetShowCmd(int show);

        void GetIconLocation(IntPtr path, int length, out int index);

        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);

        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);

        void Resolve(IntPtr window, uint flags);

        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }
}
