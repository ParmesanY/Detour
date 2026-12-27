using Microsoft.Win32;

namespace ServiceLib.Common;

[SupportedOSPlatform("windows")]
internal static class WindowsUtils
{
    private static readonly string _tag = "WindowsUtils";

    public static string? RegReadValue(string path, string name, string def)
    {
        RegistryKey? regKey = null;
        try
        {
            regKey = Registry.CurrentUser.OpenSubKey(path, false);
            var value = regKey?.GetValue(name) as string;
            return value.IsNullOrEmpty() ? def : value;
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
        finally
        {
            regKey?.Close();
        }
        return def;
    }

    public static void RegWriteValue(string path, string name, object value)
    {
        RegistryKey? regKey = null;
        try
        {
            regKey = Registry.CurrentUser.CreateSubKey(path);
            if (value.ToString().IsNullOrEmpty())
            {
                regKey?.DeleteValue(name, false);
            }
            else
            {
                regKey?.SetValue(name, value);
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
        finally
        {
            regKey?.Close();
        }
    }

    public static async Task RemoveTunDevice()
    {
        // A stopped adapter can be absent from NetworkInterface but still registered with PnP.
        string[]? installed = null;
        try
        {
            using var devices = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\SWD\Wintun");
            installed = devices?.GetSubKeyNames() ?? [];
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            Logging.SaveLog(_tag, ex);
        }

        // sing-box derives the adapter GUID from "wintun" + name, Xray from the name: every name we may have used.
        var tunNameList = TunNames.AllOwn().SelectMany(n => new[] { "wintun" + n, n }).Distinct().ToList();
        foreach (var tunName in tunNameList)
        {
            try
            {
                if (TunNames.InstalledId(tunName, installed) is not { } guid) continue;
                var pnpUtilPath = @"C:\Windows\System32\pnputil.exe";
                var arg = $$""" /remove-device  "SWD\Wintun\{{{guid}}}" """;

                // Try to remove the device
                _ = await Utils.GetCliWrapOutput(pnpUtilPath, arg);
            }
            catch (Exception ex)
            {
                Logging.SaveLog(_tag, ex);
            }
        }

        await CleanupStaleTunRoutes();
    }

    /// <summary>
    /// Removes orphaned default or subnet routes pointing at sing-box's TUN gateway (172.18.0.2 / 172.18.0.0)
    /// that can survive an abrupt shutdown or crash and blackhole traffic on next boot.
    /// </summary>
    public static async Task CleanupStaleTunRoutes()
    {
        var routeExe = @"C:\Windows\System32\route.exe";
        if (!File.Exists(routeExe))
        {
            return;
        }
        string[] argsList =
        [
            "delete 0.0.0.0 mask 0.0.0.0 172.18.0.2",
            "delete 172.18.0.0 mask 255.255.255.252",
        ];
        foreach (var args in argsList)
        {
            try
            {
                _ = await Utils.GetCliWrapOutput(routeExe, args);
            }
            catch
            {
            }
        }
    }
}
