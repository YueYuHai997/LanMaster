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
            [DataMember(IsRequired = true)]
            public bool AllowRemote { get; set; }

            [DataMember(IsRequired = true)]
            public bool AutoHide { get; set; }

            [DataMember(IsRequired = true)]
            public string Password { get; set; }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern uint GetPrivateProfileString(string section, string key, string defaultValue,
            StringBuilder result, int size, string path);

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
                    throw new InvalidDataException("install.json 格式无效，请填写 AllowRemote、AutoHide 和 Password。");
                }
            }

            if (options == null || options.Password == null)
                throw new InvalidDataException("install.json 中的 Password 必须是字符串。");

            options.Password = options.Password.Trim();
            if (options.AllowRemote && options.Password.Length == 0)
                throw new InvalidDataException("启用远程控制时，install.json 中的 Password 不能为空。");

            return options;
        }

        internal static string ResolveUsername(string applicationData)
        {
            try
            {
                var directory = Path.Combine(applicationData, "feiq");
                var iniPath = Path.Combine(directory, "feiq.ini");
                if (ReadFeiqIni(iniPath, "ReadCfgFromXml") != "0")
                {
                    var xmlPath = ReadFeiqIni(iniPath, "xmlFileSavePath");
                    xmlPath = Path.Combine(directory, string.IsNullOrWhiteSpace(xmlPath) ? "FeiqCfg.xml" : xmlPath);

                    var document = new XmlDocument();
                    using (var reader = XmlReader.Create(xmlPath))
                        document.Load(reader);

                    var nickname = document.SelectSingleNode("/FeiqConfig/NICKNAMESTR_STR")?.InnerText.Trim();
                    if (!string.IsNullOrWhiteSpace(nickname))
                        return nickname;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                                       ex is XmlException || ex is ArgumentException || ex is NotSupportedException)
            {
                System.Diagnostics.Debug.WriteLine("无法读取飞秋配置：" + ex.Message);
            }

            return Environment.UserName;
        }

        static string ReadFeiqIni(string path, string key)
        {
            var value = new StringBuilder(32768);
            GetPrivateProfileString("FeiQConfigInfo", key, "", value, value.Capacity, path);
            return value.ToString().Trim();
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
