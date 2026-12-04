using LanControlShared;
using Microsoft.Win32;
using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace LanControlSetup
{
    public partial class SetupWindow : Window
    {
        enum WizardStage
        {
            ConfigureInstall,
            ConfirmUninstall,
            Running,
            Completed
        }

        readonly bool uninstallMode;
        readonly string targetUninstallDir;
        EnvironmentScanResult scanResult;
        WizardStage currentStage;
        string finalInstalledDir;

        public SetupWindow(bool isUninstallMode, string targetUninstallDir, string initialCustomDir = null)
        {
            InitializeComponent();
            uninstallMode = isUninstallMode;
            this.targetUninstallDir = targetUninstallDir;

            HeaderVersionBadge.Text = "v" + AppMetadata.Version;
            Closing += SetupWindow_Closing;
            Closed += delegate { Application.Current?.Shutdown(0); };

            if (uninstallMode)
            {
                InitializeUninstallView();
            }
            else
            {
                InitializeInstallView(initialCustomDir);
            }
        }

        void SetupWindow_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (currentStage == WizardStage.Running)
            {
                e.Cancel = true;
            }
        }

        void InitializeInstallView(string initialCustomDir)
        {
            currentStage = WizardStage.ConfigureInstall;
            scanResult = InstallerEngine.ScanEnvironment(initialCustomDir);

            // 填充默认配置（或读取本机已有配置以便升级时保留/核对）
            var initialSettings = SetupSettingsStore.BuildInitialSettings(InstallerEngine.GetCurrentExecutablePath());
            UsernameBox.Text = initialSettings.Username;
            UsernameSourceText.Text = initialSettings.UsernameSourceHint;
            PasswordInputBox.Text = initialSettings.Password;
            AllowRemoteCheck.IsChecked = initialSettings.AllowRemote;
            AutoHideCheck.IsChecked = initialSettings.AutoHide;
            AppPathBox.Text = initialSettings.AppPath;
            BatPathBox.Text = initialSettings.BatPath;
            LogFolderBox.Text = initialSettings.LogFolder;
            DistributionFolderBox.Text = initialSettings.DistributionFolder;

            InstallDirBox.Text = scanResult.RecommendedInstallDir;
            if (scanResult.IsAlreadyInstalled)
            {
                InstallDirBox.IsReadOnly = true;
                BrowseDirButton.IsEnabled = false;
                InstallDirLockHint.Visibility = Visibility.Visible;
            }

            if (scanResult.Disposition == SetupDisposition.Upgrade)
            {
                ModePillText.Text = "覆盖升级";
                StatusBannerTitle.Text = "检测到已安装旧版 v" + scanResult.ExistingVersion + " → 将升级至 v" + AppMetadata.Version;
                StatusBannerDesc.Text = "已为您读取本机现有配置，可直接核对或修改；升级将自动关闭旧进程、覆盖原目录并确保开机自启生效。";
                PrimaryActionButton.Content = "立即升级";
            }
            else if (scanResult.Disposition == SetupDisposition.Reinstall)
            {
                ModePillText.Text = "修复 / 重装";
                StatusBannerTitle.Text = "本机已安装当前版本（v" + scanResult.ExistingVersion + "）";
                StatusBannerDesc.Text = "您可以调整下方本机配置并重新覆盖安装，程序文件、开机自启与防火墙规则将同步刷新。";
                PrimaryActionButton.Content = "保存并重装";
            }
            else if (scanResult.Disposition == SetupDisposition.Downgrade)
            {
                ModePillText.Text = "版本回退警告";
                StatusBannerBorder.Background = BrushFrom("#FEF3C7");
                StatusBannerBorder.BorderBrush = BrushFrom("#F59E0B");
                StatusBannerTitle.Foreground = BrushFrom("#92400E");
                StatusBannerTitle.Text = "注意：本机已安装更新的版本（v" + scanResult.ExistingVersion + "）";
                StatusBannerDesc.Text = "当前安装包版本为 v" + AppMetadata.Version + "，低于本机已安装版本。为避免出现版本不一致，建议取消并使用最新安装包。";
                PrimaryActionButton.Content = "仍要覆盖安装";
            }
            else
            {
                ModePillText.Text = "全新安装";
                StatusBannerTitle.Text = "欢迎安装《" + AppMetadata.ProductName + "》v" + AppMetadata.Version;
                StatusBannerDesc.Text = "确认下方参数后点击“立即安装”，将自动完成固定目录安装、写入配置、开启开机自启与防火墙规则。";
                PrimaryActionButton.Content = "立即安装";
            }

            if (scanResult.LegacyPortableDirs.Count > 0)
            {
                LegacyDetectedHintText.Visibility = Visibility.Visible;
                LegacyDetectedHintText.Text = "检测到 " + scanResult.LegacyPortableDirs.Count + " 处旧版免安装目录（" +
                    string.Join("；", scanResult.LegacyPortableDirs) + "），安装时将自动清理其旧版程序文件。";
            }
        }

        void InitializeUninstallView()
        {
            currentStage = WizardStage.ConfirmUninstall;
            Title = AppMetadata.ProductName + " 卸载向导";
            HeaderTitleText.Text = AppMetadata.ProductName + " 卸载向导";
            HeaderSubtitleText.Text = "移除本机已安装的程序组件、开机自启项与防火墙规则";
            ModePillText.Text = "程序卸载";

            InstallConfigPage.Visibility = Visibility.Collapsed;
            UninstallConfirmPage.Visibility = Visibility.Visible;

            string detectedDir, detectedExe, detectedVer;
            var verText = AppMetadata.TryGetInstalledInfo(out detectedDir, out detectedExe, out detectedVer) && !string.IsNullOrWhiteSpace(detectedVer)
                ? "v" + detectedVer
                : "v" + AppMetadata.Version;
            var dirText = !string.IsNullOrWhiteSpace(targetUninstallDir) ? targetUninstallDir : (detectedDir ?? AppMetadata.GetDefaultInstallDirectory());

            UninstallInfoText.Text =
                "即将从您的电脑卸载《" + AppMetadata.ProductName + "》（" + verText + "）。\n" +
                "安装位置：" + dirText;

            PrimaryActionButton.Style = (Style)FindResource("SetupDangerButton");
            PrimaryActionButton.Content = "立即卸载";
            FooterHintText.Text = "卸载过程会自动关闭正在运行的后台托盘实例";
        }

        void ResetIdentity_Click(object sender, RoutedEventArgs e)
        {
            var userPaths = InstallDefaults.ResolveDesktopUserPaths();
            bool fromFeiq;
            var resolved = InstallDefaults.ResolveUsername(userPaths.RoamingAppDataDir, out fromFeiq);
            UsernameBox.Text = resolved;
            UsernameSourceText.Text = fromFeiq ? "已自动读取飞秋昵称" : "未检测到飞秋，已使用计算机名";
            if (string.IsNullOrWhiteSpace(PasswordInputBox.Text))
                PasswordInputBox.Text = InstallDefaults.DefaultPassword;
        }

        void BrowseAppPath_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "选择远程重启命令对应的本地应用程序",
                Filter = "可执行程序 (*.exe)|*.exe|所有文件 (*.*)|*.*"
            };
            if (!string.IsNullOrWhiteSpace(AppPathBox.Text) && File.Exists(AppPathBox.Text))
                dialog.InitialDirectory = Path.GetDirectoryName(AppPathBox.Text);
            if (dialog.ShowDialog(this) == true)
                AppPathBox.Text = dialog.FileName;
        }

        void BrowseBatPath_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "选择远程执行对应的本地 BAT 脚本",
                Filter = "批处理文件 (*.bat;*.cmd)|*.bat;*.cmd|所有文件 (*.*)|*.*"
            };
            if (!string.IsNullOrWhiteSpace(BatPathBox.Text) && File.Exists(BatPathBox.Text))
                dialog.InitialDirectory = Path.GetDirectoryName(BatPathBox.Text);
            if (dialog.ShowDialog(this) == true)
                BatPathBox.Text = dialog.FileName;
        }

        void BrowseLogFolder_Click(object sender, RoutedEventArgs e)
        {
            using (var dialog = new Forms.FolderBrowserDialog())
            {
                dialog.Description = "选择运行日志保存文件夹";
                dialog.SelectedPath = LogFolderBox.Text;
                if (dialog.ShowDialog() == Forms.DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath))
                    LogFolderBox.Text = dialog.SelectedPath;
            }
        }

        void BrowseDistributionFolder_Click(object sender, RoutedEventArgs e)
        {
            using (var dialog = new Forms.FolderBrowserDialog())
            {
                dialog.Description = "选择文件分发接收保存目录";
                dialog.SelectedPath = DistributionFolderBox.Text;
                if (dialog.ShowDialog() == Forms.DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath))
                    DistributionFolderBox.Text = dialog.SelectedPath;
            }
        }

        void BrowseDir_Click(object sender, RoutedEventArgs e)
        {
            using (var dialog = new Forms.FolderBrowserDialog())
            {
                dialog.Description = "选择《" + AppMetadata.ProductName + "》安装目录";
                dialog.SelectedPath = InstallDirBox.Text;
                if (dialog.ShowDialog() == Forms.DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath))
                {
                    var selected = dialog.SelectedPath.Trim();
                    if (!selected.EndsWith(AppMetadata.AppId, StringComparison.OrdinalIgnoreCase))
                        selected = Path.Combine(selected, AppMetadata.AppId);
                    InstallDirBox.Text = selected;
                }
            }
        }

        void Cancel_Click(object sender, RoutedEventArgs e)
        {
            if (currentStage == WizardStage.Running) return;
            Close();
        }

        async void PrimaryAction_Click(object sender, RoutedEventArgs e)
        {
            if (currentStage == WizardStage.Completed)
            {
                if (!uninstallMode && LaunchNowCheck.IsChecked == true && !string.IsNullOrWhiteSpace(finalInstalledDir))
                {
                    InstallerEngine.LaunchInstalledApp(finalInstalledDir);
                }
                Close();
                return;
            }

            if (currentStage == WizardStage.ConfirmUninstall)
            {
                await RunUninstallFlowAsync();
                return;
            }

            if (currentStage == WizardStage.ConfigureInstall)
            {
                await RunInstallFlowAsync();
            }
        }

        async System.Threading.Tasks.Task RunInstallFlowAsync()
        {
            var username = (UsernameBox.Text ?? "").Trim();
            var password = (PasswordInputBox.Text ?? "").Trim();
            var allowRemote = AllowRemoteCheck.IsChecked == true;
            var autoHide = AutoHideCheck.IsChecked == true;
            var appPath = (AppPathBox.Text ?? "").Trim();
            var batPath = (BatPathBox.Text ?? "").Trim();
            var logFolder = (LogFolderBox.Text ?? "").Trim();
            var distFolder = (DistributionFolderBox.Text ?? "").Trim();
            var targetDir = (InstallDirBox.Text ?? "").Trim();

            if (string.IsNullOrWhiteSpace(username))
            {
                System.Windows.MessageBox.Show(this, "账户名不能为空，请填写局域网显示名称。", "设置不完整", MessageBoxButton.OK, MessageBoxImage.Warning);
                UsernameBox.Focus();
                return;
            }

            if (allowRemote && string.IsNullOrWhiteSpace(password))
            {
                System.Windows.MessageBox.Show(this, "勾选“允许其他设备远程控制本机”时，连接密码不能为空。", "设置不完整", MessageBoxButton.OK, MessageBoxImage.Warning);
                PasswordInputBox.Focus();
                return;
            }

            if (string.IsNullOrWhiteSpace(logFolder) || !Path.IsPathRooted(logFolder))
            {
                System.Windows.MessageBox.Show(this, "请选择有效的运行日志保存目录。", "设置不完整", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (string.IsNullOrWhiteSpace(distFolder) || !Path.IsPathRooted(distFolder))
            {
                System.Windows.MessageBox.Show(this, "请选择有效的文件分发接收目录。", "设置不完整", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (string.IsNullOrWhiteSpace(targetDir) || !Path.IsPathRooted(targetDir))
            {
                System.Windows.MessageBox.Show(this, "请输入有效的完整安装目录路径。", "安装目录无效", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (scanResult != null && scanResult.Disposition == SetupDisposition.Downgrade)
            {
                var confirm = System.Windows.MessageBox.Show(
                    this,
                    "本机已安装更高版本（v" + scanResult.ExistingVersion + "），确定要用旧版本（v" + AppMetadata.Version + "）覆盖吗？",
                    "确认版本回退",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (confirm != MessageBoxResult.Yes)
                    return;
            }

            var userSettings = new UserSetupSettings
            {
                Username = username,
                Password = password,
                AllowRemote = allowRemote,
                AutoHide = autoHide,
                AppPath = appPath,
                BatPath = batPath,
                LogFolder = logFolder,
                DistributionFolder = distFolder
            };

            var options = new InstallOptions
            {
                TargetDirectory = targetDir,
                // 自动加入开机自启并配置系统防火墙放行
                AutoStartOnBoot = true,
                ConfigureFirewall = true,
                CreateDesktopShortcut = DesktopShortcutCheck.IsChecked == true,
                CleanLegacyCopies = CleanLegacyCheck.IsChecked == true,
                DiscoveredLegacyDirs = scanResult?.LegacyPortableDirs,
                UserSettings = userSettings,
                OverwriteExistingSettings = true
            };

            EnterRunningStage("正在安装并配置《" + AppMetadata.ProductName + "》v" + AppMetadata.Version + "…");

            try
            {
                var progress = new Progress<ProgressReport>(UpdateProgress);
                var summary = await InstallerEngine.InstallAsync(options, progress);
                finalInstalledDir = summary.TargetDirectory;

                var extra = "";
                if (summary.CleanedLegacyDirectories > 0 || summary.CleanedStaleShortcuts > 0)
                {
                    extra = "\n已自动清理 " + summary.CleanedLegacyDirectories + " 处旧版免安装目录、" +
                            summary.CleanedStaleShortcuts + " 个旧版快捷方式/启动项。";
                }

                EnterCompletedStage(
                    scanResult != null && scanResult.Disposition == SetupDisposition.Upgrade
                        ? "版本升级与配置同步完成（v" + AppMetadata.Version + "）"
                        : "安装与初始化配置完成（v" + AppMetadata.Version + "）",
                    "安装目录：" + summary.TargetDirectory +
                    "\n当前账户名：" + username +
                    "  |  远程可控制：" + (allowRemote ? "已开启" : "已关闭") +
                    "  |  启动最小化：" + (autoHide ? "已开启" : "已关闭") +
                    "\n开机自启：已自动开启（所有登录用户生效）" + extra,
                    showLaunchCheck: true);
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show(this, "安装过程中发生错误：\n\n" + ex.Message, "安装失败", MessageBoxButton.OK, MessageBoxImage.Error);
                currentStage = WizardStage.ConfigureInstall;
                ProgressPage.Visibility = Visibility.Collapsed;
                InstallConfigPage.Visibility = Visibility.Visible;
                CancelButton.IsEnabled = true;
                PrimaryActionButton.IsEnabled = true;
            }
        }

        async System.Threading.Tasks.Task RunUninstallFlowAsync()
        {
            var options = new UninstallOptions
            {
                TargetDirectory = targetUninstallDir,
                RemoveUserData = PurgeUserDataCheck.IsChecked == true
            };

            EnterRunningStage("正在卸载《" + AppMetadata.ProductName + "》…");

            try
            {
                var progress = new Progress<ProgressReport>(UpdateProgress);
                await InstallerEngine.UninstallAsync(options, progress);

                EnterCompletedStage(
                    "卸载已完成",
                    "《" + AppMetadata.ProductName + "》及开机自启项已从您的电脑移除。" +
                    (options.RemoveUserData ? "\n个人配置文件与日志已同步清除。" : "\n您的个人配置文件已保留，日后重装可继续使用。"),
                    showLaunchCheck: false);
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show(this, "卸载过程中发生错误：\n\n" + ex.Message, "卸载失败", MessageBoxButton.OK, MessageBoxImage.Error);
                currentStage = WizardStage.ConfirmUninstall;
                ProgressPage.Visibility = Visibility.Collapsed;
                UninstallConfirmPage.Visibility = Visibility.Visible;
                CancelButton.IsEnabled = true;
                PrimaryActionButton.IsEnabled = true;
            }
        }

        void EnterRunningStage(string initialTitle)
        {
            currentStage = WizardStage.Running;
            InstallConfigPage.Visibility = Visibility.Collapsed;
            UninstallConfirmPage.Visibility = Visibility.Collapsed;
            CompletePage.Visibility = Visibility.Collapsed;
            ProgressPage.Visibility = Visibility.Visible;

            ProgressStageText.Text = initialTitle;
            InstallProgressBar.Value = 2;
            ProgressLogBox.Clear();
            CancelButton.IsEnabled = false;
            PrimaryActionButton.IsEnabled = false;
        }

        void UpdateProgress(ProgressReport report)
        {
            if (report == null) return;
            InstallProgressBar.Value = Math.Max(0, Math.Min(100, report.Percent));
            if (!string.IsNullOrWhiteSpace(report.Message))
            {
                ProgressStageText.Text = report.Message;
                ProgressLogBox.AppendText("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + report.Message + Environment.NewLine);
                ProgressLogBox.ScrollToEnd();
            }
        }

        void EnterCompletedStage(string title, string summary, bool showLaunchCheck)
        {
            currentStage = WizardStage.Completed;
            ProgressPage.Visibility = Visibility.Collapsed;
            CompletePage.Visibility = Visibility.Visible;

            CompleteTitleText.Text = title;
            CompleteSummaryText.Text = summary;
            LaunchNowCheck.Visibility = showLaunchCheck ? Visibility.Visible : Visibility.Collapsed;
            LaunchNowCheck.IsChecked = showLaunchCheck;

            CancelButton.Visibility = Visibility.Collapsed;
            PrimaryActionButton.Style = (Style)FindResource("SetupPrimaryButton");
            PrimaryActionButton.Content = "完成";
            PrimaryActionButton.IsEnabled = true;
        }

        static SolidColorBrush BrushFrom(string hex)
        {
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        }
    }
}
