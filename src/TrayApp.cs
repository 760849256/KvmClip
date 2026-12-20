using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace KvmClip
{
    public sealed class TrayAppContext : ApplicationContext
    {
        private const int WM_HOTKEY = 0x0312;
        private const uint MOD_ALT = 0x0001;
        private const uint MOD_CONTROL = 0x0002;
        private const uint MOD_NOREPEAT = 0x4000;

        private const int HOTKEY_PULL = 1;
        private const int HOTKEY_PUSH = 2;
        private const int HOTKEY_PAUSE = 3;

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern int RegisterWindowMessage(string lpString);

        private readonly HotkeyWindow _uiWindow;
        private readonly ClipboardService _clipboard;
        private readonly KvmWatcher _kvmWatcher;
        private readonly SyncEngine _engine;
        private readonly NotifyIcon _notifyIcon;
        private readonly ContextMenuStrip _menu;
        private readonly Timer _statusTimer;
        private readonly Timer _envChangeTimer;
        private string _pendingEnvReason;

        private ToolStripMenuItem _statusItem;
        private ToolStripMenuItem _pullPendingItem;
        private ToolStripMenuItem _historyRootItem;
        private ToolStripMenuItem _pauseItem;
        private ToolStripMenuItem _modeAllItem;
        private ToolStripMenuItem _modeHybridItem;
        private ToolStripMenuItem _modeKvmOnlyItem;
        private ToolStripMenuItem _autoStartItem;

        private Icon _iconOnline;
        private Icon _iconOffline;
        private Icon _iconPaused;
        private Icon _iconBusy;
        private bool _disposed;

        private MainForm _mainForm;

        public TrayAppContext(AppConfig config, string configPath, bool showMainWindowOnStart, bool isFirstRun, string startupWarning)
        {
            _uiWindow = new HotkeyWindow(OnHotKeyPressed, OnTaskbarCreated);
            _clipboard = new ClipboardService(_uiWindow);
            _kvmWatcher = new KvmWatcher();
            _engine = new SyncEngine(config, configPath, _clipboard, _kvmWatcher);

            _iconOnline = Theme.CreateBadgeIcon(Theme.Success, true);
            _iconOffline = Theme.CreateBadgeIcon(Theme.Offline, true);
            _iconPaused = Theme.CreateBadgeIcon(Theme.Warning, true);
            _iconBusy = Theme.CreateBadgeIcon(Theme.Info, true);

            _menu = BuildMenu();
            _notifyIcon = new NotifyIcon
            {
                Icon = _iconOffline,
                Text = "KvmClip — 初始化中…",
                ContextMenuStrip = _menu,
                Visible = true
            };
            _notifyIcon.DoubleClick += (s, e) => OpenMainWindow(0);
            _notifyIcon.BalloonTipClicked += OnBalloonClicked;

            _engine.StateChanged += () => SafeUiUpdate(RefreshUi);
            _engine.NotifyUser += (title, body, isWarn) => SafeUiUpdate(() =>
            {
                try
                {
                    _notifyIcon.ShowBalloonTip(
                        isWarn ? 4500 : 2800,
                        title,
                        Truncate(body, 220),
                        isWarn ? ToolTipIcon.Warning : ToolTipIcon.Info);
                }
                catch { }
            });

            RegisterHotKeys();
            _engine.Start();

            _statusTimer = new Timer();
            _statusTimer.Interval = 4000;
            _statusTimer.Tick += (s, e) => RefreshUi();
            _statusTimer.Start();

            _envChangeTimer = new Timer();
            _envChangeTimer.Interval = 1800;
            _envChangeTimer.Tick += (s, e) =>
            {
                _envChangeTimer.Stop();
                string reason = _pendingEnvReason ?? "网络环境变更";
                _pendingEnvReason = null;
                _engine.OnEnvironmentChanged(reason);
            };

            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;

            RefreshUi();

            if (showMainWindowOnStart)
            {
                int initialTab = isFirstRun ? 1 : 0;
                _uiWindow.BeginInvoke(new Action(() => OpenMainWindow(initialTab)));
            }
            if (!string.IsNullOrEmpty(startupWarning))
            {
                _uiWindow.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        _notifyIcon.ShowBalloonTip(6000, "KvmClip 配置提醒", Truncate(startupWarning, 220), ToolTipIcon.Warning);
                    }
                    catch { }
                }));
            }
        }

        private void OnTaskbarCreated()
        {
            SafeUiUpdate(() =>
            {
                try
                {
                    _notifyIcon.Visible = false;
                    _notifyIcon.Visible = true;
                    Logger.Info("检测到资源管理器任务栏重建 (TaskbarCreated)，已重新挂载托盘图标。");
                }
                catch { }
            });
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Resume)
            {
                ScheduleEnvRecovery("系统睡眠唤醒", 2000);
            }
        }

        private void OnNetworkAddressChanged(object sender, EventArgs e)
        {
            ScheduleEnvRecovery("网络地址变更", 1800);
        }

        private void ScheduleEnvRecovery(string reason, int delayMs)
        {
            SafeUiUpdate(() =>
            {
                if (_disposed) return;
                _pendingEnvReason = reason;
                _envChangeTimer.Stop();
                _envChangeTimer.Interval = delayMs;
                _envChangeTimer.Start();
            });
        }

        private ContextMenuStrip BuildMenu()
        {
            ContextMenuStrip menu = new ContextMenuStrip
            {
                Renderer = new ModernMenuRenderer(),
                Font = Theme.FontBody,
                ShowImageMargin = false,
                Padding = new Padding(4, 6, 4, 6)
            };

            _statusItem = new ToolStripMenuItem("KvmClip · 正在等待对端上线…")
            {
                Enabled = false,
                Font = Theme.FontBodyBold,
                Padding = new Padding(4, 4, 8, 4)
            };
            menu.Items.Add(_statusItem);

            _pullPendingItem = new ToolStripMenuItem("拉取待接收大文件…")
            {
                Visible = false,
                Font = Theme.FontBodyBold,
                Padding = new Padding(4, 4, 8, 4)
            };
            _pullPendingItem.Click += (s, e) =>
            {
                PendingOffer offer = _engine.PendingOffer;
                if (offer != null) _engine.PullOfferAsync(offer);
            };
            menu.Items.Add(_pullPendingItem);

            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem openPanel = new ToolStripMenuItem("打开主界面");
            openPanel.Font = Theme.FontBodyBold;
            openPanel.Click += (s, e) => OpenMainWindow(0);
            menu.Items.Add(openPanel);

            ToolStripMenuItem pullNow = new ToolStripMenuItem("立即拉取对方剪贴板   Ctrl+Alt+V");
            pullNow.Click += (s, e) => _engine.PullPendingOrLatestAsync(true);
            menu.Items.Add(pullNow);

            ToolStripMenuItem pushNow = new ToolStripMenuItem("立即推送当前剪贴板   Ctrl+Alt+C");
            pushNow.Click += (s, e) => _engine.ForcePushCurrentAsync();
            menu.Items.Add(pushNow);

            _historyRootItem = new ToolStripMenuItem("最近接收历史");
            _historyRootItem.DropDown.Renderer = new ModernMenuRenderer();
            _historyRootItem.DropDown.Font = Theme.FontBody;
            ((ToolStripDropDownMenu)_historyRootItem.DropDown).ShowImageMargin = false;
            _historyRootItem.DropDownItems.Add(new ToolStripMenuItem("暂无历史记录") { Enabled = false });
            _historyRootItem.DropDownOpening += OnHistoryMenuOpening;
            menu.Items.Add(_historyRootItem);

            _pauseItem = new ToolStripMenuItem("暂停同步   Ctrl+Alt+P");
            _pauseItem.Click += (s, e) => _engine.TogglePaused();
            menu.Items.Add(_pauseItem);

            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem modeRoot = new ToolStripMenuItem("同步模式");
            modeRoot.DropDown.Renderer = new ModernMenuRenderer();
            modeRoot.DropDown.Font = Theme.FontBody;
            ((ToolStripDropDownMenu)modeRoot.DropDown).ShowImageMargin = false;
            _modeAllItem = new ToolStripMenuItem("全自动（文本/截图/小文件实时同步）");
            _modeAllItem.Click += (s, e) => _engine.SetSyncMode(SyncMode.RealtimeAll);
            _modeHybridItem = new ToolStripMenuItem("混合模式（文本截图实时 + 文件按 KVM 切换）");
            _modeHybridItem.Click += (s, e) => _engine.SetSyncMode(SyncMode.RealtimeSmall_KvmPullFiles);
            _modeKvmOnlyItem = new ToolStripMenuItem("纯 KVM 切换模式（切机时才拉取）");
            _modeKvmOnlyItem.Click += (s, e) => _engine.SetSyncMode(SyncMode.KvmOnly);
            modeRoot.DropDownItems.Add(_modeAllItem);
            modeRoot.DropDownItems.Add(_modeHybridItem);
            modeRoot.DropDownItems.Add(_modeKvmOnlyItem);
            menu.Items.Add(modeRoot);

            ToolStripMenuItem settingsItem = new ToolStripMenuItem("同步设置与配对…");
            settingsItem.Click += (s, e) => OpenMainWindow(1);
            menu.Items.Add(settingsItem);

            ToolStripMenuItem learnItem = new ToolStripMenuItem("KVM 硬件联动…");
            learnItem.Click += (s, e) => OpenMainWindow(2);
            menu.Items.Add(learnItem);

            ToolStripMenuItem diagItem = new ToolStripMenuItem("后台常驻与诊断…");
            diagItem.Click += (s, e) => OpenMainWindow(4);
            menu.Items.Add(diagItem);

            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem openCache = new ToolStripMenuItem("打开接收缓存目录");
            openCache.Click += (s, e) => OpenFolder(_engine.Cache.RootDir);
            menu.Items.Add(openCache);

            _autoStartItem = new ToolStripMenuItem("开机静默自启");
            _autoStartItem.Click += (s, e) =>
            {
                bool next = !AutoStartHelper.IsEnabled();
                if (next && !SystemInstaller.IsRunningFromFixedDir(Application.ExecutablePath))
                {
                    OpenMainWindow(4);
                    return;
                }
                try
                {
                    AutoStartHelper.SetEnabled(next, Application.ExecutablePath, true);
                    _autoStartItem.Checked = next;
                }
                catch (Exception ex)
                {
                    MessageBox.Show("设置开机自启失败: " + ex.Message, "KvmClip", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            };
            menu.Items.Add(_autoStartItem);

            ToolStripMenuItem exitItem = new ToolStripMenuItem("退出 KvmClip");
            exitItem.Click += (s, e) => ExitThread();
            menu.Items.Add(exitItem);

            foreach (ToolStripItem item in menu.Items)
            {
                if (item is ToolStripMenuItem)
                    item.Padding = new Padding(6, 4, 12, 4);
            }

            return menu;
        }

        private void RegisterHotKeys()
        {
            TryReg(HOTKEY_PULL, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.V, "Ctrl+Alt+V");
            TryReg(HOTKEY_PUSH, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.C, "Ctrl+Alt+C");
            TryReg(HOTKEY_PAUSE, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.P, "Ctrl+Alt+P");
        }

        private void TryReg(int id, uint mod, uint vk, string label)
        {
            if (RegisterHotKey(_uiWindow.Handle, id, mod, vk))
                Logger.Info("已注册全局热键: " + label);
            else
                Logger.Warn("热键注册失败（可能被其他程序占用）: " + label);
        }

        private void OnHotKeyPressed(int id)
        {
            if (id == HOTKEY_PULL)
                _engine.PullPendingOrLatestAsync(true);
            else if (id == HOTKEY_PUSH)
                _engine.ForcePushCurrentAsync();
            else if (id == HOTKEY_PAUSE)
                _engine.TogglePaused();
        }

        private void OnBalloonClicked(object sender, EventArgs e)
        {
            PendingOffer offer = _engine.PendingOffer;
            if (offer != null)
            {
                _engine.PullOfferAsync(offer);
                return;
            }
            string lastDir = _engine.LastBatchDirectory;
            if (!string.IsNullOrEmpty(lastDir) && Directory.Exists(lastDir))
            {
                OpenFolder(lastDir);
            }
        }

        private void RefreshUi()
        {
            if (_disposed) return;
            PeerInfo peer = _engine.ActivePeer;
            bool online = peer != null && peer.IsOnline;
            bool paused = _engine.Paused;
            bool busy = _engine.IsTransferring;

            if (paused)
                _notifyIcon.Icon = _iconPaused;
            else if (busy)
                _notifyIcon.Icon = _iconBusy;
            else if (online)
                _notifyIcon.Icon = _iconOnline;
            else
                _notifyIcon.Icon = _iconOffline;

            string statusText;
            if (paused)
                statusText = "KvmClip · 已暂停同步";
            else if (online)
            {
                string rtt = peer.LastRttMs > 0 ? string.Format(" ({0:0.0}ms)", peer.LastRttMs) : "";
                statusText = string.Format("KvmClip · 已连接 {0}{1}", peer.DeviceName, rtt);
            }
            else
                statusText = "KvmClip · 等待对端上线（端口 " + _engine.Config.TcpPort + "）";

            _statusItem.Text = statusText;
            _notifyIcon.Text = Truncate(statusText, 63);

            PendingOffer offer = _engine.PendingOffer;
            if (offer != null)
            {
                _pullPendingItem.Visible = true;
                _pullPendingItem.Text = "立即拉取大文件: " + Truncate(offer.Summary, 40);
            }
            else
            {
                _pullPendingItem.Visible = false;
            }

            _pauseItem.Checked = paused;
            SyncMode mode = _engine.Config.GetSyncMode();
            _modeAllItem.Checked = (mode == SyncMode.RealtimeAll);
            _modeHybridItem.Checked = (mode == SyncMode.RealtimeSmall_KvmPullFiles);
            _modeKvmOnlyItem.Checked = (mode == SyncMode.KvmOnly);
            _autoStartItem.Checked = AutoStartHelper.IsEnabled();
        }

        private void OnHistoryMenuOpening(object sender, EventArgs e)
        {
            _historyRootItem.DropDownItems.Clear();
            List<ClipboardHistoryItem> items = _engine.GetHistory();
            if (items == null || items.Count == 0)
            {
                _historyRootItem.DropDownItems.Add(new ToolStripMenuItem("暂无历史记录") { Enabled = false });
                return;
            }
            foreach (ClipboardHistoryItem item in items)
            {
                ClipboardHistoryItem captured = item;
                string label = string.Format("[{0:HH:mm:ss}] {1}", captured.TimestampLocal, Truncate(captured.Summary, 46));
                ToolStripMenuItem mi = new ToolStripMenuItem(label) { Padding = new Padding(6, 4, 12, 4) };
                mi.Enabled = !captured.InlineTrimmed;
                if (captured.InlineTrimmed)
                    mi.Text += " (大图未保留)";
                mi.Click += (s, ev) => _engine.RestoreHistoryItem(captured);
                _historyRootItem.DropDownItems.Add(mi);
            }
        }

        private void OpenMainWindow(int tabIndex)
        {
            if (_mainForm == null || _mainForm.IsDisposed)
            {
                _mainForm = new MainForm(_engine, RelaunchInstalledAndExit, !_engine.Config.FirstRunCompleted);
            }
            _mainForm.ShowTab(tabIndex);
        }

        private void RelaunchInstalledAndExit()
        {
            try
            {
                SystemInstaller.RelaunchInstalled(AppConfig.GetDefaultInstallExePath(), true);
            }
            catch (Exception ex)
            {
                MessageBox.Show("重启常驻版失败，请手动启动固定目录程序: " + ex.Message, "KvmClip", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            ExitThread();
        }

        private static void OpenFolder(string path)
        {
            try
            {
                if (!Directory.Exists(path))
                    Directory.CreateDirectory(path);
                Process.Start("explorer.exe", "\"" + path + "\"");
            }
            catch { }
        }

        private void SafeUiUpdate(Action action)
        {
            if (_disposed) return;
            try
            {
                if (_uiWindow.InvokeRequired)
                    _uiWindow.BeginInvoke(action);
                else
                    action();
            }
            catch { }
        }

        private static string Truncate(string s, int maxLen)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Length <= maxLen ? s : s.Substring(0, maxLen - 1) + "…";
        }

        protected override void ExitThreadCore()
        {
            if (!_disposed)
            {
                _disposed = true;
                try { SystemEvents.PowerModeChanged -= OnPowerModeChanged; } catch { }
                try { NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged; } catch { }
                _statusTimer.Stop();
                _statusTimer.Dispose();
                _envChangeTimer.Stop();
                _envChangeTimer.Dispose();
                try { UnregisterHotKey(_uiWindow.Handle, HOTKEY_PULL); } catch { }
                try { UnregisterHotKey(_uiWindow.Handle, HOTKEY_PUSH); } catch { }
                try { UnregisterHotKey(_uiWindow.Handle, HOTKEY_PAUSE); } catch { }
                if (_mainForm != null && !_mainForm.IsDisposed)
                {
                    _mainForm.AllowRealClose();
                    _mainForm.Close();
                    _mainForm.Dispose();
                }
                _engine.Dispose();
                _kvmWatcher.Dispose();
                _clipboard.Dispose();
                _notifyIcon.Visible = false;
                _notifyIcon.Dispose();
                _menu.Dispose();
                _iconOnline.Dispose();
                _iconOffline.Dispose();
                _iconPaused.Dispose();
                _iconBusy.Dispose();
                _uiWindow.Dispose();
            }
            base.ExitThreadCore();
        }

        private sealed class HotkeyWindow : Control
        {
            private readonly Action<int> _onHotKey;
            private readonly Action _onTaskbarCreated;
            private readonly int _taskbarCreatedMsg;

            public HotkeyWindow(Action<int> onHotKey, Action onTaskbarCreated)
            {
                _onHotKey = onHotKey;
                _onTaskbarCreated = onTaskbarCreated;
                _taskbarCreatedMsg = RegisterWindowMessage("TaskbarCreated");
                CreateHandle();
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WM_HOTKEY && _onHotKey != null)
                {
                    _onHotKey(m.WParam.ToInt32());
                }
                else if (_taskbarCreatedMsg != 0 && m.Msg == _taskbarCreatedMsg && _onTaskbarCreated != null)
                {
                    _onTaskbarCreated();
                }
                base.WndProc(ref m);
            }
        }
    }
}
