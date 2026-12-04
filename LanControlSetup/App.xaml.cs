using LanControlShared;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;

namespace LanControlSetup
{
    public partial class App : Application
    {
        bool cleanupSelfOnExit;
        string selfPathToCleanup;

        protected override async void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            var args = e.Args ?? new string[0];
            var currentExe = InstallerEngine.GetCurrentExecutablePath();
            var exeFileName = Path.GetFileName(currentExe);

            // 立即将当前工作目录切至系统临时目录，防止从旧版便携目录拉起安装器时锁住旧文件夹导致无法删除
            try { Environment.CurrentDirectory = Path.GetTempPath(); } catch { }

            bool isUninstall = string.Equals(exeFileName, AppMetadata.UninstallExeName, StringComparison.OrdinalIgnoreCase) ||
                               HasFlag(args, "/uninstall", "--uninstall", "-uninstall");
            bool isSilent = HasFlag(args, "/S", "/silent", "--silent", "/quiet", "--quiet");
            bool isForce = HasFlag(args, "/force", "--force");
            bool noRestart = HasFlag(args, "/norestart", "--norestart");
            bool isRelocated = HasFlag(args, "--relocated");
            bool cleanupSelf = HasFlag(args, "--cleanup-self", "/cleanup-self");
            bool deleteInstallerAfter = HasFlag(args, "--delete-installer-after", "/delete-installer-after");
            string customDir = GetOptionValue(args, "/dir=", "--dir=");
            string relocatedInstallDir = GetOptionValue(args, "--install-dir=");
            var explicitLegacyDirs = GetOptionValues(args, "--legacy-dir=", "/legacy-dir=");

            if ((cleanupSelf && IsPathInsideDirectory(currentExe, Path.GetTempPath())) ||
                (deleteInstallerAfter && !AppMetadata.PathsEqual(Path.GetDirectoryName(currentExe), AppMetadata.GetDefaultInstallDirectory())))
            {
                cleanupSelfOnExit = true;
                selfPathToCleanup = currentExe;
            }

            if (isUninstall)
            {
                string targetUninstallDir = relocatedInstallDir;
                if (string.IsNullOrWhiteSpace(targetUninstallDir))
                {
                    string detectedDir, detectedExe, detectedVer;
                    if (AppMetadata.TryGetInstalledInfo(out detectedDir, out detectedExe, out detectedVer))
                        targetUninstallDir = detectedDir;
                    else
                        targetUninstallDir = AppMetadata.NormalizePath(Path.GetDirectoryName(currentExe));
                }

                // 如果当前卸载程序正在被卸载目录内运行，先复制到 %TEMP% 重新启动，避免锁死安装目录
                if (!isRelocated && !string.IsNullOrWhiteSpace(targetUninstallDir) &&
                    IsPathInsideDirectory(currentExe, targetUninstallDir))
                {
                    if (TryRelocateUninstallerToTemp(currentExe, targetUninstallDir, isSilent))
                    {
                        Shutdown(0);
                        return;
                    }
                }

                if (isRelocated)
                {
                    cleanupSelfOnExit = true;
                    selfPathToCleanup = currentExe;
                }

                if (isSilent)
                {
                    try
                    {
                        await InstallerEngine.UninstallAsync(new UninstallOptions
                        {
                            TargetDirectory = targetUninstallDir,
                            RemoveUserData = HasFlag(args, "/purge", "--purge")
                        }, null);
                        Shutdown(0);
                    }
                    catch
                    {
                        Shutdown(1);
                    }
                    return;
                }

                var uninstallWindow = new SetupWindow(isUninstallMode: true, targetUninstallDir: targetUninstallDir);
                MainWindow = uninstallWindow;
                uninstallWindow.Show();
                return;
            }

            if (isSilent)
            {
                try
                {
                    var scan = InstallerEngine.ScanEnvironment(customDir);
                    if (scan.Disposition == SetupDisposition.Downgrade && !isForce)
                    {
                        // 静默模式下默认阻止降级覆盖，防止误发旧版安装包导致版本回退
                        Shutdown(2);
                        return;
                    }

                    var mergedLegacyDirs = new HashSet<string>(scan.LegacyPortableDirs, StringComparer.OrdinalIgnoreCase);
                    foreach (var dir in explicitLegacyDirs)
                    {
                        var norm = AppMetadata.NormalizePath(dir);
                        if (!string.IsNullOrWhiteSpace(norm))
                            mergedLegacyDirs.Add(norm);
                    }

                    var initialSettings = SetupSettingsStore.BuildInitialSettings(currentExe);
                    bool resetConfig = HasFlag(args, "/reset-config", "--reset-config");
                    if (resetConfig)
                    {
                        // 强制按标准默认规则重置口令与开关（保留原用户名或读取飞秋/计算机名）
                        var userPaths = InstallDefaults.ResolveDesktopUserPaths();
                        bool ignored;
                        initialSettings.Username = InstallDefaults.ResolveUsername(userPaths.RoamingAppDataDir, out ignored);
                        initialSettings.Password = InstallDefaults.DefaultPassword;
                        initialSettings.AllowRemote = InstallDefaults.DefaultAllowRemote;
                        initialSettings.AutoHide = InstallDefaults.DefaultAutoHide;
                    }

                    var options = new InstallOptions
                    {
                        TargetDirectory = scan.RecommendedInstallDir,
                        AutoStartOnBoot = !HasFlag(args, "/noautostart", "--noautostart"),
                        CreateDesktopShortcut = !HasFlag(args, "/nodesktop", "--nodesktop"),
                        ConfigureFirewall = !HasFlag(args, "/nofirewall", "--nofirewall"),
                        CleanLegacyCopies = !HasFlag(args, "/keep-legacy", "--keep-legacy"),
                        LaunchAfterInstall = !noRestart,
                        DiscoveredLegacyDirs = mergedLegacyDirs.ToList(),
                        UserSettings = initialSettings,
                        OverwriteExistingSettings = resetConfig
                    };

                    await InstallerEngine.InstallAsync(options, null);
                    if (options.LaunchAfterInstall)
                        InstallerEngine.LaunchInstalledApp(options.TargetDirectory);

                    Shutdown(0);
                }
                catch
                {
                    Shutdown(1);
                }
                return;
            }

            var setupWindow = new SetupWindow(isUninstallMode: false, targetUninstallDir: null, initialCustomDir: customDir);
            MainWindow = setupWindow;
            setupWindow.Show();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            if (cleanupSelfOnExit && !string.IsNullOrWhiteSpace(selfPathToCleanup) && File.Exists(selfPathToCleanup))
            {
                try
                {
                    Process.Start(new ProcessStartInfo("cmd.exe",
                        "/c ping 127.0.0.1 -n 3 >nul & del /f /q \"" + selfPathToCleanup + "\"")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        WindowStyle = ProcessWindowStyle.Hidden
                    });
                }
                catch
                {
                }
            }
            base.OnExit(e);
        }

        static bool TryRelocateUninstallerToTemp(string currentExe, string installDir, bool isSilent)
        {
            try
            {
                var tempExe = Path.Combine(Path.GetTempPath(), "LanControlTool_Uninstall_" + Guid.NewGuid().ToString("N") + ".exe");
                File.Copy(currentExe, tempExe, true);

                var argList = new List<string>
                {
                    "/uninstall",
                    "--relocated",
                    "\"--install-dir=" + installDir + "\""
                };
                if (isSilent) argList.Add("/S");

                Process.Start(new ProcessStartInfo(tempExe, string.Join(" ", argList))
                {
                    WorkingDirectory = Path.GetTempPath(),
                    UseShellExecute = true
                });
                return true;
            }
            catch
            {
                return false;
            }
        }

        static bool IsPathInsideDirectory(string filePath, string directoryPath)
        {
            var fileNorm = AppMetadata.NormalizePath(filePath);
            var dirNorm = AppMetadata.NormalizePath(directoryPath);
            if (string.IsNullOrWhiteSpace(fileNorm) || string.IsNullOrWhiteSpace(dirNorm))
                return false;
            return fileNorm.StartsWith(dirNorm + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(fileNorm, dirNorm, StringComparison.OrdinalIgnoreCase);
        }

        static bool HasFlag(string[] args, params string[] candidates)
        {
            return args.Any(a => candidates.Any(c => string.Equals(a, c, StringComparison.OrdinalIgnoreCase)));
        }

        static string GetOptionValue(string[] args, params string[] prefixes)
        {
            foreach (var arg in args)
            {
                foreach (var prefix in prefixes)
                {
                    if (arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        return arg.Substring(prefix.Length).Trim().Trim('"');
                }
            }
            return null;
        }

        static List<string> GetOptionValues(string[] args, params string[] prefixes)
        {
            var values = new List<string>();
            foreach (var arg in args)
            {
                foreach (var prefix in prefixes)
                {
                    if (arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        var val = arg.Substring(prefix.Length).Trim().Trim('"');
                        if (!string.IsNullOrWhiteSpace(val))
                            values.Add(val);
                    }
                }
            }
            return values;
        }
    }
}
