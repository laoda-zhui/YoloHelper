using System.Diagnostics;
using System.Security;
using Microsoft.Win32;

namespace YoloStudio.Services;

internal static class InstalledAppRegistration
{
    // This AppId is shared with the per-user Inno Setup installer.
    private const string UninstallKey =
        @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{E5770C82-3D28-46A9-95DA-F46972D4288A}_is1";

    internal static void SyncCurrentVersion()
    {
        var executable = Path.Combine(AppContext.BaseDirectory, "YoloHelper.exe");
        if (!string.Equals(Environment.ProcessPath, executable, StringComparison.OrdinalIgnoreCase)) return;

        try
        {
            using var registration = Registry.CurrentUser.OpenSubKey(UninstallKey, writable: true);
            if (registration is not null) SyncVersion(registration, executable, UpdateService.CurrentVersion);
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or SecurityException)
        {
            Trace.TraceWarning("Could not synchronize the Windows installed app version. {0}", error.Message);
        }
    }

    private static void SyncVersion(RegistryKey registration, string executable, Version currentVersion)
    {
        if (registration.GetValue("Inno Setup: App Path") is not string installedPath ||
            !Path.IsPathFullyQualified(installedPath) ||
            !string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(installedPath)),
                Path.GetDirectoryName(executable), StringComparison.OrdinalIgnoreCase)) return;

        var info = FileVersionInfo.GetVersionInfo(executable);
        var fileVersion = new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart);
        if (info.ProductName != "YoloHelper" || fileVersion.ToString(3) != currentVersion.ToString() ||
            (Version.TryParse(registration.GetValue("DisplayVersion") as string, out var recordedVersion) &&
                recordedVersion > fileVersion)) return;

        SetValue("DisplayName", "YoloHelper", RegistryValueKind.String);
        SetValue("DisplayVersion", currentVersion.ToString(), RegistryValueKind.String);
        SetValue("MajorVersion", currentVersion.Major, RegistryValueKind.DWord);
        SetValue("MinorVersion", currentVersion.Minor, RegistryValueKind.DWord);
        SetValue("VersionMajor", currentVersion.Major, RegistryValueKind.DWord);
        SetValue("VersionMinor", currentVersion.Minor, RegistryValueKind.DWord);

        void SetValue(string name, object value, RegistryValueKind kind)
        {
            if (!Equals(registration.GetValue(name), value)) registration.SetValue(name, value, kind);
        }
    }
}
