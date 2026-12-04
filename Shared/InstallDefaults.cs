using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Principal;
using System.Text;
using System.Xml;

namespace LanControlShared
{
    [DataContract]
    internal sealed class InstallTemplateOptions
    {
        [DataMember(IsRequired = false)]
        public bool AllowRemote { get; set; } = true;

        [DataMember(IsRequired = false)]
        public bool AutoHide { get; set; } = true;

        [DataMember(IsRequired = false)]
        public string Password { get; set; } = InstallDefaults.DefaultPassword;

        [DataMember(EmitDefaultValue = false)]
        public string Username { get; set; }

        [DataMember(EmitDefaultValue = false)]
        public string AppPath { get; set; }

        [DataMember(EmitDefaultValue = false)]
        public string BatPath { get; set; }

        [DataMember(EmitDefaultValue = false)]
        public string LogFolder { get; set; }

        [DataMember(EmitDefaultValue = false)]
        public string DistributionFolder { get; set; }
    }

    internal sealed class UserPathsContext
    {
        public string UserSid { get; set; }
        public string UserProfileDir { get; set; }
        public string RoamingAppDataDir { get; set; }
        public string DocumentsDir { get; set; }

        public string SettingsFilePath => Path.Combine(RoamingAppDataDir, AppMetadata.AppId, "settings.json");
        public string SettingsBackupPath => SettingsFilePath + ".bak";
        public string DefaultLogFolder => Path.Combine(RoamingAppDataDir, AppMetadata.AppId, "Logs");
        public string DefaultDistributionFolder => Path.Combine(DocumentsDir, AppMetadata.AppId, "Downloads");
    }

    internal static class InstallDefaults
    {
        public const string DefaultPassword = "Admin";
        public const bool DefaultAllowRemote = true;
        public const bool DefaultAutoHide = true;

        const uint ProcessQueryLimitedInformation = 0x1000;
        const uint TokenQuery = 0x0008;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern uint GetPrivateProfileString(string section, string key, string defaultValue,
            StringBuilder result, int size, string path);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CloseHandle(IntPtr hObject);

        public static string GetSafeMachineName()
        {
            try
            {
                var machine = Environment.MachineName?.Trim();
                if (!string.IsNullOrWhiteSpace(machine))
                    return machine;
            }
            catch
            {
            }
            return "Windows设备";
        }

        public static string ResolveUsername(string primaryRoamingAppData, out bool fromFeiq)
        {
            fromFeiq = false;
            var candidateAppDataDirs = new List<string>();
            if (!string.IsNullOrWhiteSpace(primaryRoamingAppData))
                candidateAppDataDirs.Add(primaryRoamingAppData);

            try
            {
                var currentAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                if (!string.IsNullOrWhiteSpace(currentAppData))
                    candidateAppDataDirs.Add(currentAppData);
            }
            catch
            {
            }

            try
            {
                var systemDrive = Environment.GetEnvironmentVariable("SystemDrive") ?? "C:";
                var usersRoot = Path.Combine(systemDrive + "\\", "Users");
                if (Directory.Exists(usersRoot))
                {
                    foreach (var userDir in Directory.GetDirectories(usersRoot))
                    {
                        var roaming = Path.Combine(userDir, @"AppData\Roaming");
                        if (Directory.Exists(roaming))
                            candidateAppDataDirs.Add(roaming);
                    }
                }
            }
            catch
            {
            }

            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var appData in candidateAppDataDirs)
            {
                if (string.IsNullOrWhiteSpace(appData) || !visited.Add(appData))
                    continue;

                var feiqNickname = TryReadFeiqNickname(appData);
                if (!string.IsNullOrWhiteSpace(feiqNickname))
                {
                    fromFeiq = true;
                    return feiqNickname;
                }
            }

            return GetSafeMachineName();
        }

        public static string TryReadFeiqNickname(string roamingAppData)
        {
            try
            {
                var directory = Path.Combine(roamingAppData, "feiq");
                if (!Directory.Exists(directory))
                    return null;

                var iniPath = Path.Combine(directory, "feiq.ini");
                var readFromXml = File.Exists(iniPath) ? ReadFeiqIni(iniPath, "ReadCfgFromXml") : "1";

                if (readFromXml != "0")
                {
                    var xmlRelative = File.Exists(iniPath) ? ReadFeiqIni(iniPath, "xmlFileSavePath") : "";
                    var xmlPath = Path.Combine(directory, string.IsNullOrWhiteSpace(xmlRelative) ? "FeiqCfg.xml" : xmlRelative);
                    if (File.Exists(xmlPath))
                    {
                        var document = new XmlDocument();
                        using (var reader = XmlReader.Create(xmlPath))
                            document.Load(reader);

                        var nickname = document.SelectSingleNode("/FeiqConfig/NICKNAMESTR_STR")?.InnerText?.Trim();
                        if (!string.IsNullOrWhiteSpace(nickname))
                            return nickname;
                    }
                }

                if (File.Exists(iniPath))
                {
                    var iniNick = ReadFeiqIni(iniPath, "NickNameStr");
                    if (!string.IsNullOrWhiteSpace(iniNick))
                        return iniNick;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                                       ex is XmlException || ex is ArgumentException || ex is NotSupportedException)
            {
                Debug.WriteLine("无法读取飞秋配置：" + ex.Message);
            }
            return null;
        }

        static string ReadFeiqIni(string path, string key)
        {
            var value = new StringBuilder(32768);
            GetPrivateProfileString("FeiQConfigInfo", key, "", value, value.Capacity, path);
            return value.ToString().Trim();
        }

        public static InstallTemplateOptions ReadTemplateOrDefault(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return new InstallTemplateOptions();

            using (var stream = File.OpenRead(path))
            {
                var parsed = (InstallTemplateOptions)new DataContractJsonSerializer(typeof(InstallTemplateOptions)).ReadObject(stream);
                if (parsed == null)
                    return new InstallTemplateOptions();

                parsed.Password = string.IsNullOrWhiteSpace(parsed.Password)
                    ? DefaultPassword
                    : parsed.Password.Trim();
                return parsed;
            }
        }

        public static void WriteTemplate(string path, InstallTemplateOptions template)
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);

            using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                new DataContractJsonSerializer(typeof(InstallTemplateOptions)).WriteObject(stream, template);
                stream.Flush(true);
            }
        }

        public static UserPathsContext ResolveDesktopUserPaths()
        {
            string sid, profileDir;
            if (TryGetExplorerShellUserProfile(out sid, out profileDir) && Directory.Exists(profileDir))
            {
                var roaming = Path.Combine(profileDir, @"AppData\Roaming");
                var docs = TryReadUserDocumentsFolder(sid, profileDir) ?? Path.Combine(profileDir, "Documents");
                return new UserPathsContext
                {
                    UserSid = sid,
                    UserProfileDir = profileDir,
                    RoamingAppDataDir = roaming,
                    DocumentsDir = docs
                };
            }

            return new UserPathsContext
            {
                UserProfileDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                RoamingAppDataDir = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                DocumentsDir = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
            };
        }

        static bool TryGetExplorerShellUserProfile(out string sid, out string profileDir)
        {
            sid = null;
            profileDir = null;
            try
            {
                foreach (var proc in Process.GetProcessesByName("explorer"))
                {
                    using (proc)
                    {
                        var hProc = OpenProcess(ProcessQueryLimitedInformation, false, proc.Id);
                        if (hProc == IntPtr.Zero) continue;
                        IntPtr hToken = IntPtr.Zero;
                        try
                        {
                            if (!OpenProcessToken(hProc, TokenQuery, out hToken) || hToken == IntPtr.Zero)
                                continue;
                            using (var identity = new WindowsIdentity(hToken))
                            {
                                var userSid = identity.User?.Value;
                                if (string.IsNullOrWhiteSpace(userSid)) continue;
                                var resolvedProfile = LookupProfileImagePath(userSid);
                                if (!string.IsNullOrWhiteSpace(resolvedProfile) && Directory.Exists(resolvedProfile))
                                {
                                    sid = userSid;
                                    profileDir = resolvedProfile;
                                    return true;
                                }
                            }
                        }
                        finally
                        {
                            if (hToken != IntPtr.Zero) CloseHandle(hToken);
                            CloseHandle(hProc);
                        }
                    }
                }
            }
            catch
            {
            }
            return false;
        }

        static string LookupProfileImagePath(string sid)
        {
            foreach (var view in Environment.Is64BitOperatingSystem
                         ? new[] { RegistryView.Registry64, RegistryView.Registry32 }
                         : new[] { RegistryView.Registry32 })
            {
                try
                {
                    using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    using (var key = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\" + sid, false))
                    {
                        var raw = Convert.ToString(key?.GetValue("ProfileImagePath"));
                        if (!string.IsNullOrWhiteSpace(raw))
                            return Environment.ExpandEnvironmentVariables(raw.Trim());
                    }
                }
                catch
                {
                }
            }
            return null;
        }

        static string TryReadUserDocumentsFolder(string sid, string profileDir)
        {
            if (string.IsNullOrWhiteSpace(sid)) return null;
            try
            {
                using (var hku = RegistryKey.OpenBaseKey(RegistryHive.Users,
                           Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Registry32))
                using (var key = hku.OpenSubKey(sid + @"\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders", false))
                {
                    var raw = Convert.ToString(key?.GetValue("Personal", null, RegistryValueOptions.DoNotExpandEnvironmentNames));
                    if (!string.IsNullOrWhiteSpace(raw))
                    {
                        var expanded = raw.Replace("%USERPROFILE%", profileDir);
                        expanded = Environment.ExpandEnvironmentVariables(expanded);
                        if (Path.IsPathRooted(expanded))
                            return expanded;
                    }
                }
            }
            catch
            {
            }
            return null;
        }
    }
}
