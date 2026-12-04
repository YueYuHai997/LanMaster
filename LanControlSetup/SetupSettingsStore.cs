using LanControlShared;
using LanControlWpf;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace LanControlWpf
{
    // 与主程序 LanControlWpf/Models.cs 保持完全一致的数据契约，确保安装程序生成的 settings.json 无缝兼容
    [DataContract]
    internal sealed class Settings
    {
        [DataMember] public string DeviceId { get; set; }
        [DataMember] public string Username { get; set; }
        [DataMember] public string Password { get; set; }
        [DataMember] public string AppPath { get; set; }
        [DataMember] public string BatPath { get; set; }
        [DataMember] public string LogFolder { get; set; }
        [DataMember] public string DistributionFolder { get; set; }
        [DataMember] public bool AllowRemote { get; set; }
        [DataMember] public bool AutoHide { get; set; }
        [DataMember] public List<SavedDevice> Devices { get; set; }
        [DataMember(EmitDefaultValue = false)] public string LastNetworkAdapterId { get; set; }
        [DataMember(EmitDefaultValue = false)] public List<SavedIpProfile> IpProfiles { get; set; }
    }

    [DataContract]
    internal sealed class SavedDevice
    {
        [DataMember] public string DeviceId { get; set; }
        [DataMember] public string Username { get; set; }
        [DataMember] public string IP { get; set; }
        [DataMember] public string Mac { get; set; }
        [DataMember] public bool AllowRemote { get; set; }
        [DataMember] public bool HasApp { get; set; }
        [DataMember] public bool HasBat { get; set; }
        [DataMember] public DateTime LastSeen { get; set; }
        [DataMember(EmitDefaultValue = false)] public string Version { get; set; }
        [DataMember(EmitDefaultValue = false)] public string ColorHex { get; set; }
        [DataMember(EmitDefaultValue = false)] public string IconKey { get; set; }
        [DataMember(EmitDefaultValue = false)] public string CustomIconPath { get; set; }
    }

    [DataContract]
    internal sealed class SavedIpProfile
    {
        [DataMember] public string Id { get; set; }
        [DataMember] public string Name { get; set; }
        [DataMember] public string AdapterId { get; set; }
        [DataMember] public string AdapterName { get; set; }
        [DataMember] public string IPAddress { get; set; }
        [DataMember] public string SubnetMask { get; set; }
        [DataMember] public string Gateway { get; set; }
        [DataMember] public string PrimaryDns { get; set; }
        [DataMember] public string SecondaryDns { get; set; }
    }
}

namespace LanControlSetup
{
    internal sealed class UserSetupSettings
    {
        public string Username { get; set; }
        public string UsernameSourceHint { get; set; }
        public string Password { get; set; }
        public bool AllowRemote { get; set; }
        public bool AutoHide { get; set; }
        public string AppPath { get; set; }
        public string BatPath { get; set; }
        public string LogFolder { get; set; }
        public string DistributionFolder { get; set; }
        public bool LoadedFromExistingSettings { get; set; }
    }

    internal static class SetupSettingsStore
    {
        public static UserSetupSettings BuildInitialSettings(string setupExecutablePath)
        {
            var userPaths = InstallDefaults.ResolveDesktopUserPaths();
            bool fromFeiq;
            var defaultUsername = InstallDefaults.ResolveUsername(userPaths.RoamingAppDataDir, out fromFeiq);

            // 检查安装包同级目录下是否存在外部 install.json 自定义模板
            InstallTemplateOptions externalTemplate = null;
            try
            {
                var setupDir = Path.GetDirectoryName(setupExecutablePath);
                if (!string.IsNullOrWhiteSpace(setupDir))
                {
                    var candidateJson = Path.Combine(setupDir, "install.json");
                    if (File.Exists(candidateJson))
                        externalTemplate = InstallDefaults.ReadTemplateOrDefault(candidateJson);
                }
            }
            catch
            {
            }

            // 如果本机已有旧版或已安装的 settings.json，优先读取既有设置供确认/修改（避免升级时冲掉已配好的路径）
            var existing = TryReadExistingSettings(userPaths);
            if (existing != null)
            {
                var hasCustomName = !string.IsNullOrWhiteSpace(existing.Username);
                return new UserSetupSettings
                {
                    Username = hasCustomName ? existing.Username.Trim() : defaultUsername,
                    UsernameSourceHint = hasCustomName ? "已读取本机现有配置" : (fromFeiq ? "默认读取自飞秋昵称" : "未检测到飞秋，默认使用计算机名"),
                    Password = string.IsNullOrWhiteSpace(existing.Password) ? InstallDefaults.DefaultPassword : existing.Password.Trim(),
                    AllowRemote = existing.AllowRemote,
                    AutoHide = existing.AutoHide,
                    AppPath = existing.AppPath ?? "",
                    BatPath = existing.BatPath ?? "",
                    LogFolder = string.IsNullOrWhiteSpace(existing.LogFolder) ? userPaths.DefaultLogFolder : existing.LogFolder.Trim(),
                    DistributionFolder = string.IsNullOrWhiteSpace(existing.DistributionFolder) ? userPaths.DefaultDistributionFolder : existing.DistributionFolder.Trim(),
                    LoadedFromExistingSettings = true
                };
            }

            var initialName = !string.IsNullOrWhiteSpace(externalTemplate?.Username)
                ? externalTemplate.Username.Trim()
                : defaultUsername;
            var sourceHint = !string.IsNullOrWhiteSpace(externalTemplate?.Username)
                ? "默认读取自外部 install.json"
                : (fromFeiq ? "已自动读取飞秋昵称" : "未检测到飞秋，已默认使用计算机名");

            return new UserSetupSettings
            {
                Username = initialName,
                UsernameSourceHint = sourceHint,
                Password = !string.IsNullOrWhiteSpace(externalTemplate?.Password)
                    ? externalTemplate.Password.Trim()
                    : InstallDefaults.DefaultPassword,
                AllowRemote = externalTemplate != null ? externalTemplate.AllowRemote : InstallDefaults.DefaultAllowRemote,
                AutoHide = externalTemplate != null ? externalTemplate.AutoHide : InstallDefaults.DefaultAutoHide,
                AppPath = externalTemplate?.AppPath?.Trim() ?? "",
                BatPath = externalTemplate?.BatPath?.Trim() ?? "",
                LogFolder = !string.IsNullOrWhiteSpace(externalTemplate?.LogFolder)
                    ? externalTemplate.LogFolder.Trim()
                    : userPaths.DefaultLogFolder,
                DistributionFolder = !string.IsNullOrWhiteSpace(externalTemplate?.DistributionFolder)
                    ? externalTemplate.DistributionFolder.Trim()
                    : userPaths.DefaultDistributionFolder,
                LoadedFromExistingSettings = false
            };
        }

        public static void ApplyAndSave(UserSetupSettings configured, string targetInstallDir, bool overwriteExistingOnSilent = true)
        {
            if (configured == null) return;

            var userPaths = InstallDefaults.ResolveDesktopUserPaths();
            var existing = TryReadExistingSettings(userPaths);

            // 静默升级模式下若不强制覆盖且已有 settings.json，则保留既有用户配置不变
            if (existing != null && !overwriteExistingOnSilent)
                return;

            var record = existing ?? new Settings
            {
                DeviceId = Guid.NewGuid().ToString("N"),
                Devices = new List<SavedDevice>(),
                IpProfiles = new List<SavedIpProfile>()
            };

            if (string.IsNullOrWhiteSpace(record.DeviceId))
                record.DeviceId = Guid.NewGuid().ToString("N");
            if (record.Devices == null)
                record.Devices = new List<SavedDevice>();
            if (record.IpProfiles == null)
                record.IpProfiles = new List<SavedIpProfile>();

            bool ignored;
            record.Username = string.IsNullOrWhiteSpace(configured.Username)
                ? InstallDefaults.ResolveUsername(userPaths.RoamingAppDataDir, out ignored)
                : configured.Username.Trim();
            record.Password = (configured.Password ?? "").Trim();
            record.AllowRemote = configured.AllowRemote;
            record.AutoHide = configured.AutoHide;
            record.AppPath = (configured.AppPath ?? "").Trim();
            record.BatPath = (configured.BatPath ?? "").Trim();
            record.LogFolder = string.IsNullOrWhiteSpace(configured.LogFolder)
                ? userPaths.DefaultLogFolder
                : configured.LogFolder.Trim();
            record.DistributionFolder = string.IsNullOrWhiteSpace(configured.DistributionFolder)
                ? userPaths.DefaultDistributionFolder
                : configured.DistributionFolder.Trim();

            try { Directory.CreateDirectory(record.LogFolder); } catch { }
            try { Directory.CreateDirectory(record.DistributionFolder); } catch { }

            SaveSettingsRecord(userPaths, record);

            // 同步更新安装目录下的 install.json 模板，确保本机其他账户登录或点击“一键安装配置”时同样使用本次设定的参数
            if (!string.IsNullOrWhiteSpace(targetInstallDir) && Directory.Exists(targetInstallDir))
            {
                try
                {
                    var template = new InstallTemplateOptions
                    {
                        AllowRemote = record.AllowRemote,
                        AutoHide = record.AutoHide,
                        Password = string.IsNullOrWhiteSpace(record.Password) ? InstallDefaults.DefaultPassword : record.Password,
                        AppPath = string.IsNullOrWhiteSpace(record.AppPath) ? null : record.AppPath,
                        BatPath = string.IsNullOrWhiteSpace(record.BatPath) ? null : record.BatPath
                    };
                    InstallDefaults.WriteTemplate(Path.Combine(targetInstallDir, "install.json"), template);
                }
                catch
                {
                }
            }
        }

        static Settings TryReadExistingSettings(UserPathsContext userPaths)
        {
            foreach (var candidate in new[] { userPaths.SettingsFilePath, userPaths.SettingsBackupPath })
            {
                try
                {
                    if (!File.Exists(candidate)) continue;
                    using (var stream = new FileStream(candidate, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        var parsed = (Settings)new DataContractJsonSerializer(typeof(Settings)).ReadObject(stream);
                        if (parsed != null)
                            return parsed;
                    }
                }
                catch
                {
                }
            }
            return null;
        }

        static void SaveSettingsRecord(UserPathsContext userPaths, Settings settings)
        {
            var folder = Path.GetDirectoryName(userPaths.SettingsFilePath);
            Directory.CreateDirectory(folder);

            var tempPath = Path.Combine(folder, "settings.setup." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    new DataContractJsonSerializer(typeof(Settings)).WriteObject(stream, settings);
                    stream.Flush(true);
                }

                if (File.Exists(userPaths.SettingsFilePath))
                    File.Replace(tempPath, userPaths.SettingsFilePath, userPaths.SettingsBackupPath, true);
                else
                    File.Move(tempPath, userPaths.SettingsFilePath);
            }
            finally
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            }
        }
    }
}
