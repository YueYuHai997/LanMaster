using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace LanControlWpf
{
    public partial class MainWindow
    {
        const int ChatPort = 45673;
        const int MaxChatHeaderBytes = 64 * 1024;
        const int MaxChatImageBytes = 16 * 1024 * 1024;

        TcpListener chatListener;
        readonly Dictionary<string, ChatWindow> openChatWindows = new Dictionary<string, ChatWindow>(StringComparer.OrdinalIgnoreCase);

        void StartChatListener(CancellationToken token)
        {
            try
            {
                chatListener = new TcpListener(IPAddress.Any, ChatPort);
                chatListener.Start();
                _ = AcceptChatConnectionsLoop(token);
            }
            catch (Exception ex)
            {
                Log("即时对话端口启动异常：" + ex.Message);
            }
        }

        void StopChatListener()
        {
            try { chatListener?.Stop(); } catch { }
            foreach (var win in openChatWindows.Values.ToList())
            {
                try { win.Close(); } catch { }
            }
            openChatWindows.Clear();
        }

        async Task AcceptChatConnectionsLoop(CancellationToken token)
        {
            while (!token.IsCancellationRequested && chatListener != null)
            {
                try
                {
                    var client = await chatListener.AcceptTcpClientAsync();
                    _ = HandleIncomingChatClientAsync(client);
                }
                catch
                {
                    if (token.IsCancellationRequested) return;
                }
            }
        }

        async Task HandleIncomingChatClientAsync(TcpClient client)
        {
            using (client)
            using (var stream = client.GetStream())
            {
                try
                {
                    var remoteIp = ((IPEndPoint)client.Client.RemoteEndPoint).Address.ToString();

                    int headerLen = await ReadInt32Async(stream);
                    if (headerLen <= 0 || headerLen > MaxChatHeaderBytes)
                        return;

                    var headerBytes = await ReadExactBytesAsync(stream, headerLen);
                    var headerObj = json.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(headerBytes));
                    if (headerObj == null || Convert.ToString(Get(headerObj, "magic")) != Magic)
                        return;

                    int imageLen = await ReadInt32Async(stream);
                    if (imageLen < 0 || imageLen > MaxChatImageBytes)
                        return;

                    byte[] imageBytes = imageLen > 0 ? await ReadExactBytesAsync(stream, imageLen) : null;

                    // 回复 1 字节投递成功确认
                    await stream.WriteAsync(new byte[] { 1 }, 0, 1);

                    var senderId = Convert.ToString(Get(headerObj, "sender_id")) ?? "";
                    var senderName = Convert.ToString(Get(headerObj, "sender_name")) ?? "";
                    var text = Convert.ToString(Get(headerObj, "text")) ?? "";
                    bool isPopup;
                    TryReadAnnouncementBool(headerObj, "is_popup", out isPopup);

                    await Dispatcher.InvokeAsync(() =>
                    {
                        DeliverIncomingChatToUi(senderId, senderName, remoteIp, text, imageBytes, isPopup);
                    }, DispatcherPriority.Send);
                }
                catch
                {
                }
            }
        }

        void DeliverIncomingChatToUi(string senderId, string senderName, string remoteIp, string text, byte[] imageBytes, bool isPopup)
        {
            if (exitRequested) return;

            DeviceInfo peer = null;
            if (!string.IsNullOrWhiteSpace(senderId))
                deviceMap.TryGetValue(senderId, out peer);
            if (peer == null)
                peer = deviceMap.Values.FirstOrDefault(x => string.Equals(x.IP, remoteIp, StringComparison.OrdinalIgnoreCase));

            if (peer == null)
            {
                peer = new DeviceInfo
                {
                    DeviceId = string.IsNullOrWhiteSpace(senderId) ? remoteIp : senderId,
                    Username = string.IsNullOrWhiteSpace(senderName) ? remoteIp : senderName,
                    IP = remoteIp,
                    IsOnline = true,
                    ColorHex = DeviceVisualCatalog.PickRandomColor(deviceMap.Values.Select(x => x.ColorHex))
                };
            }
            else if (!string.IsNullOrWhiteSpace(senderName))
            {
                peer.Username = senderName;
            }

            var chatWin = GetOrCreateChatWindow(peer);
            chatWin.AppendIncomingMessage(peer.Username, text, imageBytes, isPopup);
        }

        ChatWindow GetOrCreateChatWindow(DeviceInfo peer)
        {
            var key = !string.IsNullOrWhiteSpace(peer.DeviceId) ? peer.DeviceId : peer.IP;
            ChatWindow existing;
            if (openChatWindows.TryGetValue(key, out existing))
            {
                existing.UpdatePeerInfo(peer);
                return existing;
            }

            var created = new ChatWindow(key, peer, SendChatPacketAsync);
            created.Closed += delegate { openChatWindows.Remove(key); };
            openChatWindows[key] = created;
            return created;
        }

        internal void OpenChatForDevice(DeviceInfo peer)
        {
            if (peer == null) return;
            if (!peer.IsOnline)
            {
                MessageBox.Show("设备“" + peer.Username + "”当前处于离线状态，无法发起即时对话。",
                    "设备离线", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var win = GetOrCreateChatWindow(peer);
            win.ForcePresentOnScreen(isPopupAlert: false);
        }

        void OpenDeviceChat_Click(object sender, RoutedEventArgs e)
        {
            var el = sender as FrameworkElement;
            var item = (el?.Tag as DeviceInfo) ?? (el?.DataContext as DeviceInfo);
            if (item == null) return;
            e.Handled = true;
            OpenChatForDevice(item);
        }

        void CustomizeDeviceAppearance_Click(object sender, RoutedEventArgs e)
        {
            var item = (sender as FrameworkElement)?.Tag as DeviceInfo;
            if (item == null) return;

            var dlg = new DeviceAppearanceDialog(this, item);
            dlg.ShowDialog();
            if (!dlg.Saved) return;

            item.ColorHex = dlg.ResultColorHex;
            item.IconKey = dlg.ResultIconKey;
            item.CustomIconPath = dlg.ResultCustomIconPath;

            SaveSettingsFile();
            DeviceGrid.Items.Refresh();
            DistributionDeviceList.Items.Refresh();
            BatchUpdateDeviceList.Items.Refresh();
        }

        DateTime lastCardDoubleClickUtc;

        void DeviceCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                var item = (sender as FrameworkElement)?.DataContext as DeviceInfo;
                if (item != null)
                {
                    lastCardDoubleClickUtc = DateTime.UtcNow;
                    if (item.IsOnline)
                    {
                        item.IsSelected = !item.IsSelected;
                        DeviceGrid.Items.Refresh();
                        DistributionDeviceList.Items.Refresh();
                        BatchUpdateDeviceList.Items.Refresh();
                        UpdateSelectionText();
                    }
                    e.Handled = true;
                    OpenChatForDevice(item);
                }
            }
        }

        void QuickChatIcon_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            var el = sender as FrameworkElement;
            var item = (el?.Tag as DeviceInfo) ?? (el?.DataContext as DeviceInfo);
            if (item != null)
                OpenChatForDevice(item);
        }

        void QuickChatIcon_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
        }

        async Task<(bool ok, string error)> SendChatPacketAsync(
            DeviceInfo target,
            string text,
            byte[] imageBytes,
            string imageExt,
            bool isPopupAlert)
        {
            if (target == null || string.IsNullOrWhiteSpace(target.IP))
                return (false, "目标设备地址无效");

            try
            {
                using (var client = new TcpClient())
                {
                    var connectTask = client.ConnectAsync(target.IP, ChatPort);
                    if (await Task.WhenAny(connectTask, Task.Delay(3500)) != connectTask)
                        return (false, "连接超时，请确认对方在线且网络畅通");

                    // 触发可能存在的 Socket 连接异常（如 ConnectionRefused）
                    await connectTask;

                    using (var stream = client.GetStream())
                    {
                        var headerJson = json.Serialize(new
                        {
                            magic = Magic,
                            sender_id = settings.DeviceId,
                            sender_name = settings.Username,
                            target_id = target.DeviceId,
                            text = text ?? "",
                            is_popup = isPopupAlert,
                            image_ext = imageExt ?? ""
                        });

                        var headerBytes = Encoding.UTF8.GetBytes(headerJson);
                        int imgLen = imageBytes == null ? 0 : imageBytes.Length;

                        await WriteInt32Async(stream, headerBytes.Length);
                        await stream.WriteAsync(headerBytes, 0, headerBytes.Length);
                        await WriteInt32Async(stream, imgLen);
                        if (imgLen > 0)
                        {
                            await stream.WriteAsync(imageBytes, 0, imgLen);
                        }
                        await stream.FlushAsync();

                        var ackBuf = new byte[1];
                        var readAck = stream.ReadAsync(ackBuf, 0, 1);
                        if (await Task.WhenAny(readAck, Task.Delay(5000)) != readAck || await readAck != 1 || ackBuf[0] != 1)
                            return (false, "对方未确认接收消息");
                    }
                }

                return (true, null);
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused)
            {
                return (false, "对方客户端版本较旧尚未支持对话，请先通过“功能模块 → 批量软件更新”将其升级至最新版");
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        }

        static async Task WriteInt32Async(NetworkStream stream, int value)
        {
            var bytes = new byte[4]
            {
                (byte)(value & 0xFF),
                (byte)((value >> 8) & 0xFF),
                (byte)((value >> 16) & 0xFF),
                (byte)((value >> 24) & 0xFF)
            };
            await stream.WriteAsync(bytes, 0, 4);
        }

        static async Task<int> ReadInt32Async(NetworkStream stream)
        {
            var bytes = await ReadExactBytesAsync(stream, 4);
            return bytes[0] | (bytes[1] << 8) | (bytes[2] << 16) | (bytes[3] << 24);
        }

        static async Task<byte[]> ReadExactBytesAsync(NetworkStream stream, int count)
        {
            var buffer = new byte[count];
            int offset = 0;
            while (offset < count)
            {
                int n = await stream.ReadAsync(buffer, offset, count - offset);
                if (n <= 0)
                    throw new EndOfStreamException("连接在读取完成前已断开");
                offset += n;
            }
            return buffer;
        }
    }
}
