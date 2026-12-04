using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;

namespace ServiceLib.Common;

/// <summary>
/// Installs Detour into <c>%ProgramFiles%\Detour</c> with administrator-only write permissions so non-admin
/// processes can't swap Detour.exe, its DLLs, or the cores it runs elevated (xray, sing-box, winws).
/// Once installed there, <see cref="AppFolderAccess.NonAdminWriters"/> returns empty and logon autorun works
/// without a UAC prompt.
/// </summary>
public static class ProgramFilesInstall
{
    public const string InstallArg = "--install-programfiles";
    public const string UninstallArg = "--uninstall-programfiles";
    private const string UninstallRegPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + Global.AppName;
    private const string _tag = "ProgramFilesInstall";

    /// <summary>Top-level directories skipped when copying a portable folder into Program Files.</summary>
    private static readonly HashSet<string> SkipTopDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "guiTemps",
        "guiLogs",
        "guiBackups",
    };

    /// <summary>User data directories kept intact when upgrading an existing Program Files install.</summary>
    private static readonly HashSet<string> PreserveOnUpgradeDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "guiConfigs",
        "binConfigs",
    };

    /// <summary>Processes Detour may spawn from its folder that would lock files during install/uninstall.</summary>
    private static readonly string[] ChildProcessNames =
    [
        "xray", "sing-box", "winws", "ciadpi", "tor", "lyrebird", "usque", "TgWsProxy",
    ];

    public static string DefaultInstallDir =>
        OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Global.AppName)
            : string.Empty;

    public static string StartMenuShortcutPath =>
        OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), $"{Global.AppName}.lnk")
            : string.Empty;

    /// <summary>True when running on Windows from a folder writable without admin rights (offer Program Files install).</summary>
    public static bool CanOfferInstall(string baseDir)
    {
        if (!OperatingSystem.IsWindows() || baseDir.IsNullOrEmpty())
        {
            return false;
        }
        var target = DefaultInstallDir;
        if (target.IsNullOrEmpty() || IsSameOrNested(baseDir, target))
        {
            return false;
        }
        return File.Exists(Path.Combine(baseDir, $"{Global.AppName}.exe"))
               && AppFolderAccess.NonAdminWriters(baseDir).Count > 0;
    }

    /// <summary>
    /// True when Detour was started without admin rights from a locked admin-only install directory (such as
    /// Program Files): running un-elevated would silently split off to an empty %LOCALAPPDATA%\v2rayN profile and
    /// copy cores into a user-writable folder. Elevating up front avoids both.
    /// </summary>
    public static bool ShouldElevateBeforeInit(string baseDir, bool isAdmin)
    {
        if (!OperatingSystem.IsWindows() || isAdmin || baseDir.IsNullOrEmpty())
        {
            return false;
        }
        if (File.Exists(Path.Combine(baseDir, "NotStoreConfigHere.txt")))
        {
            return false;
        }
        if (!IsInsideProgramFiles(baseDir))
        {
            return false;
        }
        return AppFolderAccess.NonAdminWriters(baseDir).Count == 0;
    }

    public static bool IsInsideProgramFiles(string dir)
    {
        if (!OperatingSystem.IsWindows() || dir.IsNullOrEmpty())
        {
            return false;
        }
        var norm = NormalizeDir(dir);
        foreach (var pf in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                 })
        {
            if (pf.IsNotEmpty() && norm.StartsWith(NormalizeDir(pf), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    public static bool IsSameOrNested(string pathA, string pathB)
    {
        var a = NormalizeDir(pathA);
        var b = NormalizeDir(pathB);
        return a.Equals(b, StringComparison.OrdinalIgnoreCase)
               || a.StartsWith(b, StringComparison.OrdinalIgnoreCase)
               || b.StartsWith(a, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeDir(string path)
    {
        var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return full + Path.DirectorySeparatorChar;
    }

    /// <summary>
    /// Validates source and target paths before copying: source must contain Detour.exe and paths must not overlap.
    /// Returns null when valid, otherwise a user-readable error reason.
    /// </summary>
    public static string? ValidateCopyPaths(string sourceDir, string targetDir)
    {
        if (sourceDir.IsNullOrEmpty() || targetDir.IsNullOrEmpty())
        {
            return "Source or target directory is empty.";
        }
        if (!Directory.Exists(sourceDir) || !File.Exists(Path.Combine(sourceDir, $"{Global.AppName}.exe")))
        {
            return $"Detour.exe not found in {sourceDir}.";
        }
        if (IsSameOrNested(sourceDir, targetDir))
        {
            return "Source and target directories must not overlap.";
        }
        return null;
    }

    /// <summary>
    /// Copies Detour and its bundled cores/tools from <paramref name="sourceDir"/> into <paramref name="targetDir"/>.
    /// Skips transient folders (guiTemps, guiLogs, guiBackups), *.old leftovers, and NotStoreConfigHere.txt.
    /// When <paramref name="targetDir"/> already has guiConfigs (reinstall/upgrade), existing settings are preserved.
    /// </summary>
    public static int CopyAppTree(string sourceDir, string targetDir)
    {
        var err = ValidateCopyPaths(sourceDir, targetDir);
        if (err != null)
        {
            throw new InvalidOperationException(err);
        }

        var existingConfigs = Directory.Exists(Path.Combine(targetDir, "guiConfigs"));
        Directory.CreateDirectory(targetDir);
        var copied = 0;

        foreach (var srcFile in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(sourceDir, srcFile);
            if (ShouldSkipRelativePath(rel, preserveTargetConfigs: existingConfigs))
            {
                continue;
            }
            var dstFile = Path.Combine(targetDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dstFile)!);
            File.Copy(srcFile, dstFile, overwrite: true);
            copied++;
        }

        return copied;
    }

    /// <summary>Pure filter for files copied during Program Files installation.</summary>
    public static bool ShouldSkipRelativePath(string relativePath, bool preserveTargetConfigs)
    {
        if (relativePath.IsNullOrEmpty())
        {
            return true;
        }
        if (relativePath.EndsWith(".old", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        var parts = relativePath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (parts.Length == 1 && parts[0].Equals("NotStoreConfigHere.txt", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (parts.Length > 1 && SkipTopDirs.Contains(parts[0]))
        {
            return true;
        }
        if (preserveTargetConfigs && parts.Length > 1 && PreserveOnUpgradeDirs.Contains(parts[0]))
        {
            return true;
        }
        return false;
    }

    /// <summary>
    /// Builds a protected ACL allowing writes ONLY to SYSTEM and Administrators, and read+execute to Users.
    /// Non-admin processes cannot drop DLLs or overwrite binaries anywhere inside the folder tree.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static DirectorySecurity BuildLockedDirectorySecurity()
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
            FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
        return security;
    }

    /// <summary>Applies the admin-only write ACL to <paramref name="targetDir"/> and every existing subdirectory/file.</summary>
    [SupportedOSPlatform("windows")]
    public static void LockPermissions(string targetDir)
    {
        var security = BuildLockedDirectorySecurity();
        new DirectoryInfo(targetDir).SetAccessControl(security);
        // Reset child inheritance so files moved/copied with custom user-writable ACEs inherit the locked parent ACL.
        foreach (var sub in Directory.EnumerateDirectories(targetDir, "*", SearchOption.AllDirectories))
        {
            var di = new DirectoryInfo(sub);
            var acl = di.GetAccessControl();
            acl.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
            foreach (FileSystemAccessRule rule in acl.GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier)))
            {
                acl.RemoveAccessRuleSpecific(rule);
            }
            di.SetAccessControl(acl);
        }
        foreach (var file in Directory.EnumerateFiles(targetDir, "*", SearchOption.AllDirectories))
        {
            var fi = new FileInfo(file);
            var acl = fi.GetAccessControl();
            acl.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
            foreach (FileSystemAccessRule rule in acl.GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier)))
            {
                acl.RemoveAccessRuleSpecific(rule);
            }
            fi.SetAccessControl(acl);
        }
    }

    /// <summary>
    /// Runs the full elevated installation into <c>%ProgramFiles%\Detour</c>: stops child processes under the
    /// source/target folders, copies the app tree, locks folder ACLs, creates an admin-flagged Start Menu shortcut,
    /// registers Windows Add/Remove Programs, and cleans up old portable autorun entries.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static (bool Ok, string Message) InstallElevated(string sourceDir, string? targetDir = null)
    {
        if (!Utils.IsAdministrator())
        {
            return (false, "Administrator rights are required to install into Program Files.");
        }

        targetDir ??= DefaultInstallDir;
        var invalid = ValidateCopyPaths(sourceDir, targetDir);
        if (invalid != null)
        {
            return (false, invalid);
        }

        try
        {
            StopProcessesInFolder(targetDir, includeDetour: true);
            WaitForProcessesToExit(sourceDir, Global.AppName, timeoutMs: 6000);
            StopProcessesInFolder(sourceDir, includeDetour: false);

            CopyAppTree(sourceDir, targetDir);
            LockPermissions(targetDir);

            var writers = AppFolderAccess.NonAdminWriters(targetDir);
            if (writers.Count > 0)
            {
                return (false, $"Folder permissions could not be locked (still writable by: {string.Join(", ", writers)}).");
            }

            var installedExe = Path.Combine(targetDir, $"{Global.AppName}.exe");
            CreateStartMenuShortcut(installedExe, targetDir);
            RegisterUninstaller(targetDir, installedExe);
            RemovePortableAutoRun(sourceDir);

            Logging.SaveLog($"{_tag}: installed to {targetDir}");
            return (true, targetDir);
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
            return (false, ex.Message);
        }
    }

    /// <summary>
    /// Removes Detour's Start Menu shortcut, Uninstall registry entry, autorun entries, and child processes,
    /// then schedules deletion of <c>%ProgramFiles%\Detour</c> after the current process exits.
    /// Refuses any directory other than <see cref="DefaultInstallDir"/> as a safety guard.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static (bool Ok, string Message) UninstallElevated(string targetDir)
    {
        if (!Utils.IsAdministrator())
        {
            return (false, "Administrator rights are required to uninstall from Program Files.");
        }
        if (!NormalizeDir(targetDir).Equals(NormalizeDir(DefaultInstallDir), StringComparison.OrdinalIgnoreCase))
        {
            return (false, $"Refusing to uninstall unexpected directory: {targetDir}");
        }

        try
        {
            StopProcessesInFolder(targetDir, includeDetour: false);
            RemovePortableAutoRun(targetDir);
            AutoStartupHandler.RemoveLegacyAutoRuns();

            var shortcut = StartMenuShortcutPath;
            if (File.Exists(shortcut))
            {
                File.Delete(shortcut);
            }
            Registry.LocalMachine.DeleteSubKeyTree(UninstallRegPath, throwOnMissingSubKey: false);
            ScheduleDirectoryRemoval(targetDir);
            return (true, targetDir);
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
            return (false, ex.Message);
        }
    }

    /// <summary>Starts Detour elevated with <see cref="InstallArg"/> to copy the current portable folder into Program Files.</summary>
    [SupportedOSPlatform("windows")]
    public static bool LaunchElevatedInstall(string sourceDir)
    {
        var exe = Path.Combine(sourceDir, $"{Global.AppName}.exe");
        if (!File.Exists(exe))
        {
            return false;
        }
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                WorkingDirectory = sourceDir,
                UseShellExecute = true,
                Verb = "runas",
            };
            psi.ArgumentList.Add(InstallArg);
            psi.ArgumentList.Add(sourceDir);
            return Process.Start(psi) != null;
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
            return false;
        }
    }

    /// <summary>Starts Detour elevated with <see cref="UninstallArg"/>.</summary>
    [SupportedOSPlatform("windows")]
    public static bool LaunchElevatedUninstall(string exePath)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? DefaultInstallDir,
                UseShellExecute = true,
                Verb = "runas",
            };
            psi.ArgumentList.Add(UninstallArg);
            return Process.Start(psi) != null;
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
            return false;
        }
    }

    [SupportedOSPlatform("windows")]
    private static void StopProcessesInFolder(string folder, bool includeDetour)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }
        var prefix = NormalizeDir(folder);
        var currentPid = Environment.ProcessId;
        var names = includeDetour ? ChildProcessNames.Append(Global.AppName) : ChildProcessNames;
        foreach (var name in names)
        {
            foreach (var p in Process.GetProcessesByName(name))
            {
                try
                {
                    if (p.Id == currentPid)
                    {
                        continue;
                    }
                    var path = p.MainModule?.FileName;
                    if (path != null && path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        p.Kill(entireProcessTree: true);
                        p.WaitForExit(3000);
                    }
                }
                catch
                {
                    // process already exited or inaccessible
                }
                finally
                {
                    p.Dispose();
                }
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static void WaitForProcessesToExit(string folder, string processName, int timeoutMs)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }
        var prefix = NormalizeDir(folder);
        var currentPid = Environment.ProcessId;
        var deadline = Environment.TickCount64 + timeoutMs;
        foreach (var p in Process.GetProcessesByName(processName))
        {
            try
            {
                if (p.Id == currentPid)
                {
                    continue;
                }
                var path = p.MainModule?.FileName;
                if (path != null && path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    var remaining = (int)Math.Max(100, deadline - Environment.TickCount64);
                    p.WaitForExit(remaining);
                }
            }
            catch
            {
                // already exited or inaccessible
            }
            finally
            {
                p.Dispose();
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static void CreateStartMenuShortcut(string exePath, string workDir)
    {
        var lnkPath = StartMenuShortcutPath;
        var shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType == null)
        {
            return;
        }
        object? shell = null;
        object? shortcut = null;
        try
        {
            shell = Activator.CreateInstance(shellType);
            if (shell == null)
            {
                return;
            }
            shortcut = shellType.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, [lnkPath]);
            if (shortcut == null)
            {
                return;
            }
            var scType = shortcut.GetType();
            scType.InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, shortcut, [exePath]);
            scType.InvokeMember("WorkingDirectory", System.Reflection.BindingFlags.SetProperty, null, shortcut, [workDir]);
            scType.InvokeMember("IconLocation", System.Reflection.BindingFlags.SetProperty, null, shortcut, [$"{exePath},0"]);
            scType.InvokeMember("Description", System.Reflection.BindingFlags.SetProperty, null, shortcut, ["Detour VPN"]);
            scType.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, shortcut, null);
        }
        finally
        {
            if (shortcut != null)
            {
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shortcut);
            }
            if (shell != null)
            {
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
            }
        }

        // Set ShellLink SLDF_RUNAS_USER flag (byte 0x15, bit 0x20) so the shortcut elevates cleanly on click.
        SetShortcutRunAsAdmin(lnkPath);
    }

    /// <summary>Sets the standard Windows .lnk "Run as administrator" bit (SLDF_RUNAS_USER) in the header.</summary>
    public static void SetShortcutRunAsAdmin(string lnkPath)
    {
        if (!File.Exists(lnkPath))
        {
            return;
        }
        using var fs = new FileStream(lnkPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        if (fs.Length < 0x16)
        {
            return;
        }
        fs.Seek(0x15, SeekOrigin.Begin);
        var b = fs.ReadByte();
        if (b >= 0)
        {
            fs.Seek(0x15, SeekOrigin.Begin);
            fs.WriteByte((byte)(b | 0x20));
        }
    }

    [SupportedOSPlatform("windows")]
    private static void RegisterUninstaller(string installDir, string exePath)
    {
        using var key = Registry.LocalMachine.CreateSubKey(UninstallRegPath, writable: true);
        if (key == null)
        {
            return;
        }
        key.SetValue("DisplayName", Global.AppName, RegistryValueKind.String);
        key.SetValue("DisplayVersion", AppUpdateManager.CurrentVersion, RegistryValueKind.String);
        key.SetValue("Publisher", Global.AppName, RegistryValueKind.String);
        key.SetValue("InstallLocation", installDir, RegistryValueKind.String);
        key.SetValue("DisplayIcon", $"{exePath},0", RegistryValueKind.String);
        key.SetValue("UninstallString", $"\"{exePath}\" {UninstallArg}", RegistryValueKind.String);
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
    }

    [SupportedOSPlatform("windows")]
    private static void RemovePortableAutoRun(string dir)
    {
        var taskName = $"{Global.AutoRunName}_{Utils.GetMd5(NormalizeDir(dir))}";
        var taskNameNoSlash = $"{Global.AutoRunName}_{Utils.GetMd5(NormalizeDir(dir).TrimEnd(Path.DirectorySeparatorChar))}";
        foreach (var name in new[] { taskName, taskNameNoSlash }.Distinct())
        {
            WindowsUtils.RegWriteValue(Global.AutoRunRegPath, name, "");
            AutoStartupHandler.AutoStartTaskService(name, "", "");
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ScheduleDirectoryRemoval(string targetDir)
    {
        // Only called after verifying targetDir == %ProgramFiles%\Detour.
        var psi = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("/c");
        psi.ArgumentList.Add($"timeout /t 2 /nobreak >nul & rmdir /s /q \"{targetDir}\"");
        Process.Start(psi);
    }
}
