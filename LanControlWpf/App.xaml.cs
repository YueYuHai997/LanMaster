using LanControlShared;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace LanControlWpf
{
    public partial class App : Application
    {
        const string GlobalMutexName = @"Global\LanControlTool.SingleInstance.Mutex";
        const string LocalMutexName = @"Local\LanControlTool.SingleInstance.Mutex";
        const string GlobalActivateEventName = @"Global\LanControlTool.SingleInstance.Activate";
        const string LocalActivateEventName = @"Local\LanControlTool.SingleInstance.Activate";
        const string LegacyActivationEventPrefix = @"Local\LanControlTool.ShowMainWindow.";
        const uint AsfwAny = 0xFFFFFFFF;
        const int SwRestore = 9;
        static readonly IntPtr HwndBroadcast = new IntPtr(0xFFFF);

        internal static readonly uint ShowWindowMessage = RegisterWindowMessage("LanControlTool.SingleInstance.ShowWindow");

        Mutex instanceMutex;
        bool ownsMutex;
        EventWaitHandle globalActivationEvent;
        EventWaitHandle localActivationEvent;
        RegisteredWaitHandle globalActivationWait;
        RegisteredWaitHandle localActivationWait;

        protected override void OnStartup(StartupEventArgs e)
        {
            if (RedirectOrBlockUninstalledCopy(e.Args))
            {
                Shutdown(0);
                return;
            }

            if (!TryAcquireSingleInstance())
            {
                SignalExistingInstance();
                Shutdown(0);
                return;
            }

            base.OnStartup(e);
            var window = new MainWindow();
            MainWindow = window;
            StartActivationListeners(window);
            window.Show();
        }

        static bool RedirectOrBlockUninstalledCopy(string[] args)
        {
            if (Debugger.IsAttached)
                return false;

            if (args != null && args.Any(a =>
                    string.Equals(a, "--portable", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(a, "/portable", StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            string installDir, installedExePath, installedVersion;
            if (!AppMetadata.TryGetInstalledInfo(out installDir, out installedExePath, out installedVersion))
                return false;

            string currentExePath;
            try
            {
                currentExePath = Process.GetCurrentProcess().MainModule.FileName;
            }
            catch
            {
                currentExePath = System.Reflection.Assembly.GetExecutingAssembly().Location;
            }

            if (AppMetadata.PathsEqual(currentExePath, installedExePath))
                return false;

            var isAutoStart = args != null && args.Any(a =>
                string.Equals(a, "--autostart", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(a, "/autostart", StringComparison.OrdinalIgnoreCase));

            var cmp = AppMetadata.CompareVersions(AppMetadata.Version, installedVersion);
            if (cmp <= 0)
            {
                if (!isAutoStart)
                {
                    System.Windows.MessageBox.Show(
                        "检测到本机已安装《" + AppMetadata.ProductName + "》v" + installedVersion + "：\n" +
                        installDir + "\n\n" +
                        "为避免本机同时存在多个不同版本，已为您自动切换并启动标准安装版程序；当前位置的旧版程序文件夹可直接删除。",
                        AppMetadata.ProductName + " - 多版本保护",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }

                try
                {
                    Process.Start(new ProcessStartInfo(installedExePath)
                    {
                        WorkingDirectory = installDir,
                        UseShellExecute = true
                    });
                }
                catch
                {
                }
                return true;
            }

            System.Windows.MessageBox.Show(
                "检测到本机已安装《" + AppMetadata.ProductName + "》v" + installedVersion + "（位于 " + installDir + "），\n" +
                "而当前运行的是未安装的独立文件（v" + AppMetadata.Version + "）。\n\n" +
                "请运行安装包 " + AppMetadata.SetupExeName + " 进行就地覆盖升级，避免产生多个不同版本。",
                AppMetadata.ProductName + " - 请使用安装包升级",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return true;
        }

        protected override void OnExit(ExitEventArgs e)
        {
            globalActivationWait?.Unregister(null);
            localActivationWait?.Unregister(null);
            globalActivationEvent?.Dispose();
            localActivationEvent?.Dispose();

            if (instanceMutex != null)
            {
                if (ownsMutex)
                {
                    try { instanceMutex.ReleaseMutex(); } catch { }
                }
                instanceMutex.Dispose();
            }

            base.OnExit(e);
        }

        bool TryAcquireSingleInstance()
        {
            MutexSecurity security = null;
            try
            {
                security = new MutexSecurity();
                security.AddAccessRule(new MutexAccessRule(
                    new SecurityIdentifier(WellKnownSidType.WorldSid, null),
                    MutexRights.FullControl,
                    AccessControlType.Allow));
            }
            catch { }

            try
            {
                instanceMutex = security != null
                    ? new Mutex(false, GlobalMutexName, out _, security)
                    : new Mutex(false, GlobalMutexName);
            }
            catch (UnauthorizedAccessException)
            {
                // 已存在更高权限（如管理员）创建的全局实例锁
                return false;
            }
            catch
            {
                try
                {
                    instanceMutex = security != null
                        ? new Mutex(false, LocalMutexName, out _, security)
                        : new Mutex(false, LocalMutexName);
                }
                catch (UnauthorizedAccessException)
                {
                    return false;
                }
            }

            try
            {
                ownsMutex = instanceMutex.WaitOne(0, false);
                if (!ownsMutex)
                    return false;
            }
            catch (AbandonedMutexException)
            {
                // 上一次实例异常退出遗留的互斥体，当前进程正常接管为主实例
                ownsMutex = true;
            }
            catch
            {
                return false;
            }

            // 兼容检测尚未包含全局 Mutex 的旧版已运行实例
            if (IsLegacyInstanceRunning())
            {
                try { instanceMutex.ReleaseMutex(); } catch { }
                ownsMutex = false;
                return false;
            }

            return true;
        }

        static bool IsLegacyInstanceRunning()
        {
            try
            {
                using (var identity = WindowsIdentity.GetCurrent())
                using (EventWaitHandle.OpenExisting(LegacyActivationEventPrefix + identity.User.Value, EventWaitHandleRights.Synchronize))
                {
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        void StartActivationListeners(MainWindow window)
        {
            Action callback = () => Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(window.ShowFromTray));

            globalActivationEvent = TryCreateActivationEvent(GlobalActivateEventName);
            if (globalActivationEvent != null)
            {
                globalActivationWait = ThreadPool.RegisterWaitForSingleObject(
                    globalActivationEvent,
                    (state, timedOut) => callback(),
                    null,
                    Timeout.Infinite,
                    false);
            }

            localActivationEvent = TryCreateActivationEvent(LocalActivateEventName);
            if (localActivationEvent != null)
            {
                localActivationWait = ThreadPool.RegisterWaitForSingleObject(
                    localActivationEvent,
                    (state, timedOut) => callback(),
                    null,
                    Timeout.Infinite,
                    false);
            }
        }

        static EventWaitHandle TryCreateActivationEvent(string name)
        {
            try
            {
                var security = new EventWaitHandleSecurity();
                security.AddAccessRule(new EventWaitHandleAccessRule(
                    new SecurityIdentifier(WellKnownSidType.WorldSid, null),
                    EventWaitHandleRights.FullControl,
                    AccessControlType.Allow));
                return new EventWaitHandle(false, EventResetMode.AutoReset, name, out _, security);
            }
            catch
            {
                try
                {
                    return new EventWaitHandle(false, EventResetMode.AutoReset, name);
                }
                catch
                {
                    return null;
                }
            }
        }

        static void SignalExistingInstance()
        {
            try { AllowSetForegroundWindow(AsfwAny); } catch { }

            try
            {
                using (var current = Process.GetCurrentProcess())
                {
                    foreach (var proc in Process.GetProcessesByName(current.ProcessName))
                    {
                        using (proc)
                        {
                            if (proc.Id == current.Id) continue;
                            try { AllowSetForegroundWindow((uint)proc.Id); } catch { }
                            try
                            {
                                var mainHandle = proc.MainWindowHandle;
                                if (mainHandle != IntPtr.Zero)
                                {
                                    if (IsIconic(mainHandle))
                                        ShowWindowAsync(mainHandle, SwRestore);
                                    SetForegroundWindow(mainHandle);
                                }
                            }
                            catch { }
                        }
                    }
                }
            }
            catch { }

            TrySetEvent(GlobalActivateEventName);
            TrySetEvent(LocalActivateEventName);

            try
            {
                using (var identity = WindowsIdentity.GetCurrent())
                    TrySetEvent(LegacyActivationEventPrefix + identity.User.Value);
            }
            catch { }

            if (ShowWindowMessage != 0)
            {
                try { PostMessage(HwndBroadcast, ShowWindowMessage, IntPtr.Zero, IntPtr.Zero); } catch { }
            }
        }

        static void TrySetEvent(string name)
        {
            try
            {
                using (var handle = EventWaitHandle.OpenExisting(name, EventWaitHandleRights.Modify | EventWaitHandleRights.Synchronize))
                {
                    handle.Set();
                }
            }
            catch { }
        }

        [DllImport("user32.dll")]
        static extern bool AllowSetForegroundWindow(uint processId);

        [DllImport("user32.dll")]
        static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern uint RegisterWindowMessage(string lpString);

        [DllImport("user32.dll")]
        static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    }
}
