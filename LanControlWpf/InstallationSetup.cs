using LanControlShared;
using Microsoft.Win32;
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;

namespace LanControlWpf
{
    static class InstallationSetup
    {
        [DataContract]
        internal sealed class Options
        {
            [DataMember(IsRequired = false)]
            public bool AllowRemote { get; set; } = InstallDefaults.DefaultAllowRemote;

            [DataMember(IsRequired = false)]
            public bool AutoHide { get; set; } = InstallDefaults.DefaultAutoHide;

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

        internal static Options ReadOptions(string path)
        {
            Options options;
            using (var stream = File.OpenRead(path))
            {
                try
                {
                    options = (Options)new DataContractJsonSerializer(typeof(Options)).ReadObject(stream);
                }
                catch (SerializationException)
                {
                    throw new InvalidDataException("install.json 格式无效，请填写有效的 JSON 配置。");
                }
            }

            if (options == null)
                options = new Options();

            options.Password = string.IsNullOrWhiteSpace(options.Password)
                ? InstallDefaults.DefaultPassword
                : options.Password.Trim();

            return options;
        }

        internal static string ResolveUsername(string applicationData)
        {
            bool ignored;
            return InstallDefaults.ResolveUsername(applicationData, out ignored);
        }

        internal static bool IsMachineAutoRunConfigured(string executablePath)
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
                        if (!string.IsNullOrWhiteSpace(val) &&
                            val.IndexOf(executablePath, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            return true;
                        }
                    }
                }
                catch
                {
                }
            }
            return false;
        }

        internal static void RemoveStartupShortcutIfExists(string startupFolder)
        {
            try
            {
                var shortcutPath = Path.Combine(startupFolder, "LanControlTool.lnk");
                if (File.Exists(shortcutPath))
                    File.Delete(shortcutPath);
            }
            catch
            {
            }
        }

        internal static void CreateStartupShortcut(string startupFolder, string executablePath)
        {
            Directory.CreateDirectory(startupFolder);
            var shortcutPath = Path.Combine(startupFolder, "LanControlTool.lnk");
            var temporaryPath = Path.Combine(startupFolder, Guid.NewGuid().ToString("N") + ".lnk");
            object shell = null;
            object shortcut = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
                shortcut = ((dynamic)shell).CreateShortcut(temporaryPath);
                dynamic link = shortcut;
                link.TargetPath = executablePath;
                link.WorkingDirectory = Path.GetDirectoryName(executablePath);
                link.Description = "局域网控制工具";
                link.Save();

                if (File.Exists(shortcutPath))
                    File.Replace(temporaryPath, shortcutPath, null);
                else
                    File.Move(temporaryPath, shortcutPath);
            }
            finally
            {
                if (shortcut != null) Marshal.FinalReleaseComObject(shortcut);
                if (shell != null) Marshal.FinalReleaseComObject(shell);
                File.Delete(temporaryPath);
            }
        }
    }
}
