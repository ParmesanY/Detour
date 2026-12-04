using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace ServiceLib.Tests.Common;

public class ProgramFilesInstallTests
{
    [Test]
    public async Task ShouldSkipRelativePath_SkipsTempsLogsOldAndPreservesExistingConfigs()
    {
        await Assert.That(ProgramFilesInstall.ShouldSkipRelativePath("Detour.exe", preserveTargetConfigs: false)).IsFalse();
        await Assert.That(ProgramFilesInstall.ShouldSkipRelativePath(Path.Combine("bin", "xray", "xray.exe"), preserveTargetConfigs: true)).IsFalse();
        await Assert.That(ProgramFilesInstall.ShouldSkipRelativePath("Detour.exe.old", preserveTargetConfigs: false)).IsTrue();
        await Assert.That(ProgramFilesInstall.ShouldSkipRelativePath("NotStoreConfigHere.txt", preserveTargetConfigs: false)).IsTrue();
        await Assert.That(ProgramFilesInstall.ShouldSkipRelativePath(Path.Combine("guiTemps", "a.tmp"), preserveTargetConfigs: false)).IsTrue();
        await Assert.That(ProgramFilesInstall.ShouldSkipRelativePath(Path.Combine("guiLogs", "log.txt"), preserveTargetConfigs: false)).IsTrue();
        await Assert.That(ProgramFilesInstall.ShouldSkipRelativePath(Path.Combine("guiBackups", "b.zip"), preserveTargetConfigs: false)).IsTrue();

        // First install copies guiConfigs; upgrade preserves existing target guiConfigs.
        await Assert.That(ProgramFilesInstall.ShouldSkipRelativePath(Path.Combine("guiConfigs", "guiNConfig.json"), preserveTargetConfigs: false)).IsFalse();
        await Assert.That(ProgramFilesInstall.ShouldSkipRelativePath(Path.Combine("guiConfigs", "guiNConfig.json"), preserveTargetConfigs: true)).IsTrue();
        await Assert.That(ProgramFilesInstall.ShouldSkipRelativePath(Path.Combine("binConfigs", "config.json"), preserveTargetConfigs: true)).IsTrue();
    }

    [Test]
    public async Task CopyAppTree_CopiesFilesMigratesFirstInstallAndPreservesConfigsOnUpgrade()
    {
        var root = Path.Combine(Path.GetTempPath(), "detour-pf-test-" + Guid.NewGuid().ToString("N"));
        var src = Path.Combine(root, "portable");
        var dst = Path.Combine(root, "installed");
        try
        {
            Directory.CreateDirectory(Path.Combine(src, "bin", "xray"));
            Directory.CreateDirectory(Path.Combine(src, "guiConfigs"));
            Directory.CreateDirectory(Path.Combine(src, "guiLogs"));
            Directory.CreateDirectory(Path.Combine(src, "guiTemps"));

            File.WriteAllText(Path.Combine(src, "Detour.exe"), "v1");
            File.WriteAllText(Path.Combine(src, "Detour.exe.old"), "stale");
            File.WriteAllText(Path.Combine(src, "NotStoreConfigHere.txt"), "");
            File.WriteAllText(Path.Combine(src, "bin", "xray", "xray.exe"), "xray");
            File.WriteAllText(Path.Combine(src, "guiConfigs", "guiNConfig.json"), "{\"v\":1}");
            File.WriteAllText(Path.Combine(src, "guiLogs", "a.log"), "log");
            File.WriteAllText(Path.Combine(src, "guiTemps", "t.tmp"), "tmp");

            // First install: migrates guiConfigs, skips temps/logs/*.old/NotStoreConfigHere.txt.
            var count = ProgramFilesInstall.CopyAppTree(src, dst);
            await Assert.That(count).IsEqualTo(3);
            await Assert.That(File.ReadAllText(Path.Combine(dst, "Detour.exe"))).IsEqualTo("v1");
            await Assert.That(File.Exists(Path.Combine(dst, "bin", "xray", "xray.exe"))).IsTrue();
            await Assert.That(File.ReadAllText(Path.Combine(dst, "guiConfigs", "guiNConfig.json"))).IsEqualTo("{\"v\":1}");
            await Assert.That(File.Exists(Path.Combine(dst, "Detour.exe.old"))).IsFalse();
            await Assert.That(File.Exists(Path.Combine(dst, "NotStoreConfigHere.txt"))).IsFalse();
            await Assert.That(Directory.Exists(Path.Combine(dst, "guiLogs"))).IsFalse();
            await Assert.That(Directory.Exists(Path.Combine(dst, "guiTemps"))).IsFalse();

            // Upgrade over existing install: updates Detour.exe, keeps existing guiConfigs untouched.
            File.WriteAllText(Path.Combine(dst, "guiConfigs", "guiNConfig.json"), "{\"v\":99}");
            File.WriteAllText(Path.Combine(src, "Detour.exe"), "v2");
            File.WriteAllText(Path.Combine(src, "guiConfigs", "guiNConfig.json"), "{\"v\":2}");

            var upgradeCount = ProgramFilesInstall.CopyAppTree(src, dst);
            await Assert.That(upgradeCount).IsEqualTo(2);
            await Assert.That(File.ReadAllText(Path.Combine(dst, "Detour.exe"))).IsEqualTo("v2");
            await Assert.That(File.ReadAllText(Path.Combine(dst, "guiConfigs", "guiNConfig.json"))).IsEqualTo("{\"v\":99}");
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Test]
    public async Task ValidateCopyPaths_RejectsOverlapAndMissingExe()
    {
        var root = Path.Combine(Path.GetTempPath(), "detour-pf-val-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            await Assert.That(ProgramFilesInstall.ValidateCopyPaths(root, Path.Combine(root, "other"))).IsNotNull();

            File.WriteAllText(Path.Combine(root, "Detour.exe"), "exe");
            // Same folder or nested folder must be refused.
            await Assert.That(ProgramFilesInstall.ValidateCopyPaths(root, root)).IsNotNull();
            await Assert.That(ProgramFilesInstall.ValidateCopyPaths(root, Path.Combine(root, "sub"))).IsNotNull();
            await Assert.That(ProgramFilesInstall.ValidateCopyPaths(root, root + "-target")).IsNull();
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Test]
    public async Task BuildLockedDirectorySecurity_AllowsWriteOnlyToAdminsAndSystem()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        await AssertLockedSecurityWindows();
    }

    [SupportedOSPlatform("windows")]
    private static async Task AssertLockedSecurityWindows()
    {
        var security = ProgramFilesInstall.BuildLockedDirectorySecurity();
        await Assert.That(security.AreAccessRulesProtected).IsTrue();

        FileSystemAccessRule? usersRule = null;
        FileSystemAccessRule? adminsRule = null;
        FileSystemAccessRule? systemRule = null;
        foreach (FileSystemAccessRule r in security.GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier)))
        {
            var sid = (SecurityIdentifier)r.IdentityReference;
            if (sid.IsWellKnown(WellKnownSidType.BuiltinUsersSid)) usersRule = r;
            else if (sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid)) adminsRule = r;
            else if (sid.IsWellKnown(WellKnownSidType.LocalSystemSid)) systemRule = r;
        }

        await Assert.That(usersRule).IsNotNull();
        await Assert.That(adminsRule).IsNotNull();
        await Assert.That(systemRule).IsNotNull();

        const FileSystemRights writeMask = FileSystemRights.WriteData | FileSystemRights.AppendData
            | FileSystemRights.Delete | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
        await Assert.That((usersRule!.FileSystemRights & writeMask) == 0).IsTrue();
        await Assert.That((adminsRule!.FileSystemRights & FileSystemRights.FullControl) == FileSystemRights.FullControl).IsTrue();
    }

    [Test]
    public async Task SetShortcutRunAsAdmin_SetsBit0x20AtHeaderOffset0x15()
    {
        var path = Path.Combine(Path.GetTempPath(), "detour-lnk-" + Guid.NewGuid().ToString("N") + ".lnk");
        try
        {
            var data = new byte[0x4C];
            data[0x15] = 0x01;
            File.WriteAllBytes(path, data);

            ProgramFilesInstall.SetShortcutRunAsAdmin(path);
            var updated = File.ReadAllBytes(path);
            await Assert.That(updated[0x15]).IsEqualTo((byte)0x21);
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Test]
    public async Task ShouldElevateBeforeInit_OnlyForUnElevatedProgramFiles()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        // Portable temp dir never forces upfront elevation.
        await Assert.That(ProgramFilesInstall.ShouldElevateBeforeInit(Path.GetTempPath(), isAdmin: false)).IsFalse();
        // Already elevated: no need to elevate again.
        await Assert.That(ProgramFilesInstall.ShouldElevateBeforeInit(ProgramFilesInstall.DefaultInstallDir, isAdmin: true)).IsFalse();
        // Standard Program Files root is locked to admins, so un-elevated run should elevate.
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        await Assert.That(ProgramFilesInstall.ShouldElevateBeforeInit(pf, isAdmin: false)).IsTrue();
    }
}
