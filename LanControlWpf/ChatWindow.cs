using MaterialDesignThemes.Wpf;
using Microsoft.Win32;
using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Media;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace LanControlWpf
{
    internal sealed class ChatMessageItem
    {
        public bool IsSelf { get; set; }
        public bool IsSystemNotice { get; set; }
        public bool IsPopupAlert { get; set; }
        public string SenderName { get; set; }
        public string TimeText { get; set; }
        public string Text { get; set; }
        public ImageSource Image { get; set; }
        public byte[] RawImageBytes { get; set; }

        public bool HasText => !string.IsNullOrWhiteSpace(Text);
        public bool HasImage => Image != null;
    }

    internal sealed class ChatWindow : Window
    {
        const int SwShow = 5;
        const int SwRestore = 9;

        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr hWnd);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("user32.dll")] static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();

        readonly Func<DeviceInfo, string, byte[], string, bool, Task<(bool ok, string error)>> sendHandler;
        readonly ObservableCollection<ChatMessageItem> messages = new ObservableCollection<ChatMessageItem>();

        DeviceInfo targetDevice;
        byte[] stagedImageBytes;
        string stagedImageExt;
        bool isSending;
        bool pinnedByPopup;

        readonly Border rootCardBorder;
        readonly TextBlock peerTitleText;
        readonly TextBlock peerSubtitleText;
        readonly Border pinStatusBadge;
        readonly ScrollViewer messageScrollViewer;
        readonly StackPanel messagesHostPanel;
        readonly TextBlock emptySessionHint;
        readonly Border stagedAttachmentBar;
        readonly Image stagedPreviewThumb;
        readonly TextBlock stagedInfoText;
        readonly TextBox inputBox;
        readonly Button sendNormalBtn;
        readonly Button sendPopupBtn;

        public string PeerKey { get; private set; }

        public ChatWindow(
            string peerKey,
            DeviceInfo peer,
            Func<DeviceInfo, string, byte[], string, bool, Task<(bool ok, string error)>> onSendAsync)
        {
            PeerKey = peerKey;
            targetDevice = peer;
            sendHandler = onSendAsync;

            Title = "即时对话 - " + peer.Username;
            Width = 600;
            Height = 560;
            MinWidth = 460;
            MinHeight = 420;
            ShowInTaskbar = true;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = BrushFrom("#F4F6FA");
            FontFamily = new FontFamily("Microsoft YaHei UI");
            AllowDrop = true;
            SnapsToDevicePixels = true;

            PreviewDragOver += ChatWindow_PreviewDragOver;
            PreviewDrop += ChatWindow_PreviewDrop;
            PreviewKeyDown += ChatWindow_PreviewKeyDown;

            rootCardBorder = new Border
            {
                BorderThickness = new Thickness(0),
                BorderBrush = Brushes.Transparent,
                Background = BrushFrom("#F4F6FA")
            };

            var rootGrid = new Grid();
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            rootCardBorder.Child = rootGrid;

            // 1. 顶部对话栏
            var accentHex = string.IsNullOrWhiteSpace(peer.ColorHex) ? "#263B73" : peer.ColorHex;
            var header = new Border
            {
                Background = BrushFrom("#263B73"),
                Padding = new Thickness(18, 12, 16, 12)
            };
            var headerGrid = new Grid();
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var avatar = new Border
            {
                Width = 40,
                Height = 40,
                CornerRadius = new CornerRadius(11),
                Background = DeviceVisualCatalog.CreateAccentBrush(accentHex),
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            if (peer.HasCustomIcon)
            {
                var img = new Image { Source = peer.CustomIconImage, Width = 26, Height = 26, Stretch = Stretch.Uniform };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                avatar.Child = img;
            }
            else
            {
                avatar.Child = new PackIcon
                {
                    Kind = peer.PackIconKindValue,
                    Width = 23,
                    Height = 23,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
            }
            headerGrid.Children.Add(avatar);

            var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            peerTitleText = new TextBlock
            {
                Text = peer.Username,
                FontSize = 16.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White
            };
            peerSubtitleText = new TextBlock
            {
                Text = peer.IP + "  ·  无痕会话（关闭窗口后不保存任何历史记录）",
                FontSize = 11.5,
                Foreground = BrushFrom("#C7D2FE"),
                Margin = new Thickness(0, 2, 0, 0)
            };
            titleStack.Children.Add(peerTitleText);
            titleStack.Children.Add(peerSubtitleText);
            Grid.SetColumn(titleStack, 1);
            headerGrid.Children.Add(titleStack);

            pinStatusBadge = new Border
            {
                Background = BrushFrom("#F59E0B"),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(10, 5, 10, 5),
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand,
                Visibility = Visibility.Collapsed,
                ToolTip = "点击解除弹窗强制置顶",
                Child = new TextBlock
                {
                    Text = "⚡ 弹窗置顶中 · 点击解除",
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Brushes.White
                }
            };
            pinStatusBadge.MouseLeftButtonUp += delegate { ClearPinnedPopupState(); };
            Grid.SetColumn(pinStatusBadge, 2);
            headerGrid.Children.Add(pinStatusBadge);

            header.Child = headerGrid;
            rootGrid.Children.Add(header);

            // 2. 消息列表区（纯内存渲染，关闭即销毁）
            var messageAreaGrid = new Grid { Margin = new Thickness(14, 12, 14, 10) };
            emptySessionHint = new TextBlock
            {
                Text = "可直接输入文字、按 Ctrl+V 粘贴截图或拖入图片发送。\n点击“发送弹窗”可让对方屏幕强制置顶弹出并震动提醒。\n（本窗口关闭后对话内容立即销毁，不落盘保存）",
                FontSize = 12.5,
                LineHeight = 21,
                Foreground = BrushFrom("#94A3B8"),
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 420
            };
            messageAreaGrid.Children.Add(emptySessionHint);

            messagesHostPanel = new StackPanel();
            messageScrollViewer = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = messagesHostPanel
            };
            messageAreaGrid.Children.Add(messageScrollViewer);
            Grid.SetRow(messageAreaGrid, 1);
            rootGrid.Children.Add(messageAreaGrid);

            // 3. 底部输入与操作区
            var composerCard = new Border
            {
                Background = Brushes.White,
                BorderBrush = BrushFrom("#E2E8F0"),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(14, 10, 14, 12)
            };
            var composerStack = new StackPanel();
            composerCard.Child = composerStack;

            // 3A. 待发送图片预览条
            stagedAttachmentBar = new Border
            {
                Background = BrushFrom("#EEF2FF"),
                BorderBrush = BrushFrom("#C7D2FE"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(0, 0, 0, 8),
                Visibility = Visibility.Collapsed
            };
            var stagedGrid = new Grid();
            stagedGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            stagedGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            stagedGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            stagedPreviewThumb = new Image
            {
                Width = 42,
                Height = 32,
                Stretch = Stretch.UniformToFill,
                Margin = new Thickness(0, 0, 10, 0)
            };
            stagedGrid.Children.Add(stagedPreviewThumb);

            stagedInfoText = new TextBlock
            {
                FontSize = 12.5,
                Foreground = BrushFrom("#3F51B5"),
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(stagedInfoText, 1);
            stagedGrid.Children.Add(stagedInfoText);

            var removeStagedBtn = new Button
            {
                Content = "移除图片",
                Padding = new Thickness(8, 2, 8, 2),
                FontSize = 11.5,
                Cursor = Cursors.Hand
            };
            removeStagedBtn.SetResourceReference(StyleProperty, "MaterialDesignOutlinedButton");
            removeStagedBtn.Click += delegate { ClearStagedImage(); };
            Grid.SetColumn(removeStagedBtn, 2);
            stagedGrid.Children.Add(removeStagedBtn);

            stagedAttachmentBar.Child = stagedGrid;
            composerStack.Children.Add(stagedAttachmentBar);

            // 3B. 工具栏按钮（选择图片 + 粘贴截图提示）
            var toolRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var pickImgBtn = new Button
            {
                Padding = new Thickness(10, 4, 10, 4),
                Cursor = Cursors.Hand,
                ToolTip = "选择本地图片发送（也支持直接按 Ctrl+V 粘贴截图）"
            };
            pickImgBtn.SetResourceReference(StyleProperty, "MaterialDesignOutlinedButton");
            var pickImgContent = new StackPanel { Orientation = Orientation.Horizontal };
            pickImgContent.Children.Add(new PackIcon { Kind = PackIconKind.ImageOutline, Width = 17, Height = 17, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center });
            pickImgContent.Children.Add(new TextBlock { Text = "选择图片", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center });
            pickImgBtn.Content = pickImgContent;
            pickImgBtn.Click += PickImage_Click;
            toolRow.Children.Add(pickImgBtn);

            var pasteBtn = new Button
            {
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(8, 0, 0, 0),
                Cursor = Cursors.Hand,
                ToolTip = "将系统剪贴板中的截图添加至待发送"
            };
            pasteBtn.SetResourceReference(StyleProperty, "MaterialDesignOutlinedButton");
            var pasteContent = new StackPanel { Orientation = Orientation.Horizontal };
            pasteContent.Children.Add(new PackIcon { Kind = PackIconKind.ContentPaste, Width = 16, Height = 16, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center });
            pasteContent.Children.Add(new TextBlock { Text = "粘贴截图", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center });
            pasteBtn.Content = pasteContent;
            pasteBtn.Click += delegate
            {
                if (!TryStageClipboardImage())
                    MessageBox.Show("当前剪贴板中没有可用的截图或图片文件。", "粘贴图片", MessageBoxButton.OK, MessageBoxImage.Information);
            };
            toolRow.Children.Add(pasteBtn);

            var shortcutHint = new TextBlock
            {
                Text = "Enter 发送  ·  Shift+Enter 换行  ·  Ctrl+V 粘贴图片",
                FontSize = 11.5,
                Foreground = BrushFrom("#94A3B8"),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            toolRow.Children.Add(shortcutHint);
            composerStack.Children.Add(toolRow);

            // 3C. 文本输入框 + 操作按钮
            var inputGrid = new Grid();
            inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            inputBox = new TextBox
            {
                MinHeight = 64,
                MaxHeight = 110,
                Padding = new Thickness(10, 8, 10, 8),
                FontSize = 13.5,
                TextWrapping = TextWrapping.Wrap,
                AcceptsReturn = true,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Background = BrushFrom("#F8FAFC"),
                BorderBrush = BrushFrom("#CBD5E1"),
                BorderThickness = new Thickness(1)
            };
            inputBox.PreviewKeyDown += InputBox_PreviewKeyDown;
            inputGrid.Children.Add(inputBox);

            var btnStack = new StackPanel
            {
                Orientation = Orientation.Vertical,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(10, 0, 0, 0)
            };

            sendPopupBtn = new Button
            {
                Padding = new Thickness(14, 6, 14, 6),
                Margin = new Thickness(0, 0, 0, 6),
                Background = BrushFrom("#EA580C"),
                BorderBrush = BrushFrom("#EA580C"),
                Foreground = Brushes.White,
                Cursor = Cursors.Hand,
                ToolTip = "发送强弹窗提醒：接收方屏幕强制置顶弹出对话框并伴随震动提示音"
            };
            sendPopupBtn.SetResourceReference(StyleProperty, "MaterialDesignRaisedButton");
            sendPopupBtn.Background = BrushFrom("#EA580C");
            sendPopupBtn.BorderBrush = BrushFrom("#EA580C");
            var popupBtnContent = new StackPanel { Orientation = Orientation.Horizontal };
            popupBtnContent.Children.Add(new PackIcon { Kind = PackIconKind.BellRingOutline, Width = 16, Height = 16, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center });
            popupBtnContent.Children.Add(new TextBlock { Text = "发送弹窗", FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            sendPopupBtn.Content = popupBtnContent;
            sendPopupBtn.Click += async delegate { await TriggerSendAsync(isPopupAlert: true); };

            sendNormalBtn = new Button
            {
                Padding = new Thickness(18, 6, 18, 6),
                Cursor = Cursors.Hand,
                ToolTip = "发送消息并在接收方弹出显示对话框"
            };
            sendNormalBtn.SetResourceReference(StyleProperty, "MaterialDesignRaisedButton");
            var normalBtnContent = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            normalBtnContent.Children.Add(new PackIcon { Kind = PackIconKind.Send, Width = 16, Height = 16, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
            normalBtnContent.Children.Add(new TextBlock { Text = "发送", FontSize = 13.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            sendNormalBtn.Content = normalBtnContent;
            sendNormalBtn.Click += async delegate { await TriggerSendAsync(isPopupAlert: false); };

            btnStack.Children.Add(sendPopupBtn);
            btnStack.Children.Add(sendNormalBtn);
            Grid.SetColumn(btnStack, 1);
            inputGrid.Children.Add(btnStack);

            composerStack.Children.Add(inputGrid);
            Grid.SetRow(composerCard, 2);
            rootGrid.Children.Add(composerCard);

            Content = rootCardBorder;

            Loaded += delegate { inputBox.Focus(); };
            Closed += delegate
            {
                // 严格不保留历史记录：关闭窗口即清空所有内存消息与图片缓冲
                messages.Clear();
                messagesHostPanel.Children.Clear();
                stagedImageBytes = null;
            };
        }

        public void UpdatePeerInfo(DeviceInfo updated)
        {
            if (updated == null) return;
            targetDevice = updated;
            Title = "即时对话 - " + updated.Username;
            peerTitleText.Text = updated.Username;
            peerSubtitleText.Text = updated.IP + "  ·  无痕会话（关闭窗口后不保存任何历史记录）";
        }

        public void AppendIncomingMessage(string senderName, string text, byte[] imageBytes, bool isPopupAlert)
        {
            ImageSource decoded = DecodeImageFromBytes(imageBytes);
            var msg = new ChatMessageItem
            {
                IsSelf = false,
                IsPopupAlert = isPopupAlert,
                SenderName = senderName,
                TimeText = DateTime.Now.ToString("HH:mm:ss"),
                Text = text,
                Image = decoded,
                RawImageBytes = imageBytes
            };
            AddMessageBubble(msg);
            ForcePresentOnScreen(isPopupAlert);
        }

        public void ForcePresentOnScreen(bool isPopupAlert)
        {
            if (!IsVisible)
                Show();

            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;

            if (isPopupAlert)
            {
                // 居中展示强提醒对话框并保持置顶
                var workArea = SystemParameters.WorkArea;
                Left = Math.Max(workArea.Left + 20, workArea.Left + (workArea.Width - Width) / 2);
                Top = Math.Max(workArea.Top + 20, workArea.Top + (workArea.Height - Height) / 2);
                pinnedByPopup = true;
                Topmost = true;
                pinStatusBadge.Visibility = Visibility.Visible;
                rootCardBorder.BorderThickness = new Thickness(2.5);
                rootCardBorder.BorderBrush = BrushFrom("#F59E0B");
            }
            else if (!pinnedByPopup)
            {
                Topmost = true;
            }

            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                ShowWindow(hwnd, IsIconic(hwnd) ? SwRestore : SwShow);
                ForceForegroundWin32(hwnd);
            }

            Activate();
            inputBox.Focus();

            if (isPopupAlert)
            {
                try { SystemSounds.Exclamation.Play(); } catch { }
                PlayShakeAnimation();
            }
            else if (!pinnedByPopup)
            {
                // 普通消息强制弹出到最前显示后，短暂保持置顶确保不被遮挡，随后恢复常规窗口层级
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
                timer.Tick += delegate
                {
                    timer.Stop();
                    if (!pinnedByPopup)
                        Topmost = false;
                };
                timer.Start();
            }
        }

        void ClearPinnedPopupState()
        {
            pinnedByPopup = false;
            Topmost = false;
            pinStatusBadge.Visibility = Visibility.Collapsed;
            rootCardBorder.BorderThickness = new Thickness(0);
            rootCardBorder.BorderBrush = Brushes.Transparent;
        }

        async void PlayShakeAnimation()
        {
            var baseLeft = Left;
            int[] offsets = new[] { -12, 12, -10, 10, -6, 6, -3, 3, 0 };
            foreach (var dx in offsets)
            {
                Left = baseLeft + dx;
                await Task.Delay(32);
            }
            Left = baseLeft;
        }

        static void ForceForegroundWin32(IntPtr targetHwnd)
        {
            try
            {
                var fgHwnd = GetForegroundWindow();
                uint ignoredPid;
                uint fgThread = fgHwnd != IntPtr.Zero ? GetWindowThreadProcessId(fgHwnd, out ignoredPid) : 0;
                uint curThread = GetCurrentThreadId();
                bool attached = false;
                if (fgThread != 0 && fgThread != curThread)
                    attached = AttachThreadInput(curThread, fgThread, true);
                try
                {
                    BringWindowToTop(targetHwnd);
                    SetForegroundWindow(targetHwnd);
                }
                finally
                {
                    if (attached)
                        AttachThreadInput(curThread, fgThread, false);
                }
            }
            catch
            {
                try { SetForegroundWindow(targetHwnd); } catch { }
            }
        }

        void AddMessageBubble(ChatMessageItem item)
        {
            messages.Add(item);
            emptySessionHint.Visibility = Visibility.Collapsed;

            if (item.IsSystemNotice)
            {
                var sysBorder = new Border
                {
                    Background = BrushFrom("#FEF2F2"),
                    BorderBrush = BrushFrom("#FECACA"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(12, 6, 12, 6),
                    Margin = new Thickness(20, 4, 20, 8),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = item.Text,
                        FontSize = 12,
                        Foreground = BrushFrom("#B91C1C"),
                        TextWrapping = TextWrapping.Wrap,
                        TextAlignment = TextAlignment.Center
                    }
                };
                messagesHostPanel.Children.Add(sysBorder);
                messageScrollViewer.ScrollToBottom();
                return;
            }

            var wrapper = new StackPanel
            {
                HorizontalAlignment = item.IsSelf ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                Margin = new Thickness(item.IsSelf ? 64 : 4, 4, item.IsSelf ? 4 : 64, 10),
                MaxWidth = 430
            };

            var metaText = new TextBlock
            {
                Text = (item.IsSelf ? "我" : item.SenderName) + "  " + item.TimeText + (item.IsPopupAlert ? "  · ⚡ 弹窗提醒" : ""),
                FontSize = 11,
                Foreground = item.IsPopupAlert ? BrushFrom("#D97706") : BrushFrom("#64748B"),
                FontWeight = item.IsPopupAlert ? FontWeights.SemiBold : FontWeights.Normal,
                HorizontalAlignment = item.IsSelf ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                Margin = new Thickness(4, 0, 4, 3)
            };
            wrapper.Children.Add(metaText);

            var bubbleBg = item.IsPopupAlert
                ? (item.IsSelf ? BrushFrom("#EA580C") : BrushFrom("#FFF7ED"))
                : (item.IsSelf ? BrushFrom("#3F51B5") : Brushes.White);

            var bubbleBorderBrush = item.IsPopupAlert
                ? BrushFrom("#FB923C")
                : (item.IsSelf ? BrushFrom("#3F51B5") : BrushFrom("#E2E8F0"));

            var textFg = item.IsSelf ? Brushes.White : BrushFrom("#1E293B");

            var bubble = new Border
            {
                Background = bubbleBg,
                BorderBrush = bubbleBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = item.IsSelf ? new CornerRadius(12, 3, 12, 12) : new CornerRadius(3, 12, 12, 12),
                Padding = new Thickness(13, 9, 13, 9),
                Effect = new DropShadowEffect { BlurRadius = 8, ShadowDepth = 1, Opacity = 0.05, Color = ColorFrom("#0F172A") }
            };

            var contentStack = new StackPanel();
            if (item.HasImage)
            {
                var imgHost = new Border
                {
                    CornerRadius = new CornerRadius(7),
                    ClipToBounds = true,
                    Background = Brushes.White,
                    Cursor = Cursors.Hand,
                    Margin = new Thickness(0, 0, 0, item.HasText ? 7 : 0),
                    ToolTip = "点击查看高清大图"
                };
                var imgControl = new Image
                {
                    Source = item.Image,
                    MaxWidth = 280,
                    MaxHeight = 210,
                    Stretch = Stretch.Uniform
                };
                RenderOptions.SetBitmapScalingMode(imgControl, BitmapScalingMode.HighQuality);
                imgHost.Child = imgControl;
                var rawBytesCopy = item.RawImageBytes;
                var imgSourceCopy = item.Image;
                imgHost.MouseLeftButtonUp += delegate { ShowImageLightbox(imgSourceCopy, rawBytesCopy); };
                contentStack.Children.Add(imgHost);
            }

            if (item.HasText)
            {
                contentStack.Children.Add(new TextBox
                {
                    Text = item.Text,
                    IsReadOnly = true,
                    BorderThickness = new Thickness(0),
                    Background = Brushes.Transparent,
                    Foreground = textFg,
                    FontSize = 13.5,
                    TextWrapping = TextWrapping.Wrap,
                    Padding = new Thickness(0),
                    IsTabStop = false
                });
            }

            bubble.Child = contentStack;
            wrapper.Children.Add(bubble);
            messagesHostPanel.Children.Add(wrapper);
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => messageScrollViewer.ScrollToBottom()));
        }

        async Task TriggerSendAsync(bool isPopupAlert)
        {
            if (isSending) return;

            var text = (inputBox.Text ?? "").Trim();
            var imgBytes = stagedImageBytes;
            var imgExt = stagedImageExt;

            if (string.IsNullOrWhiteSpace(text) && (imgBytes == null || imgBytes.Length == 0))
            {
                if (isPopupAlert)
                {
                    text = "【弹窗呼叫】请查看消息！";
                }
                else
                {
                    inputBox.Focus();
                    return;
                }
            }

            isSending = true;
            sendNormalBtn.IsEnabled = false;
            sendPopupBtn.IsEnabled = false;
            try
            {
                var res = await sendHandler(targetDevice, text, imgBytes, imgExt, isPopupAlert);
                if (!res.ok)
                {
                    AddMessageBubble(new ChatMessageItem
                    {
                        IsSystemNotice = true,
                        Text = "发送失败：" + res.error
                    });
                    return;
                }

                AddMessageBubble(new ChatMessageItem
                {
                    IsSelf = true,
                    IsPopupAlert = isPopupAlert,
                    SenderName = "我",
                    TimeText = DateTime.Now.ToString("HH:mm:ss"),
                    Text = text,
                    Image = DecodeImageFromBytes(imgBytes),
                    RawImageBytes = imgBytes
                });

                inputBox.Clear();
                ClearStagedImage();
                inputBox.Focus();
            }
            finally
            {
                isSending = false;
                sendNormalBtn.IsEnabled = true;
                sendPopupBtn.IsEnabled = true;
            }
        }

        void InputBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
            {
                e.Handled = true;
                _ = TriggerSendAsync(isPopupAlert: false);
                return;
            }

            if (e.Key == Key.V && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                if (TryStageClipboardImage())
                {
                    e.Handled = true;
                }
            }
        }

        void ChatWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (pinnedByPopup && e.Key == Key.Escape)
            {
                ClearPinnedPopupState();
                e.Handled = true;
            }
        }

        void PickImage_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "选择要发送的图片",
                Filter = "图片文件 (*.png;*.jpg;*.jpeg;*.bmp;*.gif)|*.png;*.jpg;*.jpeg;*.bmp;*.gif"
            };
            if (dlg.ShowDialog(this) == true)
            {
                TryStageImageFromFile(dlg.FileName);
            }
        }

        void ChatWindow_PreviewDragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files != null && files.Length == 1 && IsSupportedImageExtension(files[0]))
                {
                    e.Effects = DragDropEffects.Copy;
                    e.Handled = true;
                    return;
                }
            }
            e.Effects = DragDropEffects.None;
            e.Handled = true;
        }

        void ChatWindow_PreviewDrop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files != null && files.Length == 1 && IsSupportedImageExtension(files[0]))
            {
                e.Handled = true;
                TryStageImageFromFile(files[0]);
            }
        }

        bool TryStageClipboardImage()
        {
            try
            {
                if (Clipboard.ContainsImage())
                {
                    var bmpSource = Clipboard.GetImage();
                    if (bmpSource != null)
                    {
                        var encoded = EncodeBitmapForTransfer(bmpSource, out var ext);
                        SetStagedImage(encoded, ext, "剪贴板截图");
                        return true;
                    }
                }

                if (Clipboard.ContainsFileDropList())
                {
                    var dropList = Clipboard.GetFileDropList();
                    if (dropList != null && dropList.Count > 0 && IsSupportedImageExtension(dropList[0]))
                    {
                        return TryStageImageFromFile(dropList[0]);
                    }
                }
            }
            catch
            {
            }
            return false;
        }

        bool TryStageImageFromFile(string filePath)
        {
            try
            {
                if (!File.Exists(filePath)) return false;
                var raw = File.ReadAllBytes(filePath);
                using (var ms = new MemoryStream(raw))
                {
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.StreamSource = ms;
                    bitmap.EndInit();
                    bitmap.Freeze();

                    // 若原图超过 4MB 或尺寸过大，自动压缩优化以便局域网秒传；否则保留原图字节
                    byte[] payload;
                    string ext = (Path.GetExtension(filePath) ?? ".png").ToLowerInvariant();
                    if (raw.Length > 4 * 1024 * 1024 || bitmap.PixelWidth > 2560 || bitmap.PixelHeight > 2560)
                    {
                        payload = EncodeBitmapForTransfer(bitmap, out ext);
                    }
                    else
                    {
                        payload = raw;
                    }

                    SetStagedImage(payload, ext, Path.GetFileName(filePath));
                    return true;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("无法读取图片：" + ex.Message, "图片无效", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
        }

        void SetStagedImage(byte[] bytes, string ext, string label)
        {
            stagedImageBytes = bytes;
            stagedImageExt = ext;
            stagedPreviewThumb.Source = DecodeImageFromBytes(bytes);
            stagedInfoText.Text = "待发送图片：" + label + " (" + (bytes.Length / 1024.0).ToString("F0") + " KB)";
            stagedAttachmentBar.Visibility = Visibility.Visible;
            inputBox.Focus();
        }

        void ClearStagedImage()
        {
            stagedImageBytes = null;
            stagedImageExt = null;
            stagedPreviewThumb.Source = null;
            stagedAttachmentBar.Visibility = Visibility.Collapsed;
        }

        static byte[] EncodeBitmapForTransfer(BitmapSource source, out string extension)
        {
            BitmapSource target = source;
            int maxDim = 2560;
            if (source.PixelWidth > maxDim || source.PixelHeight > maxDim)
            {
                double scale = Math.Min((double)maxDim / source.PixelWidth, (double)maxDim / source.PixelHeight);
                target = new TransformedBitmap(source, new ScaleTransform(scale, scale));
            }

            // 修复部分剪贴板 DIB 透明通道为 0 导致全白/全透明的问题：统一转为 Bgr32 不透明白底渲染后编码 PNG
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, target.PixelWidth, target.PixelHeight));
                dc.DrawImage(target, new Rect(0, 0, target.PixelWidth, target.PixelHeight));
            }
            var rtb = new RenderTargetBitmap(target.PixelWidth, target.PixelHeight, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(visual);

            using (var pngMs = new MemoryStream())
            {
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(rtb));
                png.Save(pngMs);
                if (pngMs.Length <= 3 * 1024 * 1024)
                {
                    extension = ".png";
                    return pngMs.ToArray();
                }
            }

            using (var jpgMs = new MemoryStream())
            {
                var jpg = new JpegBitmapEncoder { QualityLevel = 86 };
                jpg.Frames.Add(BitmapFrame.Create(rtb));
                jpg.Save(jpgMs);
                extension = ".jpg";
                return jpgMs.ToArray();
            }
        }

        static ImageSource DecodeImageFromBytes(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return null;
            try
            {
                using (var ms = new MemoryStream(bytes))
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.StreamSource = ms;
                    bmp.EndInit();
                    bmp.Freeze();
                    return bmp;
                }
            }
            catch
            {
                return null;
            }
        }

        void ShowImageLightbox(ImageSource image, byte[] rawBytes)
        {
            if (image == null) return;
            var viewer = new Window
            {
                Title = "图片预览（关闭窗口即销毁内存缓存）",
                Width = Math.Min(SystemParameters.WorkArea.Width * 0.82, 980),
                Height = Math.Min(SystemParameters.WorkArea.Height * 0.82, 720),
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Background = BrushFrom("#0F172A"),
                FontFamily = new FontFamily("Microsoft YaHei UI")
            };

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var img = new Image
            {
                Source = image,
                Stretch = Stretch.Uniform,
                Margin = new Thickness(16)
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            grid.Children.Add(img);

            if (rawBytes != null && rawBytes.Length > 0)
            {
                var bar = new Border
                {
                    Background = BrushFrom("#1E293B"),
                    Padding = new Thickness(16, 10, 16, 10)
                };
                var saveBtn = new Button
                {
                    Content = "另存图片到电脑…",
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Cursor = Cursors.Hand
                };
                saveBtn.SetResourceReference(StyleProperty, "MaterialDesignRaisedButton");
                saveBtn.Click += delegate
                {
                    var sfd = new SaveFileDialog
                    {
                        Title = "保存接收的图片",
                        Filter = "PNG 图片 (*.png)|*.png|JPEG 图片 (*.jpg)|*.jpg|所有文件 (*.*)|*.*",
                        FileName = "图片_" + DateTime.Now.ToString("HHmmss") + ".png"
                    };
                    if (sfd.ShowDialog(viewer) == true)
                    {
                        File.WriteAllBytes(sfd.FileName, rawBytes);
                    }
                };
                bar.Child = saveBtn;
                Grid.SetRow(bar, 1);
                grid.Children.Add(bar);
            }

            viewer.Content = grid;
            viewer.Show();
        }

        static bool IsSupportedImageExtension(string path)
        {
            var ext = (Path.GetExtension(path) ?? "").ToLowerInvariant();
            return ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".bmp" || ext == ".gif";
        }

        static SolidColorBrush BrushFrom(string value) { return new SolidColorBrush(ColorFrom(value)); }
        static Color ColorFrom(string value) { return (Color)ColorConverter.ConvertFromString(value); }
    }
}
