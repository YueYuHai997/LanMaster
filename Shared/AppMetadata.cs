using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;

#if INSTALLER_BUILD
[assembly: AssemblyTitle("局域网控制工具 安装向导")]
[assembly: AssemblyDescription("局域网控制工具安装、覆盖升级与卸载程序")]
#else
[assembly: AssemblyTitle("局域网控制工具")]
[assembly: AssemblyDescription("局域网设备远程控制、文件分发与 IP 管理工具")]
#endif
[assembly: AssemblyCompany(LanControlShared.AppMetadata.Publisher)]
[assembly: AssemblyProduct(LanControlShared.AppMetadata.ProductName)]
[assembly: AssemblyCopyright("Copyright © 摩诘创新 MoreGet")]
[assembly: AssemblyVersion(LanControlShared.AppMetadata.FileVersion)]
[assembly: AssemblyFileVersion(LanControlShared.AppMetadata.FileVersion)]
[assembly: AssemblyInformationalVersion(LanControlShared.AppMetadata.Version)]

namespace LanControlShared
{
    internal static class AppMetadata
    {
        public const string AppId = "LanControlTool";
        public const string ProductName = "局域网控制工具";
        public const string Publisher = "摩诘创新 MoreGet";
        public const string MainExeName = "LanControlTool.exe";
        public const string UninstallExeName = "Uninstall.exe";
        public const string SetupExeName = "LanControlToolSetup.exe";

        // 由构建脚本与源码统一维护的版本号
        public const string Version = "1.0.3";
        public const string FileVersion = "1.0.3.0";

        public const string UninstallRegistrySubKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + AppId;
        public const string AutoRunRegistrySubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public const string AutoRunValueName = AppId;
        public const string FirewallRuleGroupName = "LanControlTool";
        public const string FirewallRuleDisplayName = "局域网控制工具 (LanControlTool)";

        public static string GetDefaultInstallDirectory()
        {
            var programW6432 = Environment.GetEnvironmentVariable("ProgramW6432");
            if (!string.IsNullOrWhiteSpace(programW6432))
                return Path.Combine(programW6432, AppId);

            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), AppId);
        }

        public static RegistryKey OpenMachineBaseKey(bool writable)
        {
            var view = Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Registry32;
            return RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
        }

        public static bool TryGetInstalledInfo(out string installDir, out string installedExePath, out string displayVersion)
        {
            installDir = null;
            installedExePath = null;
            displayVersion = null;

            foreach (var view in Environment.Is64BitOperatingSystem
                         ? new[] { RegistryView.Registry64, RegistryView.Registry32 }
                         : new[] { RegistryView.Registry32 })
            {
                try
                {
                    using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    using (var key = baseKey.OpenSubKey(UninstallRegistrySubKey, false))
                    {
                        if (key == null) continue;
                        var loc = Convert.ToString(key.GetValue("InstallLocation"))?.Trim().Trim('"');
                        var ver = Convert.ToString(key.GetValue("DisplayVersion"))?.Trim();
                        if (!string.IsNullOrWhiteSpace(loc))
                        {
                            var candidateExe = Path.Combine(loc, MainExeName);
                            if (File.Exists(candidateExe))
                            {
                                installDir = NormalizePath(loc);
                                installedExePath = Path.GetFullPath(candidateExe);
                                displayVersion = string.IsNullOrWhiteSpace(ver) ? GetFileVersionString(installedExePath) : ver;
                                return true;
                            }
                        }
                    }
                }
                catch
                {
                }
            }

            // 兜底检查默认安装目录
            var defaultDir = GetDefaultInstallDirectory();
            var defaultExe = Path.Combine(defaultDir, MainExeName);
            var defaultUninstaller = Path.Combine(defaultDir, UninstallExeName);
            if (File.Exists(defaultExe) && File.Exists(defaultUninstaller))
            {
                installDir = NormalizePath(defaultDir);
                installedExePath = Path.GetFullPath(defaultExe);
                displayVersion = GetFileVersionString(installedExePath);
                return true;
            }

            return false;
        }

        public static string GetFileVersionString(string filePath)
        {
            try
            {
                if (!File.Exists(filePath)) return null;
                var info = FileVersionInfo.GetVersionInfo(filePath);
                if (!string.IsNullOrWhiteSpace(info.ProductVersion))
                    return NormalizeVersionText(info.ProductVersion);
                if (!string.IsNullOrWhiteSpace(info.FileVersion))
                    return NormalizeVersionText(info.FileVersion);
            }
            catch
            {
            }
            return null;
        }

        public static string NormalizeVersionText(string version)
        {
            if (string.IsNullOrWhiteSpace(version)) return "";
            var text = version.Trim();
            if (text.StartsWith("v", StringComparison.OrdinalIgnoreCase))
                text = text.Substring(1);
            var plusIndex = text.IndexOf('+');
            if (plusIndex > 0)
                text = text.Substring(0, plusIndex);
            var parsed = ParseVersionSafe(text);
            if (parsed == null) return text;
            if (parsed.Revision > 0)
                return string.Format("{0}.{1}.{2}.{3}", parsed.Major, parsed.Minor, Math.Max(0, parsed.Build), parsed.Revision);
            return string.Format("{0}.{1}.{2}", parsed.Major, parsed.Minor, Math.Max(0, parsed.Build));
        }

        public static System.Version ParseVersionSafe(string version)
        {
            if (string.IsNullOrWhiteSpace(version)) return null;
            var clean = version.Trim();
            if (clean.StartsWith("v", StringComparison.OrdinalIgnoreCase))
                clean = clean.Substring(1);
            var dashIndex = clean.IndexOf('-');
            if (dashIndex > 0)
                clean = clean.Substring(0, dashIndex);
            var plusIndex = clean.IndexOf('+');
            if (plusIndex > 0)
                clean = clean.Substring(0, plusIndex);
            System.Version parsed;
            if (System.Version.TryParse(clean, out parsed))
                return NormalizeFourPartVersion(parsed);
            return null;
        }

        static System.Version NormalizeFourPartVersion(System.Version v)
        {
            return new System.Version(
                Math.Max(0, v.Major),
                Math.Max(0, v.Minor),
                Math.Max(0, v.Build),
                Math.Max(0, v.Revision));
        }

        public static int CompareVersions(string left, string right)
        {
            var lv = ParseVersionSafe(left);
            var rv = ParseVersionSafe(right);
            if (lv != null && rv != null)
                return lv.CompareTo(rv);
            if (lv != null) return 1;
            if (rv != null) return -1;
            return string.Compare(left ?? "", right ?? "", StringComparison.OrdinalIgnoreCase);
        }

        public static string NormalizePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try
            {
                return Path.GetFullPath(path.Trim().Trim('"'))
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch
            {
                return path.Trim().Trim('"').TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
        }

        public static bool PathsEqual(string a, string b)
        {
            if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
                return false;
            return string.Equals(NormalizePath(a), NormalizePath(b), StringComparison.OrdinalIgnoreCase);
        }
    }
}
