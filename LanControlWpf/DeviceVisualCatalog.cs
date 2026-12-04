using MaterialDesignThemes.Wpf;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Drawing = System.Drawing;

namespace LanControlWpf
{
    internal sealed class PresetIconOption
    {
        public string Key { get; set; }
        public string Label { get; set; }
        public PackIconKind Kind { get; set; }
    }

    internal static class DeviceVisualCatalog
    {
        static readonly object rngLock = new object();
        static readonly Random rng = new Random();

        public static readonly string[] ColorPalette = new[]
        {
            "#3F51B5", // 靛蓝
            "#0D9488", // 青绿
            "#E11D48", // 玫红
            "#D97706", // 琥珀
            "#7C3AED", // 紫罗兰
            "#0284C7", // 天蓝
            "#16A34A", // 翠绿
            "#EA580C", // 活力橙
            "#DB2777", // 洋红
            "#2563EB", // 皇家蓝
            "#4F46E5", // 深蓝紫
            "#059669", // 翡翠
            "#9333EA", // 亮紫
            "#DC2626"  // 绯红
        };

        public static readonly PresetIconOption[] PresetIcons = new[]
        {
            new PresetIconOption { Key = "MonitorMultiple", Label = "双屏终端", Kind = PackIconKind.MonitorMultiple },
            new PresetIconOption { Key = "DesktopClassic", Label = "台式主机", Kind = PackIconKind.DesktopClassic },
            new PresetIconOption { Key = "Laptop", Label = "笔记本", Kind = PackIconKind.Laptop },
            new PresetIconOption { Key = "Server", Label = "服务器", Kind = PackIconKind.Server },
            new PresetIconOption { Key = "PresentationPlay", Label = "主控/讲台", Kind = PackIconKind.PresentationPlay },
            new PresetIconOption { Key = "Projector", Label = "投影/大屏", Kind = PackIconKind.Projector },
            new PresetIconOption { Key = "ControllerClassic", Label = "体验/渲染机", Kind = PackIconKind.ControllerClassic },
            new PresetIconOption { Key = "Speaker", Label = "播控/音响", Kind = PackIconKind.Speaker },
            new PresetIconOption { Key = "VideoOutline", Label = "监控/采集", Kind = PackIconKind.VideoOutline },
            new PresetIconOption { Key = "TabletDashboard", Label = "触控一体机", Kind = PackIconKind.TabletDashboard },
            new PresetIconOption { Key = "Printer", Label = "办公终端", Kind = PackIconKind.Printer },
            new PresetIconOption { Key = "RouterWireless", Label = "网络节点", Kind = PackIconKind.RouterWireless }
        };

        public static string PickRandomColor(IEnumerable<string> existingColors = null)
        {
            var usage = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in ColorPalette)
                usage[c] = 0;

            if (existingColors != null)
            {
                foreach (var used in existingColors.Where(x => !string.IsNullOrWhiteSpace(x)))
                {
                    if (usage.ContainsKey(used))
                        usage[used]++;
                }
            }

            var minCount = usage.Values.Min();
            var leastUsed = usage.Where(kv => kv.Value == minCount).Select(kv => kv.Key).ToList();
            lock (rngLock)
            {
                return leastUsed[rng.Next(leastUsed.Count)];
            }
        }

        public static string PickNextRandomColor(string currentColor)
        {
            var candidates = ColorPalette
                .Where(c => !string.Equals(c, currentColor, StringComparison.OrdinalIgnoreCase))
                .ToList();
            lock (rngLock)
            {
                return candidates[rng.Next(candidates.Count)];
            }
        }

        public static PackIconKind ResolvePackIconKind(string iconKey)
        {
            if (!string.IsNullOrWhiteSpace(iconKey))
            {
                var preset = PresetIcons.FirstOrDefault(x => string.Equals(x.Key, iconKey, StringComparison.OrdinalIgnoreCase));
                if (preset != null)
                    return preset.Kind;

                PackIconKind parsed;
                if (Enum.TryParse(iconKey, true, out parsed))
                    return parsed;
            }
            return PackIconKind.MonitorMultiple;
        }

        public static SolidColorBrush CreateAccentBrush(string hex)
        {
            var color = ParseColorOrDefault(hex, Color.FromRgb(0x3F, 0x51, 0xB5));
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        public static SolidColorBrush CreateTintBrush(string hex, byte alpha)
        {
            var c = ParseColorOrDefault(hex, Color.FromRgb(0x3F, 0x51, 0xB5));
            var brush = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
            brush.Freeze();
            return brush;
        }

        static Color ParseColorOrDefault(string hex, Color fallback)
        {
            if (string.IsNullOrWhiteSpace(hex)) return fallback;
            try
            {
                return (Color)ColorConverter.ConvertFromString(hex.Trim());
            }
            catch
            {
                return fallback;
            }
        }

        public static string GetDeviceIconsDirectory()
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "LanControlTool", "DeviceIcons");
            Directory.CreateDirectory(dir);
            return dir;
        }

        public static string ImportCustomIconFile(string deviceId, string sourceFilePath)
        {
            if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
                throw new FileNotFoundException("找不到所选的图标文件。", sourceFilePath);

            var safeId = string.Concat((deviceId ?? "device").Where(ch => char.IsLetterOrDigit(ch) || ch == '_' || ch == '-'));
            if (string.IsNullOrWhiteSpace(safeId)) safeId = Guid.NewGuid().ToString("N");

            var iconsDir = GetDeviceIconsDirectory();
            var ext = (Path.GetExtension(sourceFilePath) ?? "").ToLowerInvariant();

            // 支持从 .exe 提取关联图标并保存为 PNG，或直接复制 .ico / .png / .jpg / .bmp
            if (ext == ".exe" || ext == ".dll")
            {
                using (var extracted = Drawing.Icon.ExtractAssociatedIcon(sourceFilePath))
                {
                    if (extracted == null)
                        throw new InvalidOperationException("无法从该程序提取图标。");
                    using (var bmp = extracted.ToBitmap())
                    {
                        var targetPng = Path.Combine(iconsDir, safeId + "_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".png");
                        bmp.Save(targetPng, Drawing.Imaging.ImageFormat.Png);
                        return targetPng;
                    }
                }
            }

            if (ext == ".ico")
            {
                // 对于多尺寸 .ico，提取最高清晰度帧或原样保存，确保在 WPF 中高分屏渲染清晰
                var targetIco = Path.Combine(iconsDir, safeId + "_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".ico");
                File.Copy(sourceFilePath, targetIco, true);
                return targetIco;
            }

            var targetImg = Path.Combine(iconsDir, safeId + "_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ext);
            File.Copy(sourceFilePath, targetImg, true);
            return targetImg;
        }

        public static ImageSource LoadCustomIconImage(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return null;

            try
            {
                var ext = (Path.GetExtension(path) ?? "").ToLowerInvariant();
                if (ext == ".ico")
                {
                    var bytes = File.ReadAllBytes(path);
                    using (var ms = new MemoryStream(bytes))
                    {
                        var decoder = new IconBitmapDecoder(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                        var bestFrame = decoder.Frames
                            .OrderByDescending(f => f.PixelWidth * f.PixelHeight)
                            .ThenByDescending(f => f.Thumbnail != null)
                            .FirstOrDefault();
                        if (bestFrame != null)
                        {
                            bestFrame.Freeze();
                            return bestFrame;
                        }
                    }
                }

                var rawBytes = File.ReadAllBytes(path);
                using (var stream = new MemoryStream(rawBytes))
                {
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.DecodePixelWidth = 96;
                    bitmap.StreamSource = stream;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    return bitmap;
                }
            }
            catch
            {
                try
                {
                    using (var ico = new Drawing.Icon(path, 64, 64))
                    using (var bmp = ico.ToBitmap())
                    using (var ms = new MemoryStream())
                    {
                        bmp.Save(ms, Drawing.Imaging.ImageFormat.Png);
                        ms.Position = 0;
                        var img = new BitmapImage();
                        img.BeginInit();
                        img.CacheOption = BitmapCacheOption.OnLoad;
                        img.StreamSource = ms;
                        img.EndInit();
                        img.Freeze();
                        return img;
                    }
                }
                catch
                {
                    return null;
                }
            }
        }
    }
}
