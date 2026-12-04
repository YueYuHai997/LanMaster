using MaterialDesignThemes.Wpf;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.Serialization;
using System.Windows;
using System.Windows.Media;

namespace LanControlWpf
{
    [DataContract]
    public class Settings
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
    public class SavedDevice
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
    public class SavedIpProfile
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

        public string AddressSummary
        {
            get { return IPAddress + "  /  " + SubnetMask; }
        }

        public string NetworkSummary
        {
            get
            {
                var values = new List<string> { string.IsNullOrWhiteSpace(Gateway) ? "无网关" : "网关 " + Gateway };
                values.Add(string.IsNullOrWhiteSpace(PrimaryDns)
                    ? "DNS 保持当前"
                    : "DNS " + PrimaryDns + (string.IsNullOrWhiteSpace(SecondaryDns) ? "" : " / " + SecondaryDns));
                return string.Join(" · ", values);
            }
        }
    }

    public class NetworkAdapterOption
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public string DisplayName { get; set; }
        public string CurrentAddress { get; set; }
        public string SubnetMask { get; set; }
        public string Gateway { get; set; }
        public string PrimaryDns { get; set; }
        public string SecondaryDns { get; set; }

        public string CurrentSummary
        {
            get
            {
                return string.IsNullOrWhiteSpace(CurrentAddress)
                    ? "当前未配置 IPv4"
                    : CurrentAddress + "  /  " + SubnetMask + (string.IsNullOrWhiteSpace(Gateway) ? "" : "  ·  网关 " + Gateway);
            }
        }
    }

    public class DeviceInfo : INotifyPropertyChanged
    {
        string colorHex;
        string iconKey;
        string customIconPath;
        ImageSource customIconImage;
        SolidColorBrush accentBrush;
        SolidColorBrush avatarBackgroundBrush;
        SolidColorBrush cardTintBrush;
        SolidColorBrush cardBorderTintBrush;
        bool selected;

        public string DeviceId { get; set; }
        public string Username { get; set; }
        public string IP { get; set; }
        public string Mac { get; set; }
        public bool AllowRemote { get; set; }
        public bool HasApp { get; set; }
        public bool HasBat { get; set; }
        public DateTime LastSeen { get; set; }
        public bool IsOnline { get; set; }
        public string Version { get; set; }

        public string ColorHex
        {
            get { return colorHex; }
            set
            {
                colorHex = value;
                accentBrush = DeviceVisualCatalog.CreateAccentBrush(colorHex);
                avatarBackgroundBrush = DeviceVisualCatalog.CreateTintBrush(colorHex, 34);
                cardTintBrush = DeviceVisualCatalog.CreateTintBrush(colorHex, 14);
                cardBorderTintBrush = DeviceVisualCatalog.CreateTintBrush(colorHex, 85);
                Raise("ColorHex");
                Raise("AccentBrush");
                Raise("AvatarBackgroundBrush");
                Raise("CardTintBrush");
                Raise("CardBorderTintBrush");
            }
        }

        public string IconKey
        {
            get { return iconKey; }
            set
            {
                iconKey = value;
                Raise("IconKey");
                Raise("PackIconKindValue");
                Raise("HasCustomIcon");
                Raise("CustomIconVisibility");
                Raise("PresetIconVisibility");
            }
        }

        public string CustomIconPath
        {
            get { return customIconPath; }
            set
            {
                customIconPath = value;
                customIconImage = DeviceVisualCatalog.LoadCustomIconImage(customIconPath);
                Raise("CustomIconPath");
                Raise("CustomIconImage");
                Raise("HasCustomIcon");
                Raise("CustomIconVisibility");
                Raise("PresetIconVisibility");
            }
        }

        public SolidColorBrush AccentBrush
        {
            get { return accentBrush ?? (accentBrush = DeviceVisualCatalog.CreateAccentBrush(colorHex)); }
        }

        public SolidColorBrush AvatarBackgroundBrush
        {
            get { return avatarBackgroundBrush ?? (avatarBackgroundBrush = DeviceVisualCatalog.CreateTintBrush(colorHex, 34)); }
        }

        public SolidColorBrush CardTintBrush
        {
            get { return cardTintBrush ?? (cardTintBrush = DeviceVisualCatalog.CreateTintBrush(colorHex, 14)); }
        }

        public SolidColorBrush CardBorderTintBrush
        {
            get { return cardBorderTintBrush ?? (cardBorderTintBrush = DeviceVisualCatalog.CreateTintBrush(colorHex, 85)); }
        }

        public PackIconKind PackIconKindValue
        {
            get { return DeviceVisualCatalog.ResolvePackIconKind(iconKey); }
        }

        public ImageSource CustomIconImage
        {
            get { return customIconImage; }
        }

        public bool HasCustomIcon
        {
            get { return customIconImage != null; }
        }

        public Visibility CustomIconVisibility
        {
            get { return HasCustomIcon ? Visibility.Visible : Visibility.Collapsed; }
        }

        public Visibility PresetIconVisibility
        {
            get { return HasCustomIcon ? Visibility.Collapsed : Visibility.Visible; }
        }

        public bool IsSelected
        {
            get { return selected; }
            set { selected = value; Raise("IsSelected"); }
        }

        public string RemoteStatus { get { return AllowRemote ? "已开启控制" : "未开启控制"; } }
        public string AppStatus { get { return HasApp ? "已配置应用" : "未配置应用"; } }
        public string SeenText { get { return LastSeen == default(DateTime) ? "--" : LastSeen.ToString("yyyy-MM-dd HH:mm"); } }
        public string OnlineStatus { get { return IsOnline ? "在线" : "离线"; } }

        public string VersionBadgeText
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(Version))
                    return "v" + LanControlShared.AppMetadata.NormalizeVersionText(Version);
                return IsOnline ? "旧版" : "";
            }
        }

        public bool HasVersionMismatch
        {
            get
            {
                if (!IsOnline) return false;
                if (string.IsNullOrWhiteSpace(Version)) return true;
                return LanControlShared.AppMetadata.CompareVersions(Version, LanControlShared.AppMetadata.Version) != 0;
            }
        }

        public string VersionTooltip
        {
            get
            {
                if (string.IsNullOrWhiteSpace(Version))
                    return IsOnline ? "该设备运行的是未上报版本号的旧版程序，建议运行安装包升级" : "";
                return HasVersionMismatch
                    ? "设备版本 v" + LanControlShared.AppMetadata.NormalizeVersionText(Version) + " 与本机 v" + LanControlShared.AppMetadata.Version + " 不一致，建议统一升级"
                    : "设备版本 v" + LanControlShared.AppMetadata.NormalizeVersionText(Version) + "（与本机一致）";
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;
        public void Raise(string n) { PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n)); }
    }
}
