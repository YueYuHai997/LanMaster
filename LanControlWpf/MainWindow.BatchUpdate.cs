using LanControlShared;
using Microsoft.Win32;
using MonoTorrent;
using MonoTorrent.Client;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace LanControlWpf
{
    public partial class MainWindow
    {
        readonly ObservableCollection<BatchUpdateItem> batchUpdateItems = new ObservableCollection<BatchUpdateItem>();
        readonly ConcurrentDictionary<string, string> hostedSetupFiles = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string selectedUpdatePackagePath;
        string selectedUpdatePackageVersion;
        bool batchUpdateRunning;

        void InitializeBatchUpdateModule()
        {
            BatchUpdateDeviceList.ItemsSource = devices;
            BatchUpdateTaskList.ItemsSource = batchUpdateItems;
            batchUpdateItems.CollectionChanged += delegate
            {
                if (BatchUpdateEmptyText != null)
                    BatchUpdateEmptyText.Visibility = batchUpdateItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            };
            BatchUpdatePasswordBox.Password = settings?.Password ?? InstallDefaults.DefaultPassword;
            TryAutoDetectDefaultSetupPackage();
        }

        void OpenBatchUpdateModule()
        {
            SetActivePage(true);
            ModulesHubView.Visibility = Visibility.Collapsed;
            DistributionModuleView.Visibility = Visibility.Collapsed;
            IpSwitchModuleView.Visibility = Visibility.Collapsed;
            BatchUpdateModuleView.Visibility = Visibility.Visible;
            if (string.IsNullOrWhiteSpace(BatchUpdatePasswordBox.Password) && !string.IsNullOrWhiteSpace(PasswordBox.Password))
                BatchUpdatePasswordBox.Password = PasswordBox.Password;
            if (string.IsNullOrWhiteSpace(selectedUpdatePackagePath) || !File.Exists(selectedUpdatePackagePath))
                TryAutoDetectDefaultSetupPackage();
            UpdateSelectionText();
            UpdateModuleSummaries();
        }

        void OpenBatchUpdateModule_Click(object s, MouseButtonEventArgs e)
        {
            OpenBatchUpdateModule();
        }

        void TryAutoDetectDefaultSetupPackage()
        {
            var baseDir = AppDomain.CurrentDomain.BaseDirectory;
            var candidates = new List<string>
            {
                Path.Combine(baseDir, AppMetadata.SetupExeName),
                Path.Combine(baseDir, @"..\..\..\release\" + AppMetadata.SetupExeName),
                Path.Combine(baseDir, @"..\..\release\" + AppMetadata.SetupExeName),
                Path.Combine(baseDir, AppMetadata.UninstallExeName)
            };

            foreach (var raw in candidates)
            {
                try
                {
                    var full = Path.GetFullPath(raw);
                    string ver, err;
                    if (File.Exists(full) && ValidateSetupPackage(full, out ver, out err))
                    {
                        SetSelectedSetupPackage(full, ver);
                        return;
                    }
                }
                catch
                {
                }
            }

            UpdatePackageInfoText.Text = "请选择要推送的单文件安装包（LanControlToolSetup.exe）";
        }

        void SetSelectedSetupPackage(string fullPath, string version)
        {
            selectedUpdatePackagePath = fullPath;
            selectedUpdatePackageVersion = version;
            UpdatePackagePathBox.Text = fullPath;
            var sizeMb = (new FileInfo(fullPath).Length / 1024.0 / 1024.0).ToString("F2");
            var isBuiltInMirror = string.Equals(Path.GetFileName(fullPath), AppMetadata.UninstallExeName, StringComparison.OrdinalIgnoreCase);
            UpdatePackageInfoText.Text = "已识别安装包版本：v" + version + "  ·  大小 " + sizeMb + " MB" +
                                         (isBuiltInMirror ? "（自动使用本机内置安装镜像）" : "");
            UpdateBatchUpdateSummaries();
        }

        static bool ValidateSetupPackage(string filePath, out string packageVersion, out string error)
        {
            packageVersion = null;
            error = null;
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                error = "所选安装包文件不存在。";
                return false;
            }

            try
            {
                var info = FileVersionInfo.GetVersionInfo(filePath);
                var ver = !string.IsNullOrWhiteSpace(info.ProductVersion) ? info.ProductVersion : info.FileVersion;
                packageVersion = AppMetadata.NormalizeVersionText(ver);
                if (string.IsNullOrWhiteSpace(packageVersion))
                {
                    error = "无法读取该文件的版本号，请确认选择的是 LanControlToolSetup.exe。";
                    return false;
                }

                if (!string.IsNullOrWhiteSpace(info.ProductName) &&
                    info.ProductName.IndexOf(AppMetadata.ProductName, StringComparison.OrdinalIgnoreCase) < 0 &&
                    Path.GetFileName(filePath).IndexOf("LanControlTool", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    error = "该程序不是《" + AppMetadata.ProductName + "》安装包。";
                    return false;
                }

                var sizeBytes = new FileInfo(filePath).Length;
                if (sizeBytes < 512 * 1024)
                {
                    error = "该可执行文件体积过小，似乎是独立主程序而非包含运行库的完整安装包（LanControlToolSetup.exe）。";
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                error = "读取安装包信息失败：" + ex.Message;
                return false;
            }
        }

        void ChooseUpdatePackage_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "选择要批量推送的安装包（LanControlToolSetup.exe）",
                Filter = "安装程序 (LanControlToolSetup*.exe;*.exe)|*.exe"
            };
            if (dialog.ShowDialog() != true) return;

            string ver, err;
            if (!ValidateSetupPackage(dialog.FileName, out ver, out err))
            {
                MessageBox.Show(err, "无效的安装包", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            SetSelectedSetupPackage(dialog.FileName, ver);
        }

        void SelectOutdatedDevices_Click(object sender, RoutedEventArgs e)
        {
            var targetVer = !string.IsNullOrWhiteSpace(selectedUpdatePackageVersion)
                ? selectedUpdatePackageVersion
                : AppMetadata.Version;

            int matched = 0;
            foreach (var d in devices)
            {
                if (!d.IsOnline)
                {
                    d.IsSelected = false;
                    continue;
                }

                bool outdated = string.IsNullOrWhiteSpace(d.Version) ||
                                AppMetadata.CompareVersions(d.Version, targetVer) < 0;
                d.IsSelected = outdated;
                if (outdated) matched++;
            }

            DeviceGrid.Items.Refresh();
            DistributionDeviceList.Items.Refresh();
            BatchUpdateDeviceList.Items.Refresh();
            UpdateSelectionText();

            if (matched == 0)
            {
                MessageBox.Show("当前所有在线设备版本均已是 v" + targetVer + "（或更高版本），无需升级。",
                    "版本已同步", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        void UpdateBatchUpdateSummaries()
        {
            var targetVer = !string.IsNullOrWhiteSpace(selectedUpdatePackageVersion)
                ? selectedUpdatePackageVersion
                : AppMetadata.Version;

            if (ModuleUpdateSummaryText != null)
            {
                var onlineDevices = devices.Where(x => x.IsOnline).ToList();
                var outdatedCount = onlineDevices.Count(x =>
                    string.IsNullOrWhiteSpace(x.Version) || AppMetadata.CompareVersions(x.Version, targetVer) < 0);

                if (onlineDevices.Count == 0)
                {
                    ModuleUpdateSummaryText.Text = "点击进入选择安装包并批量升级在线设备";
                }
                else if (outdatedCount > 0)
                {
                    ModuleUpdateSummaryText.Text = "发现 " + outdatedCount + " 台旧版 / 免安装版设备 · 点击一键升级";
                }
                else
                {
                    ModuleUpdateSummaryText.Text = "全部 " + onlineDevices.Count + " 台在线设备已是最新 (v" + targetVer + ")";
                }
            }

            UpdateBatchUpdateSelectionHint();
        }

        void UpdateBatchUpdateSelectionHint()
        {
            if (BatchUpdateHintText == null) return;
            var selectedOnline = devices.Where(x => x.IsSelected && x.IsOnline).ToList();
            if (selectedOnline.Count == 0)
            {
                BatchUpdateHintText.Text = "请在上方勾选需要升级的在线设备，或点击“仅选旧版”";
                return;
            }

            int legacyCount = selectedOnline.Count(x => string.IsNullOrWhiteSpace(x.Version));
            BatchUpdateHintText.Text = "已选 " + selectedOnline.Count + " 台在线设备" +
                                       (legacyCount > 0 ? "（含 " + legacyCount + " 台旧版 exe 客户端，将自动转换为安装版并清理旧文件）" : "");
        }

        async void StartBatchUpdate_Click(object sender, RoutedEventArgs e)
        {
            if (batchUpdateRunning) return;

            var packagePath = (UpdatePackagePathBox.Text ?? "").Trim();
            string packageVer, packageErr;
            if (!ValidateSetupPackage(packagePath, out packageVer, out packageErr))
            {
                MessageBox.Show(packageErr, "无法开始批量更新", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            SetSelectedSetupPackage(packagePath, packageVer);

            var targets = devices.Where(x => x.IsSelected && x.IsOnline).ToList();
            if (targets.Count == 0)
            {
                MessageBox.Show("请先选择至少一台在线设备。", "未选择设备", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var password = (BatchUpdatePasswordBox.Password ?? "").Trim();
            if (string.IsNullOrWhiteSpace(password))
                password = (PasswordBox.Password ?? "").Trim();
            if (string.IsNullOrWhiteSpace(password))
            {
                MessageBox.Show("请输入目标设备当前的远程控制口令（如 Admin 或旧版口令）。", "缺少控制口令", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            bool unifyConfig = UnifyDefaultConfigCheck.IsChecked == true;
            var targetListText = string.Join("\n", targets.Select(x =>
                "• " + x.Username + " (" + x.IP + ")  [" + (string.IsNullOrWhiteSpace(x.Version) ? "旧版便携exe" : "v" + x.Version) + " → v" + packageVer + "]"));

            var confirmMsg = "确定向以下 " + targets.Count + " 台设备批量推送安装 v" + packageVer + " 吗？\n\n" +
                             "• 旧版免安装 exe 客户端将自动转为标准安装版，并自动清理原旧版文件与旧启动项\n" +
                             "• 已安装版客户端将自动后台静默覆盖升级并重启上线\n" +
                             (unifyConfig ? "• 已勾选统一重置配置：升级后目标口令将统一设为 Admin 并开启可控制与最小化\n\n" : "• 将保留各台设备原有的个性化配置\n\n") +
                             targetListText;

            if (MessageBox.Show(confirmMsg, "确认批量远程更新", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            batchUpdateRunning = true;
            StartBatchUpdateButton.IsEnabled = false;
            try
            {
                EnsureDistributionServices();
                var sha256Hex = ComputeFileSha256Hex(packagePath);
                var hostToken = Guid.NewGuid().ToString("N");
                hostedSetupFiles[hostToken] = packagePath;

                var itemMap = new Dictionary<string, BatchUpdateItem>(StringComparer.OrdinalIgnoreCase);
                foreach (var d in targets)
                {
                    var item = new BatchUpdateItem
                    {
                        DeviceId = d.DeviceId,
                        Username = d.Username,
                        IP = d.IP,
                        PreviousVersionText = string.IsNullOrWhiteSpace(d.Version) ? "旧版(exe)" : "v" + d.Version,
                        TargetVersion = packageVer,
                        Stage = DeviceUpdateStage.Pending,
                        StatusText = "正在连接目标设备…",
                        DetailText = "等待鉴权响应"
                    };
                    batchUpdateItems.Insert(0, item);
                    itemMap[d.DeviceId] = item;
                }

                // 区分支持原生 self_update 协议的新客户端 (>= 1.0.2) 与旧版客户端 (< 1.0.2 或未上报版本号的便携版)
                var modernTargets = new List<DeviceInfo>();
                var legacyTargets = new List<DeviceInfo>();
                foreach (var d in targets)
                {
                    if (!string.IsNullOrWhiteSpace(d.Version) && AppMetadata.CompareVersions(d.Version, "1.0.2") >= 0)
                        modernTargets.Add(d);
                    else
                        legacyTargets.Add(d);
                }

                Log("开始批量远程更新至 v" + packageVer + "：共 " + targets.Count + " 台（新版协议 " + modernTargets.Count + " 台，旧版兼容升级 " + legacyTargets.Count + " 台）");

                var runningTasks = new List<Task>();

                foreach (var d in modernTargets)
                {
                    runningTasks.Add(UpgradeModernDeviceAsync(d, itemMap[d.DeviceId], password, hostToken, sha256Hex, packageVer, unifyConfig));
                }

                if (legacyTargets.Count > 0)
                {
                    runningTasks.Add(UpgradeLegacyDevicesViaP2PAsync(legacyTargets, itemMap, packagePath, password, packageVer, unifyConfig));
                }

                await Task.WhenAll(runningTasks);
                UpdateModuleSummaries();
            }
            catch (Exception ex)
            {
                MessageBox.Show("批量更新启动异常：" + ex.Message, "更新异常", MessageBoxButton.OK, MessageBoxImage.Error);
                Log("批量更新异常：" + ex);
            }
            finally
            {
                batchUpdateRunning = false;
                StartBatchUpdateButton.IsEnabled = true;
            }
        }

        async Task UpgradeModernDeviceAsync(
            DeviceInfo device,
            BatchUpdateItem item,
            string password,
            string hostToken,
            string sha256Hex,
            string targetVersion,
            bool resetConfig)
        {
            var localIp = GetLocalIpForTarget(device.IP);
            var url = "http://" + localIp + ":45672/setup/" + hostToken + "/" + AppMetadata.SetupExeName;
            var payload = url + "|" + sha256Hex + "|" + targetVersion + "|" + (resetConfig ? "1" : "0");

            item.Stage = DeviceUpdateStage.Transferring;
            item.StatusText = "正在下发升级指令…";

            var res = await SendCommand(device, "self_update", password, payload);
            if (!res.Success)
            {
                item.Stage = DeviceUpdateStage.Failed;
                item.StatusText = "指令发送失败：" + res.Message;
                item.DetailText = "请检查目标设备是否开启远程控制及口令是否正确";
                return;
            }

            item.Stage = DeviceUpdateStage.Installing;
            item.StatusText = "目标已接收升级任务，正在下载并静默覆盖安装…";
            item.DetailText = "等待目标设备重启并以 v" + targetVersion + " 重新上线";

            await WaitForDeviceUpgradedOnlineAsync(device.DeviceId, device.IP, targetVersion, item);
        }

        async Task UpgradeLegacyDevicesViaP2PAsync(
            List<DeviceInfo> legacyTargets,
            Dictionary<string, BatchUpdateItem> itemMap,
            string packagePath,
            string password,
            string targetVersion,
            bool resetConfig)
        {
            // 将安装包准备为固定名称 LanControlToolSetup.exe，使旧版客户端通过内置 P2P 分发接收到确定文件名
            var stagingDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "LanControlTool", "Distribution", "UpdateStaging");
            Directory.CreateDirectory(stagingDir);
            var stagedSetupPath = Path.Combine(stagingDir, AppMetadata.SetupExeName);
            File.Copy(packagePath, stagedSetupPath, true);

            var sourceIp = GetLocalIpForTarget(legacyTargets[0].IP);
            var distTaskId = "upd_" + Guid.NewGuid().ToString("N");
            var torrentFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "LanControlTool", "Distribution", "Torrents");
            Directory.CreateDirectory(torrentFolder);
            var torrentPath = Path.Combine(torrentFolder, distTaskId + ".torrent");

            var creator = new TorrentCreator(TorrentType.V1Only)
            {
                Private = true,
                CreatedBy = "LanControlTool",
                Comment = "局域网控制工具批量升级包",
                Announce = "udp://" + sourceIp + ":6970/announce"
            };
            await creator.CreateAsync(new TorrentFileSource(stagedSetupPath), torrentPath);

            var distTask = new DistributionTask
            {
                Id = distTaskId,
                Name = AppMetadata.SetupExeName + " (v" + targetVersion + ")",
                SourcePath = stagedSetupPath,
                TorrentPath = torrentPath,
                SourceIp = sourceIp,
                TorrentUrl = "http://" + sourceIp + ":45672/torrent/" + distTaskId,
                TargetDeviceIds = legacyTargets.Select(x => x.DeviceId).ToList(),
                Status = "批量升级包分发中"
            };
            distributionMap[distTaskId] = distTask;

            var torrent = Torrent.Load(torrentPath);
            var existingMgr = torrentEngine.Contains(torrent)
                ? torrentEngine.Torrents.FirstOrDefault(x => x.Torrent != null && x.Torrent.InfoHashes.Equals(torrent.InfoHashes))
                : null;
            if (existingMgr == null)
            {
                existingMgr = await torrentEngine.AddAsync(torrent, stagingDir);
                await existingMgr.StartAsync();
            }
            distributionManagers[distTaskId] = existingMgr;

            var perDeviceTasks = legacyTargets.Select(d =>
                RunSingleLegacyDeviceP2PUpgradeAsync(d, itemMap[d.DeviceId], distTaskId, password, targetVersion, resetConfig)).ToList();

            await Task.WhenAll(perDeviceTasks);
        }

        async Task RunSingleLegacyDeviceP2PUpgradeAsync(
            DeviceInfo device,
            BatchUpdateItem item,
            string distTaskId,
            string password,
            string targetVersion,
            bool resetConfig)
        {
            var localIp = GetLocalIpForTarget(device.IP);
            var torrentUrl = "http://" + localIp + ":45672/torrent/" + distTaskId;

            item.Stage = DeviceUpdateStage.Transferring;
            item.StatusText = "正在通过 P2P 通道推送新版安装包…";
            item.DetailText = "兼容旧版便携 exe 客户端传输协议";

            var offerResult = await SendCommand(device, "distribution", password, distTaskId + "|" + torrentUrl);
            if (!offerResult.Success)
            {
                item.Stage = DeviceUpdateStage.Failed;
                item.StatusText = "推送安装包失败：" + offerResult.Message;
                item.DetailText = "请确认旧版客户端已开启远程控制且口令匹配";
                return;
            }

            // 等待旧版客户端回报 P2P 下载进度达到 100%
            var downloadDeadline = DateTime.UtcNow.AddSeconds(90);
            bool downloaded = false;
            while (DateTime.UtcNow < downloadDeadline)
            {
                ConcurrentDictionary<string, DistributionPeerStatus> peers;
                DistributionPeerStatus peerStatus;
                if (distributionPeers.TryGetValue(distTaskId, out peers) &&
                    peers.TryGetValue(device.DeviceId, out peerStatus))
                {
                    item.DetailText = "安装包传输进度：" + peerStatus.Progress.ToString("F1") + "%";
                    if (peerStatus.Progress >= 100.0)
                    {
                        downloaded = true;
                        break;
                    }
                }
                await Task.Delay(800);
            }

            if (!downloaded)
            {
                item.Stage = DeviceUpdateStage.Failed;
                item.StatusText = "等待目标设备接收安装包超时";
                item.DetailText = "请检查目标机防火墙或磁盘空间";
                return;
            }

            // 安装包已落盘至旧客户端本地接收目录，触发本地静默安装（安装器会自动识别运行中的旧 exe 目录并清理旧文件）
            await Task.Delay(500);
            item.Stage = DeviceUpdateStage.Installing;
            item.StatusText = "安装包传输完成，正在执行安装并自动清理旧版 exe…";
            item.DetailText = "正在转为标准安装版 (C:\\Program Files\\LanControlTool)";

            var cmdFlags = "/S --delete-installer-after" + (resetConfig ? " --reset-config" : "");
            var psArgArray = resetConfig
                ? "@('/S','--delete-installer-after','--reset-config')"
                : "@('/S','--delete-installer-after')";
            var defaultPkg = "%USERPROFILE%\\Documents\\LanControlTool\\Downloads\\" + AppMetadata.SetupExeName;
            var launchCmd = "cd /d \"%TEMP%\" && if exist \"" + defaultPkg + "\" (start \"\" \"" + defaultPkg + "\" " + cmdFlags + ") else (powershell.exe -NoProfile -WindowStyle Hidden -Command \"Set-Location $env:TEMP; $cfg=Join-Path $env:APPDATA 'LanControlTool\\settings.json'; $dir=Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'LanControlTool\\Downloads'; if(Test-Path $cfg){ try{ $j=ConvertFrom-Json (Get-Content $cfg -Raw -Encoding UTF8); if($j.DistributionFolder){ $dir=$j.DistributionFolder } }catch{} }; $exe=Join-Path $dir '" + AppMetadata.SetupExeName + "'; if(Test-Path $exe){ Start-Process -FilePath $exe -ArgumentList " + psArgArray + " }\")";

            var execRes = await SendCommand(device, "cmd", password, launchCmd);
            if (!execRes.Success)
            {
                item.Stage = DeviceUpdateStage.Failed;
                item.StatusText = "启动安装器失败：" + execRes.Message;
                return;
            }

            await WaitForDeviceUpgradedOnlineAsync(device.DeviceId, device.IP, targetVersion, item);
        }

        async Task WaitForDeviceUpgradedOnlineAsync(string deviceId, string targetIp, string expectedVersion, BatchUpdateItem item)
        {
            // 先等待数秒让旧进程退出重启
            await Task.Delay(3500);
            Broadcast();

            var deadline = DateTime.UtcNow.AddSeconds(55);
            while (DateTime.UtcNow < deadline)
            {
                var match = deviceMap.Values.FirstOrDefault(x =>
                    x.IsOnline &&
                    (string.Equals(x.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(x.IP, targetIp, StringComparison.OrdinalIgnoreCase)));

                if (match != null && !string.IsNullOrWhiteSpace(match.Version) &&
                    AppMetadata.CompareVersions(match.Version, expectedVersion) == 0)
                {
                    item.Stage = DeviceUpdateStage.Succeeded;
                    item.StatusText = "✓ 已升级至 v" + match.Version + " 并自动清理旧版";
                    item.DetailText = "设备已重新上线 · 标准安装模式运行中";
                    Log("设备升级成功：" + match.Username + " (" + match.IP + ") -> v" + match.Version);
                    return;
                }

                Broadcast();
                await Task.Delay(2200);
            }

            item.Stage = DeviceUpdateStage.Failed;
            item.StatusText = "等待新版本重连超时";
            item.DetailText = "若目标电脑开启了系统 UAC 弹窗拦截，请在目标电脑确认一次授权（首次转为安装版后生效）";
        }

        async Task<bool> TryServeSetupPackageHttpAsync(string requestPath, NetworkStream stream)
        {
            var clean = (requestPath ?? "").Split('?')[0].Trim('/');
            if (!clean.StartsWith("setup/", StringComparison.OrdinalIgnoreCase))
                return false;

            var parts = clean.Split('/');
            var token = parts.Length >= 2 ? parts[1] : "";
            string filePath;
            if (!string.IsNullOrWhiteSpace(token) && hostedSetupFiles.TryGetValue(token, out filePath) && File.Exists(filePath))
            {
                var fileInfo = new FileInfo(filePath);
                var header = Encoding.ASCII.GetBytes(
                    "HTTP/1.1 200 OK\r\n" +
                    "Content-Type: application/octet-stream\r\n" +
                    "Content-Length: " + fileInfo.Length + "\r\n" +
                    "Connection: close\r\n\r\n");
                await stream.WriteAsync(header, 0, header.Length);

                using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var buf = new byte[65536];
                    int read;
                    while ((read = await fs.ReadAsync(buf, 0, buf.Length)) > 0)
                    {
                        await stream.WriteAsync(buf, 0, read);
                    }
                }
            }
            else
            {
                var notFound = Encoding.ASCII.GetBytes("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(notFound, 0, notFound.Length);
            }
            return true;
        }

        async Task HandleIncomingSelfUpdateAsync(string payload)
        {
            try
            {
                var parts = (payload ?? "").Split('|');
                if (parts.Length < 3) return;

                var downloadUrl = parts[0].Trim();
                var expectedSha256 = parts[1].Trim();
                var targetVersion = parts[2].Trim();
                bool resetConfig = parts.Length >= 4 && parts[3].Trim() == "1";

                Log("正在下载远程更新包 v" + targetVersion + "…");
                var tempSetupPath = Path.Combine(
                    Path.GetTempPath(),
                    "LanControlToolSetup_" + targetVersion + "_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".exe");

                using (var wc = new WebClient())
                {
                    await wc.DownloadFileTaskAsync(new Uri(downloadUrl), tempSetupPath);
                }

                var actualSha256 = ComputeFileSha256Hex(tempSetupPath);
                if (!string.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(tempSetupPath); } catch { }
                    Log("远程更新包 SHA-256 校验未通过，已中止升级");
                    return;
                }

                var args = "/S --cleanup-self" + (resetConfig ? " --reset-config" : "");
                Log("更新包校验通过，正在启动静默升级 v" + targetVersion + "…");

                Process.Start(new ProcessStartInfo(tempSetupPath, args)
                {
                    WorkingDirectory = Path.GetTempPath(),
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                Log("执行远程自动升级失败：" + ex.Message);
            }
        }

        static string ComputeFileSha256Hex(string filePath)
        {
            using (var sha = SHA256.Create())
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var hash = sha.ComputeHash(fs);
                var sb = new StringBuilder(hash.Length * 2);
                foreach (var b in hash)
                    sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        string GetLocalIpForTarget(string targetIp)
        {
            try
            {
                IPAddress remoteAddr;
                if (IPAddress.TryParse(targetIp, out remoteAddr))
                {
                    using (var sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                    {
                        sock.Connect(new IPEndPoint(remoteAddr, CommandPort));
                        var localEp = sock.LocalEndPoint as IPEndPoint;
                        if (localEp != null && !IPAddress.IsLoopback(localEp.Address))
                            return localEp.Address.ToString();
                    }
                }
            }
            catch
            {
            }
            return LocalIPv4();
        }
    }
}
