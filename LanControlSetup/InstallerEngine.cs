using LanControlShared;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace LanControlSetup
{
    internal enum SetupDisposition
    {
        FreshInstall,
        Upgrade,
        Reinstall,
        Downgrade
    }

    internal sealed class EnvironmentScanResult
    {
        public bool IsAlreadyInstalled { get; set; }
        public string ExistingInstallDir { get; set; }
        public string ExistingVersion { get; set; }
        public SetupDisposition Disposition { get; set; }
        public string RecommendedInstallDir { get; set; }
        public List<string> LegacyPortableDirs { get; set; } = new List<string>();
        public List<string> StaleShortcuts { get; set; } = new List<string>();
        public bool RunningInstanceDetected { get; set; }
        public bool MachineAutoStartEnabled { get; set; }
    }

    internal sealed class InstallOptions
    {
        public string TargetDirectory { get; set; }
        public bool AutoStartOnBoot { get; set; } = true;
        public bool CreateDesktopShortcut { get; set; } = true;
        public bool ConfigureFirewall { get; set; } = true;
        public bool CleanLegacyCopies { get; set; } = true;
        public bool LaunchAfterInstall { get; set; } = true;
        public List<string> DiscoveredLegacyDirs { get; set; } = new List<string>();
        public UserSetupSettings UserSettings { get; set; }
        public bool OverwriteExistingSettings { get; set; } = true;
    }

    internal sealed class UninstallOptions
    {
        public string TargetDirectory { get; set; }
        public bool RemoveUserData { get; set; }
    }

    internal sealed class ProgressReport
    {
        public int Percent { get; set; }
        public string Message { get; set; }
    }

    internal sealed class OperationSummary
    {
        public string TargetDirectory { get; set; }
        public int CleanedLegacyDirectories { get; set; }
        public int CleanedStaleShortcuts { get; set; }
    }

    internal static class InstallerEngine
    {
        const string PayloadResourceName = "LanControlSetup.payload.zip";
        const uint ProcessQueryLimitedInformation = 0x1000;

        static readonly HashSet<string> ExtraKnownLegacyFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "LanControlTool.exe",
            "LanControlTool.exe.config",
            "LanControlTool.pdb",
            "Microsoft.Xaml.Behaviors.pdb",
            "install.json",
            "MaterialDesignColors.dll",
            "MaterialDesignThemes.Wpf.dll",
            "Microsoft.Xaml.Behaviors.dll",
            "Mono.Nat.dll",
            "MonoTorrent.BEncoding.dll",
            "MonoTorrent.Client.dll",
            "MonoTorrent.Connections.dll",
            "MonoTorrent.Dht.dll",
            "MonoTorrent.dll",
            "MonoTorrent.Factories.dll",
            "MonoTorrent.Messages.dll",
            "MonoTorrent.PiecePicking.dll",
            "MonoTorrent.PieceWriter.dll",
            "MonoTorrent.PortForwarding.dll",
            "MonoTorrent.Trackers.dll",
            "ReusableTasks.dll",
            "StandardSocketsHttpHandler.dll",
            "System.Buffers.dll",
            "System.Memory.dll",
            "System.Numerics.Vectors.dll",
            "System.Runtime.CompilerServices.Unsafe.dll"
        };

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool QueryFullProcessImageName(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CloseHandle(IntPtr hObject);

        public static bool HasEmbeddedPayload()
        {
            var names = Assembly.GetExecutingAssembly().GetManifestResourceNames();
            return names.Any(n => string.Equals(n, PayloadResourceName, StringComparison.Ordinal));
        }

        public static string GetCurrentExecutablePath()
        {
            try
            {
                return Process.GetCurrentProcess().MainModule.FileName;
            }
            catch
            {
                return Assembly.GetExecutingAssembly().Location;
            }
        }

        public static EnvironmentScanResult ScanEnvironment(string customInstallDir = null)
        {
            var result = new EnvironmentScanResult();
            string installedDir, installedExe, installedVer;
            if (AppMetadata.TryGetInstalledInfo(out installedDir, out installedExe, out installedVer))
            {
                result.IsAlreadyInstalled = true;
                result.ExistingInstallDir = installedDir;
                result.ExistingVersion = string.IsNullOrWhiteSpace(installedVer) ? "未知版本" : installedVer;
                result.RecommendedInstallDir = installedDir;

                var cmp = AppMetadata.CompareVersions(AppMetadata.Version, installedVer);
                if (cmp > 0) result.Disposition = SetupDisposition.Upgrade;
                else if (cmp == 0) result.Disposition = SetupDisposition.Reinstall;
                else result.Disposition = SetupDisposition.Downgrade;
            }
            else
            {
                result.IsAlreadyInstalled = false;
                result.Disposition = SetupDisposition.FreshInstall;
                result.RecommendedInstallDir = string.IsNullOrWhiteSpace(customInstallDir)
                    ? AppMetadata.GetDefaultInstallDirectory()
                    : AppMetadata.NormalizePath(customInstallDir);
            }

            result.MachineAutoStartEnabled = IsMachineAutoRunPresent();

            var legacyDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var staleShortcuts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. 检查正在运行的 LanControlTool 进程路径
            foreach (var proc in Process.GetProcessesByName("LanControlTool"))
            {
                using (proc)
                {
                    result.RunningInstanceDetected = true;
                    var exePath = TryGetProcessFilePath(proc.Id);
                    if (!string.IsNullOrWhiteSpace(exePath))
                        AddCandidateLegacyDir(legacyDirs, exePath, result.RecommendedInstallDir);
                }
            }

            // 2. 检查所有用户与公共目录的启动项、桌面及开始菜单快捷方式
            foreach (var lnkPath in EnumerateCandidateShortcuts())
            {
                var target = ReadShortcutTarget(lnkPath);
                if (string.IsNullOrWhiteSpace(target)) continue;
                var fileName = Path.GetFileName(target);
                if (!string.Equals(fileName, AppMetadata.MainExeName, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!AppMetadata.PathsEqual(Path.GetDirectoryName(target), result.RecommendedInstallDir))
                {
                    staleShortcuts.Add(lnkPath);
                    AddCandidateLegacyDir(legacyDirs, target, result.RecommendedInstallDir);
                }
            }

            // 3. 检查注册表 Run 键中的旧版路径
            foreach (var exePath in EnumerateRunRegistryTargets())
            {
                AddCandidateLegacyDir(legacyDirs, exePath, result.RecommendedInstallDir);
            }

            result.LegacyPortableDirs = legacyDirs.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
            result.StaleShortcuts = staleShortcuts.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
            return result;
        }

        static void AddCandidateLegacyDir(HashSet<string> legacyDirs, string exePath, string targetInstallDir)
        {
            if (string.IsNullOrWhiteSpace(exePath)) return;
            try
            {
                var dir = AppMetadata.NormalizePath(Path.GetDirectoryName(exePath));
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
                if (AppMetadata.PathsEqual(dir, targetInstallDir)) return;

                // 排除开发环境编译输出目录，避免开发调试时误删编译产物
                if (IsDevelopmentBuildDirectory(dir)) return;

                if (File.Exists(Path.Combine(dir, AppMetadata.MainExeName)))
                    legacyDirs.Add(dir);
            }
            catch
            {
            }
        }

        static bool IsDevelopmentBuildDirectory(string dir)
        {
            var normalized = dir.Replace('/', '\\');
            if (normalized.IndexOf(@"\LanControlWpf\bin", StringComparison.OrdinalIgnoreCase) >= 0 ||
                normalized.IndexOf(@"\LanControlWpf\obj", StringComparison.OrdinalIgnoreCase) >= 0 ||
                normalized.IndexOf(@"\LanControlSetup\bin", StringComparison.OrdinalIgnoreCase) >= 0 ||
                normalized.IndexOf(@"\LanControlSetup\obj", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
            return false;
        }

        public static Task<OperationSummary> InstallAsync(InstallOptions options, IProgress<ProgressReport> progress)
        {
            return Task.Run(() => ExecuteInstall(options, progress));
        }

        static OperationSummary ExecuteInstall(InstallOptions options, IProgress<ProgressReport> progress)
        {
            if (!HasEmbeddedPayload())
                throw new InvalidOperationException("安装包内未找到程序载荷（payload.zip），请使用构建脚本重新生成安装包。");

            var targetDir = AppMetadata.NormalizePath(options.TargetDirectory);
            if (string.IsNullOrWhiteSpace(targetDir))
                throw new ArgumentException("安装路径不能为空。");

            var summary = new OperationSummary { TargetDirectory = targetDir };

            // 采集当前运行中的旧版路径（防止安装前刚启动的旧副本漏检）
            var legacyDirs = new HashSet<string>(options.DiscoveredLegacyDirs ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            foreach (var proc in Process.GetProcessesByName("LanControlTool"))
            {
                using (proc)
                {
                    var procPath = TryGetProcessFilePath(proc.Id);
                    if (!string.IsNullOrWhiteSpace(procPath))
                        AddCandidateLegacyDir(legacyDirs, procPath, targetDir);
                }
            }

            Report(progress, 8, "正在检查并关闭运行中的旧版程序进程…");
            StopRunningAppProcesses();

            Report(progress, 22, "正在创建安装目录并解压程序文件…");
            Directory.CreateDirectory(targetDir);

            var payloadFileNames = new HashSet<string>(ExtraKnownLegacyFiles, StringComparer.OrdinalIgnoreCase);
            using (var resourceStream = Assembly.GetExecutingAssembly().GetManifestResourceStream(PayloadResourceName))
            {
                if (resourceStream == null)
                    throw new InvalidOperationException("无法读取安装包内置资源流。");

                using (var archive = new ZipArchive(resourceStream, ZipArchiveMode.Read))
                {
                    int total = Math.Max(1, archive.Entries.Count);
                    int index = 0;
                    foreach (var entry in archive.Entries)
                    {
                        index++;
                        if (string.IsNullOrEmpty(entry.Name))
                        {
                            var subFolder = Path.Combine(targetDir, entry.FullName);
                            Directory.CreateDirectory(subFolder);
                            continue;
                        }

                        payloadFileNames.Add(entry.Name);
                        var destPath = Path.Combine(targetDir, entry.FullName);
                        var destFolder = Path.GetDirectoryName(destPath);
                        if (!string.IsNullOrWhiteSpace(destFolder))
                            Directory.CreateDirectory(destFolder);

                        WriteEntryWithRetry(entry, destPath);
                        int pct = 22 + (int)(index * 33.0 / total);
                        Report(progress, pct, "正在写入文件：" + entry.Name);
                    }
                }
            }

            // 如果安装包同级目录放置了外部自定义 install.json，则优先覆盖到安装目录以方便批量部署配置
            TryCopyExternalInstallJson(targetDir);

            if (options.UserSettings != null)
            {
                Report(progress, 57, "正在写入本机账户、控制口令与保存路径配置…");
                SetupSettingsStore.ApplyAndSave(options.UserSettings, targetDir, options.OverwriteExistingSettings);
            }

            // 移除可能残留的调试符号文件
            TryDeleteFile(Path.Combine(targetDir, "Microsoft.Xaml.Behaviors.pdb"));
            TryDeleteFile(Path.Combine(targetDir, "LanControlTool.pdb"));

            Report(progress, 60, "正在生成卸载程序组件…");
            var currentSetupExe = GetCurrentExecutablePath();
            var uninstallerPath = Path.Combine(targetDir, AppMetadata.UninstallExeName);
            if (!AppMetadata.PathsEqual(currentSetupExe, uninstallerPath))
            {
                CopyFileWithRetry(currentSetupExe, uninstallerPath);
            }

            Report(progress, 70, "正在清理失效快捷方式与旧版启动项…");
            summary.CleanedStaleShortcuts = CleanStaleShortcutsAndStartupEntries(targetDir);

            if (options.CleanLegacyCopies && legacyDirs.Count > 0)
            {
                Report(progress, 76, "正在清理旧版免安装残留目录，避免多版本冲突…");
                foreach (var legacyDir in legacyDirs)
                {
                    if (CleanLegacyDirectory(legacyDir, targetDir, payloadFileNames))
                        summary.CleanedLegacyDirectories++;
                }
            }

            var mainExePath = Path.Combine(targetDir, AppMetadata.MainExeName);

            Report(progress, 83, "正在创建开始菜单与桌面快捷方式…");
            CreateStartMenuShortcuts(targetDir, mainExePath, uninstallerPath);
            if (options.CreateDesktopShortcut)
            {
                CreatePublicDesktopShortcut(targetDir, mainExePath);
            }

            Report(progress, 89, "正在配置登录自动启动项…");
            ConfigureMachineAutoRun(options.AutoStartOnBoot ? mainExePath : null);

            if (options.ConfigureFirewall)
            {
                Report(progress, 94, "正在配置 Windows 防火墙局域网放行规则…");
                ConfigureFirewallRules(mainExePath);
            }

            Report(progress, 98, "正在登记系统已安装应用版本信息…");
            RegisterUninstallEntry(targetDir, mainExePath, uninstallerPath);

            Report(progress, 100, "安装与版本同步已完成！");
            return summary;
        }

        public static Task UninstallAsync(UninstallOptions options, IProgress<ProgressReport> progress)
        {
            return Task.Run(() => ExecuteUninstall(options, progress));
        }

        static void ExecuteUninstall(UninstallOptions options, IProgress<ProgressReport> progress)
        {
            var targetDir = AppMetadata.NormalizePath(options.TargetDirectory);
            Report(progress, 12, "正在停止正在运行的局域网控制工具…");
            StopRunningAppProcesses();

            Report(progress, 32, "正在移除开机自启与快捷方式…");
            ConfigureMachineAutoRun(null);
            CleanAllShortcuts();

            Report(progress, 52, "正在移除 Windows 防火墙规则…");
            RemoveFirewallRules();

            Report(progress, 70, "正在注销系统应用安装记录…");
            UnregisterUninstallEntry();

            if (!string.IsNullOrWhiteSpace(targetDir) && Directory.Exists(targetDir))
            {
                Report(progress, 85, "正在删除程序安装目录…");
                DeleteDirectoryWithRetry(targetDir);
            }

            if (options.RemoveUserData)
            {
                Report(progress, 95, "正在清理用户配置与日志数据…");
                RemoveAllUserAppData();
            }

            Report(progress, 100, "卸载已完成！");
        }

        public static void StopRunningAppProcesses()
        {
            var currentPid = Process.GetCurrentProcess().Id;
            for (int round = 0; round < 3; round++)
            {
                var procs = Process.GetProcessesByName("LanControlTool")
                    .Where(p => p.Id != currentPid)
                    .ToList();
                if (procs.Count == 0)
                    return;

                foreach (var proc in procs)
                {
                    using (proc)
                    {
                        try
                        {
                            if (!proc.HasExited)
                            {
                                proc.Kill();
                                proc.WaitForExit(3000);
                            }
                        }
                        catch
                        {
                        }
                    }
                }
                Thread.Sleep(350);
            }
        }

        public static void LaunchInstalledApp(string installDir)
        {
            var exePath = Path.Combine(installDir, AppMetadata.MainExeName);
            if (!File.Exists(exePath)) return;

            try
            {
                // 若存在桌面 Shell，通过 explorer.exe 启动以恢复标准桌面令牌，确保文件拖放 (Drag & Drop) 与用户配置目录正常
                if (Process.GetProcessesByName("explorer").Length > 0)
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", "\"" + exePath + "\"")
                    {
                        UseShellExecute = true
                    });
                    return;
                }
            }
            catch
            {
            }

            try
            {
                Process.Start(new ProcessStartInfo(exePath)
                {
                    WorkingDirectory = installDir,
                    UseShellExecute = true
                });
            }
            catch
            {
            }
        }

        static void TryCopyExternalInstallJson(string targetDir)
        {
            try
            {
                var setupDir = AppMetadata.NormalizePath(Path.GetDirectoryName(GetCurrentExecutablePath()));
                if (string.IsNullOrWhiteSpace(setupDir) || AppMetadata.PathsEqual(setupDir, targetDir))
                    return;

                var externalConfig = Path.Combine(setupDir, "install.json");
                if (File.Exists(externalConfig))
                {
                    CopyFileWithRetry(externalConfig, Path.Combine(targetDir, "install.json"));
                }
            }
            catch
            {
            }
        }

        static void WriteEntryWithRetry(ZipArchiveEntry entry, string destinationPath)
        {
            Exception lastError = null;
            for (int attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    if (File.Exists(destinationPath))
                    {
                        File.SetAttributes(destinationPath, FileAttributes.Normal);
                    }
                    using (var inStream = entry.Open())
                    using (var outStream = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        inStream.CopyTo(outStream);
                        outStream.Flush(true);
                    }
                    return;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    lastError = ex;
                    StopRunningAppProcesses();
                    Thread.Sleep(400);
                }
            }
            throw new IOException("无法写入文件 " + destinationPath + "：" + (lastError?.Message ?? "文件被占用"), lastError);
        }

        static void CopyFileWithRetry(string sourcePath, string destinationPath)
        {
            Exception lastError = null;
            for (int attempt = 0; attempt < 8; attempt++)
            {
                try
                {
                    if (File.Exists(destinationPath))
                        File.SetAttributes(destinationPath, FileAttributes.Normal);
                    File.Copy(sourcePath, destinationPath, true);
                    return;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    lastError = ex;
                    Thread.Sleep(350);
                }
            }
            if (lastError != null)
                throw lastError;
        }

        static void DeleteDirectoryWithRetry(string dirPath)
        {
            for (int attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    if (!Directory.Exists(dirPath)) return;
                    foreach (var file in Directory.GetFiles(dirPath, "*", SearchOption.AllDirectories))
                    {
                        try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
                    }
                    Directory.Delete(dirPath, true);
                    return;
                }
                catch
                {
                    Thread.Sleep(400);
                }
            }
        }

        static bool CleanLegacyDirectory(string legacyDir, string targetInstallDir, HashSet<string> knownFileNames)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(legacyDir) || !Directory.Exists(legacyDir))
                    return false;
                if (AppMetadata.PathsEqual(legacyDir, targetInstallDir))
                    return false;
                if (IsDevelopmentBuildDirectory(legacyDir))
                    return false;

                var setupPath = GetCurrentExecutablePath();
                bool deletedAny = false;

                foreach (var file in Directory.GetFiles(legacyDir))
                {
                    if (AppMetadata.PathsEqual(file, setupPath))
                        continue;

                    var name = Path.GetFileName(file);
                    if (knownFileNames.Contains(name))
                    {
                        if (DeleteFileWithRetry(file))
                            deletedAny = true;
                    }
                }

                // 仅当目录完全为空时才删除该文件夹，绝不误删用户的其他文件
                for (int attempt = 0; attempt < 6; attempt++)
                {
                    if (!Directory.Exists(legacyDir) || Directory.GetFileSystemEntries(legacyDir).Length > 0)
                        break;
                    try
                    {
                        Directory.Delete(legacyDir, false);
                        break;
                    }
                    catch
                    {
                        Thread.Sleep(250);
                    }
                }

                return deletedAny;
            }
            catch
            {
                return false;
            }
        }

        static bool DeleteFileWithRetry(string path)
        {
            for (int attempt = 0; attempt < 12; attempt++)
            {
                try
                {
                    if (!File.Exists(path)) return true;
                    File.SetAttributes(path, FileAttributes.Normal);
                    File.Delete(path);
                    return true;
                }
                catch
                {
                    Thread.Sleep(300);
                }
            }
            return false;
        }

        static bool TryDeleteFile(string path)
        {
            try
            {
                if (!File.Exists(path)) return false;
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
                return true;
            }
            catch
            {
                return false;
            }
        }

        static int CleanStaleShortcutsAndStartupEntries(string targetInstallDir)
        {
            int count = 0;

            // 清理所有用户及公共 Startup 文件夹下的 LanControlTool.lnk（统一改为注册表 HKLM Run 或按新路径管理）
            foreach (var startupDir in EnumerateStartupFolders())
            {
                try
                {
                    if (!Directory.Exists(startupDir)) continue;
                    foreach (var lnk in Directory.GetFiles(startupDir, "*.lnk"))
                    {
                        var fileName = Path.GetFileNameWithoutExtension(lnk);
                        var target = ReadShortcutTarget(lnk);
                        if (string.Equals(fileName, "LanControlTool", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(fileName, AppMetadata.ProductName, StringComparison.OrdinalIgnoreCase) ||
                            (!string.IsNullOrWhiteSpace(target) &&
                             string.Equals(Path.GetFileName(target), AppMetadata.MainExeName, StringComparison.OrdinalIgnoreCase)))
                        {
                            if (TryDeleteFile(lnk)) count++;
                        }
                    }
                }
                catch
                {
                }
            }

            // 清理桌面指向旧目录或重复的个人桌面快捷方式
            foreach (var desktopDir in EnumerateDesktopFolders())
            {
                try
                {
                    if (!Directory.Exists(desktopDir)) continue;
                    foreach (var lnk in Directory.GetFiles(desktopDir, "*.lnk"))
                    {
                        var target = ReadShortcutTarget(lnk);
                        if (!string.IsNullOrWhiteSpace(target) &&
                            string.Equals(Path.GetFileName(target), AppMetadata.MainExeName, StringComparison.OrdinalIgnoreCase))
                        {
                            var publicDesktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
                            if (!AppMetadata.PathsEqual(Path.GetDirectoryName(target), targetInstallDir) ||
                                !AppMetadata.PathsEqual(desktopDir, publicDesktop))
                            {
                                if (TryDeleteFile(lnk)) count++;
                            }
                        }
                    }
                }
                catch
                {
                }
            }

            // 清理当前用户 HKCU Run 残留，统一收归 HKLM Run
            try
            {
                using (var runKey = Registry.CurrentUser.OpenSubKey(AppMetadata.AutoRunRegistrySubKey, true))
                {
                    if (runKey?.GetValue(AppMetadata.AutoRunValueName) != null)
                    {
                        runKey.DeleteValue(AppMetadata.AutoRunValueName, false);
                        count++;
                    }
                }
            }
            catch
            {
            }

            return count;
        }

        static void CleanAllShortcuts()
        {
            foreach (var folder in EnumerateStartupFolders().Concat(EnumerateDesktopFolders()))
            {
                try
                {
                    if (!Directory.Exists(folder)) continue;
                    foreach (var lnk in Directory.GetFiles(folder, "*.lnk"))
                    {
                        var name = Path.GetFileNameWithoutExtension(lnk);
                        var target = ReadShortcutTarget(lnk);
                        if (string.Equals(name, "LanControlTool", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(name, AppMetadata.ProductName, StringComparison.OrdinalIgnoreCase) ||
                            (!string.IsNullOrWhiteSpace(target) &&
                             string.Equals(Path.GetFileName(target), AppMetadata.MainExeName, StringComparison.OrdinalIgnoreCase)))
                        {
                            TryDeleteFile(lnk);
                        }
                    }
                }
                catch
                {
                }
            }

            try
            {
                var startMenuFolder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
                    AppMetadata.ProductName);
                if (Directory.Exists(startMenuFolder))
                    Directory.Delete(startMenuFolder, true);
            }
            catch
            {
            }

            try
            {
                using (var runKey = Registry.CurrentUser.OpenSubKey(AppMetadata.AutoRunRegistrySubKey, true))
                {
                    runKey?.DeleteValue(AppMetadata.AutoRunValueName, false);
                }
            }
            catch
            {
            }
        }

        static void CreateStartMenuShortcuts(string installDir, string mainExePath, string uninstallerPath)
        {
            try
            {
                var startMenuFolder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
                    AppMetadata.ProductName);
                Directory.CreateDirectory(startMenuFolder);

                CreateShortcutFile(
                    Path.Combine(startMenuFolder, AppMetadata.ProductName + ".lnk"),
                    mainExePath,
                    installDir,
                    null,
                    AppMetadata.ProductName);

                CreateShortcutFile(
                    Path.Combine(startMenuFolder, "卸载" + AppMetadata.ProductName + ".lnk"),
                    uninstallerPath,
                    installDir,
                    "/uninstall",
                    "卸载 " + AppMetadata.ProductName);
            }
            catch
            {
            }
        }

        static void CreatePublicDesktopShortcut(string installDir, string mainExePath)
        {
            try
            {
                var publicDesktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
                if (string.IsNullOrWhiteSpace(publicDesktop)) return;
                Directory.CreateDirectory(publicDesktop);
                CreateShortcutFile(
                    Path.Combine(publicDesktop, AppMetadata.ProductName + ".lnk"),
                    mainExePath,
                    installDir,
                    null,
                    AppMetadata.ProductName);
            }
            catch
            {
            }
        }

        static void CreateShortcutFile(string shortcutPath, string targetPath, string workingDirectory, string arguments, string description)
        {
            object shell = null;
            object shortcut = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
                shortcut = ((dynamic)shell).CreateShortcut(shortcutPath);
                dynamic link = shortcut;
                link.TargetPath = targetPath;
                link.WorkingDirectory = workingDirectory ?? Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrWhiteSpace(arguments))
                    link.Arguments = arguments;
                if (!string.IsNullOrWhiteSpace(description))
                    link.Description = description;
                link.IconLocation = targetPath + ",0";
                link.Save();
            }
            finally
            {
                if (shortcut != null) Marshal.FinalReleaseComObject(shortcut);
                if (shell != null) Marshal.FinalReleaseComObject(shell);
            }
        }

        static string ReadShortcutTarget(string shortcutPath)
        {
            object shell = null;
            object shortcut = null;
            try
            {
                if (!File.Exists(shortcutPath)) return null;
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
                shortcut = ((dynamic)shell).CreateShortcut(shortcutPath);
                return Convert.ToString(((dynamic)shortcut).TargetPath);
            }
            catch
            {
                return null;
            }
            finally
            {
                if (shortcut != null) Marshal.FinalReleaseComObject(shortcut);
                if (shell != null) Marshal.FinalReleaseComObject(shell);
            }
        }

        static bool IsMachineAutoRunPresent()
        {
            foreach (var view in Environment.Is64BitOperatingSystem
                         ? new[] { RegistryView.Registry64, RegistryView.Registry32 }
                         : new[] { RegistryView.Registry32 })
            {
                try
                {
                    using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    using (var runKey = baseKey.OpenSubKey(AppMetadata.AutoRunRegistrySubKey, false))
                    {
                        var val = Convert.ToString(runKey?.GetValue(AppMetadata.AutoRunValueName));
                        if (!string.IsNullOrWhiteSpace(val))
                            return true;
                    }
                }
                catch
                {
                }
            }
            return false;
        }

        static void ConfigureMachineAutoRun(string mainExePathOrNull)
        {
            foreach (var view in Environment.Is64BitOperatingSystem
                         ? new[] { RegistryView.Registry64, RegistryView.Registry32 }
                         : new[] { RegistryView.Registry32 })
            {
                try
                {
                    using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    using (var runKey = baseKey.OpenSubKey(AppMetadata.AutoRunRegistrySubKey, true))
                    {
                        runKey?.DeleteValue(AppMetadata.AutoRunValueName, false);
                    }
                }
                catch
                {
                }
            }

            if (string.IsNullOrWhiteSpace(mainExePathOrNull))
                return;

            using (var baseKey = AppMetadata.OpenMachineBaseKey(true))
            using (var runKey = baseKey.CreateSubKey(AppMetadata.AutoRunRegistrySubKey, true))
            {
                runKey?.SetValue(AppMetadata.AutoRunValueName, "\"" + mainExePathOrNull + "\" --autostart", RegistryValueKind.String);
            }
        }

        static void ConfigureFirewallRules(string mainExePath)
        {
            RemoveFirewallRules();
            RunHiddenProcess("netsh.exe",
                "advfirewall firewall add rule name=\"" + AppMetadata.FirewallRuleDisplayName + " (TCP)\" dir=in action=allow program=\"" + mainExePath + "\" enable=yes profile=any protocol=TCP");
            RunHiddenProcess("netsh.exe",
                "advfirewall firewall add rule name=\"" + AppMetadata.FirewallRuleDisplayName + " (UDP)\" dir=in action=allow program=\"" + mainExePath + "\" enable=yes profile=any protocol=UDP");
        }

        static void RemoveFirewallRules()
        {
            RunHiddenProcess("netsh.exe", "advfirewall firewall delete rule name=\"" + AppMetadata.FirewallRuleDisplayName + " (TCP)\"");
            RunHiddenProcess("netsh.exe", "advfirewall firewall delete rule name=\"" + AppMetadata.FirewallRuleDisplayName + " (UDP)\"");
            RunHiddenProcess("netsh.exe", "advfirewall firewall delete rule name=\"" + AppMetadata.FirewallRuleDisplayName + "\"");
            RunHiddenProcess("netsh.exe", "advfirewall firewall delete rule name=\"" + AppMetadata.FirewallRuleGroupName + "\"");
        }

        static void RunHiddenProcess(string fileName, string arguments)
        {
            try
            {
                using (var proc = Process.Start(new ProcessStartInfo(fileName, arguments)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                }))
                {
                    proc?.WaitForExit(5000);
                }
            }
            catch
            {
            }
        }

        static void RegisterUninstallEntry(string installDir, string mainExePath, string uninstallerPath)
        {
            // 先清理 32 位视图下可能存在的重复项
            if (Environment.Is64BitOperatingSystem)
            {
                try
                {
                    using (var base32 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
                    {
                        base32.DeleteSubKeyTree(AppMetadata.UninstallRegistrySubKey, false);
                    }
                }
                catch
                {
                }
            }

            long totalBytes = 0;
            try
            {
                totalBytes = Directory.GetFiles(installDir, "*", SearchOption.AllDirectories)
                    .Sum(f => new FileInfo(f).Length);
            }
            catch
            {
            }

            int estimatedSizeKb = (int)Math.Max(1024, totalBytes / 1024);

            using (var baseKey = AppMetadata.OpenMachineBaseKey(true))
            using (var key = baseKey.CreateSubKey(AppMetadata.UninstallRegistrySubKey, true))
            {
                key.SetValue("DisplayName", AppMetadata.ProductName, RegistryValueKind.String);
                key.SetValue("DisplayVersion", AppMetadata.Version, RegistryValueKind.String);
                key.SetValue("Publisher", AppMetadata.Publisher, RegistryValueKind.String);
                key.SetValue("DisplayIcon", mainExePath + ",0", RegistryValueKind.String);
                key.SetValue("InstallLocation", installDir, RegistryValueKind.String);
                key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"), RegistryValueKind.String);
                key.SetValue("UninstallString", "\"" + uninstallerPath + "\" /uninstall", RegistryValueKind.String);
                key.SetValue("QuietUninstallString", "\"" + uninstallerPath + "\" /uninstall /S", RegistryValueKind.String);
                key.SetValue("EstimatedSize", estimatedSizeKb, RegistryValueKind.DWord);
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
        }

        static void UnregisterUninstallEntry()
        {
            foreach (var view in Environment.Is64BitOperatingSystem
                         ? new[] { RegistryView.Registry64, RegistryView.Registry32 }
                         : new[] { RegistryView.Registry32 })
            {
                try
                {
                    using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    {
                        baseKey.DeleteSubKeyTree(AppMetadata.UninstallRegistrySubKey, false);
                    }
                }
                catch
                {
                }
            }
        }

        static void RemoveAllUserAppData()
        {
            foreach (var appDataDir in EnumerateUserRoamingAppDataFolders())
            {
                var folder = Path.Combine(appDataDir, AppMetadata.AppId);
                if (Directory.Exists(folder))
                    DeleteDirectoryWithRetry(folder);
            }
        }

        static IEnumerable<string> EnumerateCandidateShortcuts()
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var folders = new List<string>();
            folders.AddRange(EnumerateStartupFolders());
            folders.AddRange(EnumerateDesktopFolders());

            try
            {
                var commonPrograms = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);
                if (!string.IsNullOrWhiteSpace(commonPrograms))
                    folders.Add(Path.Combine(commonPrograms, AppMetadata.ProductName));
            }
            catch { }

            foreach (var dir in folders.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    if (!Directory.Exists(dir)) continue;
                    foreach (var lnk in Directory.GetFiles(dir, "*.lnk"))
                        result.Add(lnk);
                }
                catch
                {
                }
            }
            return result;
        }

        static IEnumerable<string> EnumerateStartupFolders()
        {
            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            TryAddFolder(folders, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup));
            TryAddFolder(folders, Environment.GetFolderPath(Environment.SpecialFolder.Startup));

            foreach (var userDir in EnumerateUserProfileDirectories())
            {
                TryAddFolder(folders, Path.Combine(userDir, @"AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup"));
            }
            return folders;
        }

        static IEnumerable<string> EnumerateDesktopFolders()
        {
            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            TryAddFolder(folders, Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory));
            TryAddFolder(folders, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));

            foreach (var userDir in EnumerateUserProfileDirectories())
            {
                TryAddFolder(folders, Path.Combine(userDir, "Desktop"));
            }
            return folders;
        }

        static IEnumerable<string> EnumerateUserRoamingAppDataFolders()
        {
            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            TryAddFolder(folders, Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
            foreach (var userDir in EnumerateUserProfileDirectories())
            {
                TryAddFolder(folders, Path.Combine(userDir, @"AppData\Roaming"));
            }
            return folders;
        }

        static IEnumerable<string> EnumerateUserProfileDirectories()
        {
            var list = new List<string>();
            try
            {
                var systemDrive = Environment.GetEnvironmentVariable("SystemDrive") ?? "C:";
                var usersRoot = Path.Combine(systemDrive + "\\", "Users");
                if (Directory.Exists(usersRoot))
                {
                    foreach (var dir in Directory.GetDirectories(usersRoot))
                    {
                        var name = Path.GetFileName(dir);
                        if (string.Equals(name, "Public", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(name, "Default", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(name, "Default User", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(name, "All Users", StringComparison.OrdinalIgnoreCase))
                            continue;
                        list.Add(dir);
                    }
                }
            }
            catch
            {
            }
            return list;
        }

        static IEnumerable<string> EnumerateRunRegistryTargets()
        {
            var paths = new List<string>();
            foreach (var view in Environment.Is64BitOperatingSystem
                         ? new[] { RegistryView.Registry64, RegistryView.Registry32 }
                         : new[] { RegistryView.Registry32 })
            {
                TryCollectRunKeyTarget(RegistryHive.LocalMachine, view, paths);
                TryCollectRunKeyTarget(RegistryHive.CurrentUser, view, paths);
            }
            return paths;
        }

        static void TryCollectRunKeyTarget(RegistryHive hive, RegistryView view, List<string> output)
        {
            try
            {
                using (var baseKey = RegistryKey.OpenBaseKey(hive, view))
                using (var runKey = baseKey.OpenSubKey(AppMetadata.AutoRunRegistrySubKey, false))
                {
                    if (runKey == null) return;
                    var raw = Convert.ToString(runKey.GetValue(AppMetadata.AutoRunValueName));
                    var extracted = ExtractExecutablePathFromCommand(raw);
                    if (!string.IsNullOrWhiteSpace(extracted))
                        output.Add(extracted);
                }
            }
            catch
            {
            }
        }

        static string ExtractExecutablePathFromCommand(string command)
        {
            if (string.IsNullOrWhiteSpace(command)) return null;
            var text = command.Trim();
            if (text.StartsWith("\"", StringComparison.Ordinal))
            {
                var endQuote = text.IndexOf('"', 1);
                if (endQuote > 1)
                    return text.Substring(1, endQuote - 1);
            }
            var match = Regex.Match(text, @"^(.+?\.exe)\b", RegexOptions.IgnoreCase);
            return match.Success ? match.Groups[1].Value.Trim() : null;
        }

        static void TryAddFolder(HashSet<string> set, string path)
        {
            if (!string.IsNullOrWhiteSpace(path))
                set.Add(AppMetadata.NormalizePath(path));
        }

        static string TryGetProcessFilePath(int processId)
        {
            var handle = OpenProcess(ProcessQueryLimitedInformation, false, processId);
            if (handle == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                if (QueryFullProcessImageName(handle, 0, sb, ref size) && size > 0)
                    return sb.ToString(0, size);
            }
            catch
            {
            }
            finally
            {
                CloseHandle(handle);
            }
            return null;
        }

        static void Report(IProgress<ProgressReport> progress, int percent, string message)
        {
            progress?.Report(new ProgressReport { Percent = percent, Message = message });
        }
    }
}
