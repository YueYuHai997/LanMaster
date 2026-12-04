using MaterialDesignThemes.Wpf;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace LanControlWpf
{
    internal sealed class DeviceAppearanceDialog : Window
    {
        readonly DeviceInfo device;
        string selectedColorHex;
        string selectedIconKey;
        string selectedCustomIconPath;

        readonly Border previewAvatarBorder;
        readonly PackIcon previewPackIcon;
        readonly Image previewCustomImage;
        readonly TextBlock customIconStatusText;
        readonly Dictionary<string, Border> colorSwatchBorders = new Dictionary<string, Border>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, Border> presetTileBorders = new Dictionary<string, Border>(StringComparer.OrdinalIgnoreCase);

        public bool Saved { get; private set; }
        public string ResultColorHex => selectedColorHex;
        public string ResultIconKey => selectedIconKey;
        public string ResultCustomIconPath => selectedCustomIconPath;

        public DeviceAppearanceDialog(Window owner, DeviceInfo targetDevice)
        {
            device = targetDevice;
            selectedColorHex = string.IsNullOrWhiteSpace(targetDevice.ColorHex)
                ? DeviceVisualCatalog.PickRandomColor()
                : targetDevice.ColorHex;
            selectedIconKey = string.IsNullOrWhiteSpace(targetDevice.IconKey)
                ? "MonitorMultiple"
                : targetDevice.IconKey;
            selectedCustomIconPath = targetDevice.CustomIconPath;

            if (owner != null && owner.IsVisible)
            {
                Owner = owner;
                WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            else
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }

            Title = "自定义设备图标与颜色";
            Width = 560;
            SizeToContent = SizeToContent.Height;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            FontFamily = new FontFamily("Microsoft YaHei UI");
            SnapsToDevicePixels = true;

            var cardRoot = new Border
            {
                Margin = new Thickness(18),
                Background = Brushes.White,
                BorderBrush = BrushFrom("#D9DEE8"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Effect = new DropShadowEffect { BlurRadius = 28, ShadowDepth = 6, Opacity = 0.22, Color = ColorFrom("#1E293B") }
            };

            var mainStack = new StackPanel();
            cardRoot.Child = mainStack;

            // 1. 顶部标题栏（支持拖动）
            var header = new Border
            {
                Background = BrushFrom("#F8FAFC"),
                BorderBrush = BrushFrom("#E2E8F0"),
                BorderThickness = new Thickness(0, 0, 0, 1),
                CornerRadius = new CornerRadius(14, 14, 0, 0),
                Padding = new Thickness(22, 14, 14, 14),
                Cursor = Cursors.SizeAll
            };
            header.MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };

            var headerGrid = new Grid();
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            titleStack.Children.Add(new TextBlock
            {
                Text = "设置设备图标与配色",
                FontSize = 17.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushFrom("#1E293B")
            });
            titleStack.Children.Add(new TextBlock
            {
                Text = targetDevice.Username + " (" + targetDevice.IP + ")",
                FontSize = 12.5,
                Foreground = BrushFrom("#64748B"),
                Margin = new Thickness(0, 2, 0, 0)
            });
            headerGrid.Children.Add(titleStack);

            var closeBtn = new Button
            {
                Width = 36,
                Height = 36,
                Content = new PackIcon { Kind = PackIconKind.Close, Width = 20, Height = 20 },
                Foreground = BrushFrom("#64748B"),
                Cursor = Cursors.Hand
            };
            closeBtn.SetResourceReference(StyleProperty, "MaterialDesignIconButton");
            closeBtn.Click += delegate { Close(); };
            Grid.SetColumn(closeBtn, 1);
            headerGrid.Children.Add(closeBtn);
            header.Child = headerGrid;
            mainStack.Children.Add(header);

            // 2. 主体内容
            var body = new StackPanel { Margin = new Thickness(22, 16, 22, 18) };
            mainStack.Children.Add(body);

            // 2A. 实时预览条
            var previewBar = new Border
            {
                Background = BrushFrom("#F8FAFC"),
                BorderBrush = BrushFrom("#E2E8F0"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(14, 11, 14, 11),
                Margin = new Thickness(0, 0, 0, 14)
            };
            var previewGrid = new Grid();
            previewGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            previewGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            previewGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            previewAvatarBorder = new Border
            {
                Width = 50,
                Height = 50,
                CornerRadius = new CornerRadius(13),
                Margin = new Thickness(0, 0, 14, 0)
            };
            var avatarHost = new Grid();
            previewPackIcon = new PackIcon
            {
                Width = 30,
                Height = 30,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            previewCustomImage = new Image
            {
                Width = 32,
                Height = 32,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(previewCustomImage, BitmapScalingMode.HighQuality);
            avatarHost.Children.Add(previewPackIcon);
            avatarHost.Children.Add(previewCustomImage);
            previewAvatarBorder.Child = avatarHost;
            previewGrid.Children.Add(previewAvatarBorder);

            var previewTextStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            previewTextStack.Children.Add(new TextBlock
            {
                Text = targetDevice.Username,
                FontSize = 15.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushFrom("#1E293B")
            });
            customIconStatusText = new TextBlock
            {
                FontSize = 12,
                Foreground = BrushFrom("#64748B"),
                Margin = new Thickness(0, 3, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            previewTextStack.Children.Add(customIconStatusText);
            Grid.SetColumn(previewTextStack, 1);
            previewGrid.Children.Add(previewTextStack);

            var randomColorBtn = new Button
            {
                Content = "随机换色",
                Padding = new Thickness(12, 5, 12, 5),
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center
            };
            randomColorBtn.SetResourceReference(StyleProperty, "MaterialDesignOutlinedButton");
            randomColorBtn.Click += delegate
            {
                selectedColorHex = DeviceVisualCatalog.PickNextRandomColor(selectedColorHex);
                RefreshPreviewAndSelection();
            };
            Grid.SetColumn(randomColorBtn, 2);
            previewGrid.Children.Add(randomColorBtn);

            previewBar.Child = previewGrid;
            body.Children.Add(previewBar);

            // 2B. 颜色选择
            body.Children.Add(new TextBlock
            {
                Text = "卡片主题颜色",
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushFrom("#334155"),
                Margin = new Thickness(0, 0, 0, 8)
            });

            var colorWrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 14) };
            foreach (var hex in DeviceVisualCatalog.ColorPalette)
            {
                var currentHex = hex;
                var swatchOuter = new Border
                {
                    Width = 32,
                    Height = 32,
                    CornerRadius = new CornerRadius(16),
                    Margin = new Thickness(0, 0, 8, 8),
                    Background = DeviceVisualCatalog.CreateAccentBrush(currentHex),
                    BorderThickness = new Thickness(2.5),
                    BorderBrush = Brushes.Transparent,
                    Cursor = Cursors.Hand,
                    Child = new TextBlock
                    {
                        Text = "✓",
                        Foreground = Brushes.White,
                        FontWeight = FontWeights.Bold,
                        FontSize = 14,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        Visibility = Visibility.Collapsed
                    }
                };
                swatchOuter.MouseLeftButtonUp += delegate
                {
                    selectedColorHex = currentHex;
                    RefreshPreviewAndSelection();
                };
                colorSwatchBorders[currentHex] = swatchOuter;
                colorWrap.Children.Add(swatchOuter);
            }
            body.Children.Add(colorWrap);

            // 2C. 内置图标与自定义 .ico 导入
            var iconHeaderGrid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            iconHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            iconHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            iconHeaderGrid.Children.Add(new TextBlock
            {
                Text = "设备图标（可选内置图标或导入本地 .ico 文件）",
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushFrom("#334155"),
                VerticalAlignment = VerticalAlignment.Center
            });

            var importIcoBtn = new Button
            {
                Content = "导入本地 .ico 图标…",
                Padding = new Thickness(12, 4, 12, 4),
                FontSize = 12.5,
                Cursor = Cursors.Hand
            };
            importIcoBtn.SetResourceReference(StyleProperty, "MaterialDesignOutlinedButton");
            importIcoBtn.Click += ImportCustomIco_Click;
            Grid.SetColumn(importIcoBtn, 1);
            iconHeaderGrid.Children.Add(importIcoBtn);
            body.Children.Add(iconHeaderGrid);

            var presetWrap = new WrapPanel();
            foreach (var preset in DeviceVisualCatalog.PresetIcons)
            {
                var p = preset;
                var tile = new Border
                {
                    Width = 80,
                    Height = 64,
                    CornerRadius = new CornerRadius(8),
                    BorderThickness = new Thickness(1.5),
                    BorderBrush = BrushFrom("#E2E8F0"),
                    Background = BrushFrom("#FAFBFD"),
                    Margin = new Thickness(0, 0, 7, 7),
                    Padding = new Thickness(4, 6, 4, 5),
                    Cursor = Cursors.Hand
                };
                var tileStack = new StackPanel
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                tileStack.Children.Add(new PackIcon
                {
                    Kind = p.Kind,
                    Width = 24,
                    Height = 24,
                    Foreground = BrushFrom("#334155"),
                    HorizontalAlignment = HorizontalAlignment.Center
                });
                tileStack.Children.Add(new TextBlock
                {
                    Text = p.Label,
                    FontSize = 11,
                    Foreground = BrushFrom("#475569"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 4, 0, 0)
                });
                tile.Child = tileStack;
                tile.MouseLeftButtonUp += delegate
                {
                    selectedIconKey = p.Key;
                    selectedCustomIconPath = null;
                    RefreshPreviewAndSelection();
                };
                presetTileBorders[p.Key] = tile;
                presetWrap.Children.Add(tile);
            }
            body.Children.Add(presetWrap);

            // 3. 底部按钮栏
            var footer = new Border
            {
                Background = BrushFrom("#F8FAFC"),
                BorderBrush = BrushFrom("#E2E8F0"),
                BorderThickness = new Thickness(0, 1, 0, 0),
                CornerRadius = new CornerRadius(0, 0, 14, 14),
                Padding = new Thickness(20, 12, 20, 13)
            };
            var footerActions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            var cancelBtn = new Button
            {
                Content = "取消",
                MinWidth = 88,
                Margin = new Thickness(0, 0, 8, 0),
                IsCancel = true
            };
            cancelBtn.SetResourceReference(StyleProperty, "MaterialDesignOutlinedButton");
            cancelBtn.Click += delegate { Close(); };

            var saveBtn = new Button
            {
                Content = "保存应用",
                MinWidth = 104,
                IsDefault = true
            };
            saveBtn.SetResourceReference(StyleProperty, "MaterialDesignRaisedButton");
            saveBtn.Click += delegate
            {
                Saved = true;
                Close();
            };

            footerActions.Children.Add(cancelBtn);
            footerActions.Children.Add(saveBtn);
            footer.Child = footerActions;
            mainStack.Children.Add(footer);

            Content = cardRoot;
            RefreshPreviewAndSelection();
        }

        void ImportCustomIco_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "选择设备自定义 .ico 图标文件（或程序/图片）",
                Filter = "图标文件 (*.ico)|*.ico|图片或程序图标 (*.png;*.jpg;*.bmp;*.exe)|*.png;*.jpg;*.bmp;*.exe|所有文件 (*.*)|*.*"
            };
            if (dlg.ShowDialog(this) != true)
                return;

            try
            {
                var importedPath = DeviceVisualCatalog.ImportCustomIconFile(device.DeviceId, dlg.FileName);
                var testImg = DeviceVisualCatalog.LoadCustomIconImage(importedPath);
                if (testImg == null)
                {
                    try { File.Delete(importedPath); } catch { }
                    MessageBox.Show("无法解析该图标文件，请选择有效的 .ico 或常见图片文件。", "图标读取失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                selectedCustomIconPath = importedPath;
                RefreshPreviewAndSelection();
            }
            catch (Exception ex)
            {
                MessageBox.Show("导入图标失败：" + ex.Message, "导入失败", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        void RefreshPreviewAndSelection()
        {
            var accent = DeviceVisualCatalog.CreateAccentBrush(selectedColorHex);
            previewAvatarBorder.Background = DeviceVisualCatalog.CreateTintBrush(selectedColorHex, 38);

            var customImg = !string.IsNullOrWhiteSpace(selectedCustomIconPath)
                ? DeviceVisualCatalog.LoadCustomIconImage(selectedCustomIconPath)
                : null;

            if (customImg != null)
            {
                previewCustomImage.Source = customImg;
                previewCustomImage.Visibility = Visibility.Visible;
                previewPackIcon.Visibility = Visibility.Collapsed;
                customIconStatusText.Text = "当前使用自定义图标：" + Path.GetFileName(selectedCustomIconPath);
            }
            else
            {
                previewPackIcon.Kind = DeviceVisualCatalog.ResolvePackIconKind(selectedIconKey);
                previewPackIcon.Foreground = accent;
                previewPackIcon.Visibility = Visibility.Visible;
                previewCustomImage.Visibility = Visibility.Collapsed;
                customIconStatusText.Text = "当前使用预设图标 · 主题色 " + selectedColorHex;
            }

            foreach (var kv in colorSwatchBorders)
            {
                bool active = string.Equals(kv.Key, selectedColorHex, StringComparison.OrdinalIgnoreCase);
                kv.Value.BorderBrush = active ? BrushFrom("#1E293B") : Brushes.Transparent;
                var check = kv.Value.Child as TextBlock;
                if (check != null)
                    check.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            }

            foreach (var kv in presetTileBorders)
            {
                bool active = customImg == null && string.Equals(kv.Key, selectedIconKey, StringComparison.OrdinalIgnoreCase);
                kv.Value.BorderBrush = active ? accent : BrushFrom("#E2E8F0");
                kv.Value.Background = active ? DeviceVisualCatalog.CreateTintBrush(selectedColorHex, 24) : BrushFrom("#FAFBFD");
            }
        }

        static SolidColorBrush BrushFrom(string value) { return new SolidColorBrush(ColorFrom(value)); }
        static Color ColorFrom(string value) { return (Color)ColorConverter.ConvertFromString(value); }
    }
}
