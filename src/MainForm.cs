using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace KvmClip
{
    public sealed class MainForm : Form
    {
        private readonly SyncEngine _engine;
        private readonly Action _onRequestRelaunchInstalled;
        private bool _allowClose;
        private int _activeTab;
        private bool _isLearningKvm;
        private InstallStatus _installStatus;

        // Sidebar
        private Panel _sidebar;
        private SidebarNavButton[] _navButtons;
        private StatusPill _sideStatusPill;

        // Pages
        private Panel _contentArea;
        private Panel[] _pages;

        // Overview Controls
        private CardPanel _onboardingBanner;
        private Label _onboardingLabel;
        private ModernButton _onboardingBtn;
        private Panel _bridgeCanvas;
        private ModernButton _ovPullBtn;
        private ModernButton _ovPushBtn;
        private ModernButton _ovPauseBtn;
        private CardPanel _ovPendingCard;
        private Label _ovPendingLabel;
        private Label _ovModeVal;
        private Label _ovCacheVal;
        private Label _ovResidentVal;
        private Panel _ovHistoryList;

        // Settings Controls
        private TextBox _pinBox;
        private TextBox _deviceNameBox;
        private NumericUpDown _tcpPortNum;
        private Label _localIpChip;
        private TextBox _peerIpBox;
        private ToggleSwitch _pinPeerToggle;
        private Label _pinPeerDesc;
        private ModeSelectCard[] _modeCards;
        private SyncMode _selectedMode;
        private NumericUpDown _autoFileLimitNum;
        private NumericUpDown _maxCacheNum;
        private ToggleSwitch _notifyToggle;
        private Label _saveStatusLabel;
        private Timer _saveStatusTimer;

        // KVM Controls
        private ToggleSwitch _kvmEnableToggle;
        private ToggleSwitch _kvmAnyUsbToggle;
        private StatusPill _kvmLearnPill;
        private CheckedListBox _kvmDeviceList;
        private ModernButton _kvmLearnBtn;
        private HashSet<string> _kvmSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // History Controls
        private Panel _historyContainer;

        // System / Diagnostics Controls
        private Label _sysFixedLabel;
        private Label _sysAutoLabel;
        private Label _sysFwLabel;
        private ModernButton _sysOneClickBtn;
        private ModernButton _sysToggleAutoBtn;
        private TextBox _diagBox;

        private readonly Timer _uiRefreshTimer;

        public MainForm(SyncEngine engine, Action onRequestRelaunchInstalled, bool isFirstRun)
        {
            _engine = engine;
            _onRequestRelaunchInstalled = onRequestRelaunchInstalled;

            Text = "KvmClip — 双机剪贴板快传";
            ClientSize = new Size(800, 568);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.WindowBg;
            Font = Theme.FontBody;
            DoubleBuffered = true;

            try { Icon = Theme.CreateBadgeIcon(Theme.Success, false); } catch { }

            _saveStatusTimer = new Timer { Interval = 2600 };
            _saveStatusTimer.Tick += (s, e) =>
            {
                _saveStatusTimer.Stop();
                if (_saveStatusLabel != null) _saveStatusLabel.Text = "";
            };

            BuildShell();
            _pages = new Panel[]
            {
                BuildOverviewPage(),
                BuildSettingsPage(),
                BuildKvmPage(),
                BuildHistoryPage(),
                BuildSystemPage()
            };

            foreach (Panel p in _pages)
            {
                p.Dock = DockStyle.Fill;
                p.Visible = false;
                _contentArea.Controls.Add(p);
            }

            LoadConfigIntoSettings();
            _engine.StateChanged += OnEngineStateChanged;
            _engine.KvmWatcher.UsbDeviceChanged += OnUsbDeviceEvent;

            _uiRefreshTimer = new Timer { Interval = 2500 };
            _uiRefreshTimer.Tick += (s, e) =>
            {
                if (Visible) RefreshLiveState();
            };
            _uiRefreshTimer.Start();

            SwitchTab(isFirstRun ? 1 : 0);
            RefreshInstallStatusAsync();
            RefreshLiveState();
        }

        public void AllowRealClose()
        {
            _allowClose = true;
        }

        public void ShowTab(int index)
        {
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized)
                WindowState = FormWindowState.Normal;
            SwitchTab(index);
            BringToFront();
            Activate();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_allowClose && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                StopKvmLearning();
                Hide();
                return;
            }
            StopKvmLearning();
            _engine.StateChanged -= OnEngineStateChanged;
            _engine.KvmWatcher.UsbDeviceChanged -= OnUsbDeviceEvent;
            _uiRefreshTimer.Stop();
            _uiRefreshTimer.Dispose();
            _saveStatusTimer.Stop();
            _saveStatusTimer.Dispose();
            base.OnFormClosing(e);
        }

        private void BuildShell()
        {
            _sidebar = new Panel
            {
                Dock = DockStyle.Left,
                Width = 196,
                BackColor = Theme.SidebarBg
            };
            _sidebar.Paint += (s, e) =>
            {
                using (Pen p = new Pen(Theme.Border, 1f))
                    e.Graphics.DrawLine(p, _sidebar.Width - 1, 0, _sidebar.Width - 1, _sidebar.Height);
            };
            Controls.Add(_sidebar);

            Panel logoBox = new Panel
            {
                Location = new Point(18, 20),
                Size = new Size(36, 36),
                BackColor = Color.Transparent
            };
            logoBox.Paint += (s, e) => Theme.DrawAppLogo(e.Graphics, new Rectangle(0, 0, 36, 36), false, Theme.Success);
            _sidebar.Controls.Add(logoBox);

            _sidebar.Controls.Add(new Label
            {
                Text = "KvmClip",
                Location = new Point(62, 16),
                Size = new Size(120, 24),
                Font = Theme.FontHeading,
                ForeColor = Theme.TextPrimary,
                BackColor = Color.Transparent
            });
            _sidebar.Controls.Add(new Label
            {
                Text = "双机剪贴板快传",
                Location = new Point(63, 39),
                Size = new Size(120, 18),
                Font = Theme.FontSmall,
                ForeColor = Theme.TextMuted,
                BackColor = Color.Transparent
            });

            string[] titles = new string[] { "概览", "同步设置", "KVM 硬件", "历史记录", "系统与诊断" };
            string[] iconKinds = new string[] { "home", "settings", "kvm", "history", "system" };
            _navButtons = new SidebarNavButton[titles.Length];
            for (int i = 0; i < titles.Length; i++)
            {
                int idx = i;
                SidebarNavButton btn = new SidebarNavButton
                {
                    Text = titles[i],
                    IconKind = iconKinds[i],
                    Location = new Point(14, 78 + i * 44),
                    Size = new Size(168, 38)
                };
                btn.Click += (s, e) => SwitchTab(idx);
                _navButtons[i] = btn;
                _sidebar.Controls.Add(btn);
            }

            CardPanel sideStatus = new CardPanel
            {
                Location = new Point(14, 484),
                Size = new Size(168, 68),
                FillColor = Theme.SubtleBg,
                BorderColor = Theme.Border,
                CornerRadius = 9
            };
            _sideStatusPill = new StatusPill
            {
                Location = new Point(10, 11),
                Size = new Size(148, 24)
            };
            sideStatus.Controls.Add(_sideStatusPill);
            sideStatus.Controls.Add(new Label
            {
                Text = "关闭窗口后仍常驻托盘",
                Location = new Point(12, 41),
                Size = new Size(146, 18),
                Font = Theme.FontSmall,
                ForeColor = Theme.TextMuted,
                BackColor = Color.Transparent
            });
            _sidebar.Controls.Add(sideStatus);

            _contentArea = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = Theme.WindowBg
            };
            Controls.Add(_contentArea);
            _contentArea.BringToFront();
        }

        private void SwitchTab(int index)
        {
            _activeTab = index;
            for (int i = 0; i < _pages.Length; i++)
            {
                _pages[i].Visible = (i == index);
                _navButtons[i].Selected = (i == index);
            }
            if (index == 1)
                LoadConfigIntoSettings();
            if (index == 3)
                RebuildHistoryList();
            if (index == 4)
            {
                RefreshInstallStatusAsync();
                RunDiagnosticsAsync();
            }
            RefreshLiveState();
        }

        #region Overview Page

        private Panel BuildOverviewPage()
        {
            Panel page = new Panel { BackColor = Theme.WindowBg };
            AddPageHeader(page, "概览", "双 Windows · 物理 KVM 局域网无感剪贴板同步");

            _onboardingBanner = new CardPanel
            {
                Location = new Point(22, 74),
                Size = new Size(560, 52),
                FillColor = Theme.AccentSoft,
                BorderColor = Theme.AccentBorder,
                CornerRadius = 9,
                Visible = false
            };
            _onboardingLabel = new Label
            {
                Text = "尚未启用固定目录后台常驻与防火墙放行，建议一键配置。",
                Location = new Point(16, 16),
                Size = new Size(388, 22),
                Font = Theme.FontBody,
                ForeColor = Theme.AccentPressed,
                BackColor = Color.Transparent
            };
            _onboardingBanner.Controls.Add(_onboardingLabel);
            _onboardingBtn = new ModernButton
            {
                Text = "一键启用常驻",
                Variant = ModernButtonVariant.Primary,
                Location = new Point(422, 10),
                Size = new Size(124, 32)
            };
            _onboardingBtn.Click += (s, e) => TriggerOneClickInstall();
            _onboardingBanner.Controls.Add(_onboardingBtn);
            page.Controls.Add(_onboardingBanner);

            CardPanel hero = new CardPanel
            {
                Location = new Point(22, 82),
                Size = new Size(560, 174),
                Name = "HeroCard"
            };
            _bridgeCanvas = new DoubleBufferedPanel
            {
                Location = new Point(16, 14),
                Size = new Size(528, 100),
                BackColor = Color.White
            };
            _bridgeCanvas.Paint += PaintBridgeCanvas;
            hero.Controls.Add(_bridgeCanvas);

            _ovPullBtn = new ModernButton
            {
                Text = "立即拉取 (Ctrl+Alt+V)",
                Variant = ModernButtonVariant.Primary,
                Location = new Point(20, 124),
                Size = new Size(172, 34)
            };
            _ovPullBtn.Click += (s, e) => _engine.PullPendingOrLatestAsync(true);
            hero.Controls.Add(_ovPullBtn);

            _ovPushBtn = new ModernButton
            {
                Text = "立即推送 (Ctrl+Alt+C)",
                Variant = ModernButtonVariant.Secondary,
                Location = new Point(202, 124),
                Size = new Size(172, 34)
            };
            _ovPushBtn.Click += (s, e) => _engine.ForcePushCurrentAsync();
            hero.Controls.Add(_ovPushBtn);

            _ovPauseBtn = new ModernButton
            {
                Text = "暂停同步",
                Variant = ModernButtonVariant.Secondary,
                Location = new Point(384, 124),
                Size = new Size(156, 34)
            };
            _ovPauseBtn.Click += (s, e) => _engine.TogglePaused();
            hero.Controls.Add(_ovPauseBtn);
            page.Controls.Add(hero);

            // 3 compact metric cards
            int mw = 178;
            int my = 278;
            _ovModeVal = AddMetricCard(page, "MetricCard0", 22, my, mw, "当前同步模式", "全自动", "点击切换策略", () => SwitchTab(1));
            _ovCacheVal = AddMetricCard(page, "MetricCard1", 22 + mw + 13, my, mw, "缓存占用", "0 B", "打开目录 / 清理", () => SwitchTab(4));
            _ovResidentVal = AddMetricCard(page, "MetricCard2", 22 + (mw + 13) * 2, my, mw, "后台常驻状态", "检测中…", "查看部署与诊断", () => SwitchTab(4));

            // Pending large file alert card (shown above history preview when active)
            _ovPendingCard = new CardPanel
            {
                Location = new Point(22, 374),
                Size = new Size(560, 46),
                FillColor = Theme.WarningSoft,
                BorderColor = Theme.WarningBorder,
                CornerRadius = 9,
                Visible = false
            };
            _ovPendingLabel = new Label
            {
                Text = "",
                Location = new Point(14, 13),
                Size = new Size(412, 22),
                Font = Theme.FontBodyBold,
                ForeColor = Theme.WarningDark,
                BackColor = Color.Transparent
            };
            _ovPendingCard.Controls.Add(_ovPendingLabel);
            ModernButton pullOfferBtn = new ModernButton
            {
                Text = "立即拉取",
                Variant = ModernButtonVariant.Primary,
                Location = new Point(450, 8),
                Size = new Size(96, 30)
            };
            pullOfferBtn.Click += (s, e) =>
            {
                PendingOffer o = _engine.PendingOffer;
                if (o != null) _engine.PullOfferAsync(o);
            };
            _ovPendingCard.Controls.Add(pullOfferBtn);
            page.Controls.Add(_ovPendingCard);

            // Quick history card
            CardPanel histCard = new CardPanel
            {
                Location = new Point(22, 374),
                Size = new Size(560, 172),
                Name = "OverviewHistoryCard"
            };
            histCard.Controls.Add(new Label
            {
                Text = "最近同步",
                Location = new Point(16, 12),
                Size = new Size(120, 20),
                Font = Theme.FontSubheading,
                ForeColor = Theme.TextPrimary,
                BackColor = Color.Transparent
            });
            ModernButton allHistBtn = new ModernButton
            {
                Text = "全部历史 ›",
                Variant = ModernButtonVariant.Subtle,
                Location = new Point(460, 8),
                Size = new Size(88, 26),
                Font = Theme.FontSmall
            };
            allHistBtn.Click += (s, e) => SwitchTab(3);
            histCard.Controls.Add(allHistBtn);

            _ovHistoryList = new Panel
            {
                Location = new Point(14, 38),
                Size = new Size(532, 82),
                BackColor = Color.White
            };
            histCard.Controls.Add(_ovHistoryList);
            page.Controls.Add(histCard);

            return page;
        }

        private Label AddMetricCard(Panel page, string name, int x, int y, int width, string title, string value, string linkText, Action onClick)
        {
            CardPanel card = new CardPanel
            {
                Name = name,
                Location = new Point(x, y),
                Size = new Size(width, 78)
            };
            card.Controls.Add(new Label
            {
                Text = title,
                Location = new Point(14, 11),
                Size = new Size(width - 28, 18),
                Font = Theme.FontSmall,
                ForeColor = Theme.TextMuted,
                BackColor = Color.Transparent
            });
            Label valLabel = new Label
            {
                Text = value,
                Location = new Point(14, 31),
                Size = new Size(width - 28, 22),
                Font = Theme.FontSubheading,
                ForeColor = Theme.TextPrimary,
                BackColor = Color.Transparent
            };
            card.Controls.Add(valLabel);
            Label sub = new Label
            {
                Text = linkText,
                Location = new Point(14, 54),
                Size = new Size(width - 28, 18),
                Font = Theme.FontSmall,
                ForeColor = Theme.Accent,
                Cursor = Cursors.Hand,
                BackColor = Color.Transparent
            };
            sub.Click += (s, e) => onClick();
            card.Controls.Add(sub);
            page.Controls.Add(card);
            return valLabel;
        }

        private void PaintBridgeCanvas(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.White);

            PeerInfo peer = _engine.ActivePeer;
            bool online = peer != null && peer.IsOnline;
            bool paused = _engine.Paused;
            bool busy = _engine.IsTransferring;

            Color linkColor = paused ? Theme.Warning : (busy ? Theme.Info : (online ? Theme.Success : Theme.BorderStrong));
            string pillText = paused ? "已暂停" : (busy ? "传输中…" : (online ? string.Format("{0:0.0} ms", Math.Max(0.1, peer.LastRttMs)) : "等待上线"));

            Rectangle leftNode = new Rectangle(8, 14, 180, 72);
            Rectangle rightNode = new Rectangle(340, 14, 180, 72);

            // Connecting line
            using (Pen lp = new Pen(linkColor, 2.2f))
            {
                if (!online && !busy)
                    lp.DashStyle = DashStyle.Dash;
                g.DrawLine(lp, leftNode.Right + 6, 50, rightNode.Left - 6, 50);
            }

            // Center latency pill
            RectangleF pillRect = new RectangleF(214, 36, 100, 28);
            Color pillBg = paused ? Theme.WarningSoft : (online ? Theme.SuccessSoft : Theme.SubtleBg);
            Color pillFg = paused ? Theme.WarningDark : (online ? Theme.SuccessDark : Theme.TextMuted);
            using (GraphicsPath pp = Theme.CreateRoundedRect(pillRect, 14))
            using (SolidBrush pfill = new SolidBrush(pillBg))
            using (Pen ppen = new Pen(linkColor, 1f))
            {
                g.FillPath(pfill, pp);
                g.DrawPath(ppen, pp);
            }
            TextRenderer.DrawText(g, pillText, Theme.FontSmall, Rectangle.Round(pillRect), pillFg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

            // Left node (This PC)
            DrawPcNode(g, leftNode, "本机", _engine.Config.DeviceName, GetPrimaryLocalIp(), Theme.AccentSoft, Theme.AccentBorder, Theme.Accent);

            // Right node (Peer PC)
            string peerName = online ? peer.DeviceName : (!string.IsNullOrEmpty(_engine.Config.LastPeerName) ? _engine.Config.LastPeerName : "未连接对端");
            string peerSub = online ? (peer.IpAddress + ":" + peer.TcpPort) : "在另一台填入相同配对码";
            Color rBg = online ? Theme.SuccessSoft : Theme.SubtleBg;
            Color rBd = online ? Theme.SuccessBorder : Theme.Border;
            Color rFg = online ? Theme.SuccessDark : Theme.TextMuted;
            DrawPcNode(g, rightNode, online ? "对端已连接" : "对端离线", peerName, peerSub, rBg, rBd, rFg);
        }

        private static void DrawPcNode(Graphics g, Rectangle rect, string tag, string name, string sub, Color bg, Color border, Color tagColor)
        {
            using (GraphicsPath path = Theme.CreateRoundedRect(new RectangleF(rect.X, rect.Y, rect.Width, rect.Height), 10))
            using (SolidBrush fill = new SolidBrush(bg))
            using (Pen pen = new Pen(border, 1f))
            {
                g.FillPath(fill, path);
                g.DrawPath(pen, path);
            }
            TextRenderer.DrawText(g, tag, Theme.FontSmall, new Rectangle(rect.X + 12, rect.Y + 8, rect.Width - 24, 16), tagColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, name ?? "", Theme.FontSubheading, new Rectangle(rect.X + 12, rect.Y + 26, rect.Width - 24, 22), Theme.TextPrimary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, sub ?? "", Theme.FontSmall, new Rectangle(rect.X + 12, rect.Y + 48, rect.Width - 24, 18), Theme.TextSecondary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        private void RebuildOverviewHistory()
        {
            _ovHistoryList.Controls.Clear();
            List<ClipboardHistoryItem> items = _engine.GetHistory();
            if (items.Count == 0)
            {
                _ovHistoryList.Controls.Add(new Label
                {
                    Text = "暂无同步记录。在另一台电脑按 Ctrl+C 复制文本、截图或文件即可在此显示。",
                    Location = new Point(4, 26),
                    Size = new Size(520, 24),
                    ForeColor = Theme.TextMuted,
                    Font = Theme.FontSmall,
                    TextAlign = ContentAlignment.MiddleCenter
                });
                return;
            }
            int count = Math.Min(3, items.Count);
            for (int i = 0; i < count; i++)
            {
                ClipboardHistoryItem item = items[i];
                int y = i * 27;
                Label kind = new Label
                {
                    Text = KindBadgeText(item.ContentKind),
                    Location = new Point(2, y + 3),
                    Size = new Size(40, 20),
                    Font = Theme.FontSmall,
                    ForeColor = KindColor(item.ContentKind),
                    BackColor = KindBg(item.ContentKind),
                    TextAlign = ContentAlignment.MiddleCenter
                };
                Label text = new Label
                {
                    Text = Truncate(item.Summary, 48),
                    Location = new Point(50, y + 3),
                    Size = new Size(340, 20),
                    Font = Theme.FontBody,
                    ForeColor = Theme.TextPrimary
                };
                Label time = new Label
                {
                    Text = item.TimestampLocal.ToString("HH:mm:ss"),
                    Location = new Point(394, y + 4),
                    Size = new Size(64, 18),
                    Font = Theme.FontSmall,
                    ForeColor = Theme.TextMuted,
                    TextAlign = ContentAlignment.MiddleRight
                };
                ModernButton restore = new ModernButton
                {
                    Text = "恢复",
                    Variant = ModernButtonVariant.Subtle,
                    Location = new Point(468, y + 1),
                    Size = new Size(56, 24),
                    Font = Theme.FontSmall,
                    Enabled = !item.InlineTrimmed
                };
                ClipboardHistoryItem captured = item;
                restore.Click += (s, e) => _engine.RestoreHistoryItem(captured);
                _ovHistoryList.Controls.Add(kind);
                _ovHistoryList.Controls.Add(text);
                _ovHistoryList.Controls.Add(time);
                _ovHistoryList.Controls.Add(restore);
            }
        }

        #endregion

        #region Settings Page

        private Panel BuildSettingsPage()
        {
            Panel page = new Panel { BackColor = Theme.WindowBg };
            AddPageHeader(page, "同步设置", "配置双机配对码、通信端口与自动同步策略");

            // Card 1: Pairing
            CardPanel pairCard = new CardPanel { Location = new Point(22, 74), Size = new Size(560, 202) };
            pairCard.Controls.Add(new Label
            {
                Text = "双机配对与网络",
                Location = new Point(18, 13),
                Size = new Size(200, 20),
                Font = Theme.FontSubheading,
                ForeColor = Theme.TextPrimary,
                BackColor = Color.Transparent
            });

            AddFieldLabel(pairCard, "配对码", 18, 48, 72);
            _pinBox = new TextBox
            {
                Location = new Point(98, 43),
                Size = new Size(160, 28),
                Font = Theme.FontPin,
                BackColor = Theme.InputBg,
                ForeColor = Theme.AccentPressed,
                BorderStyle = BorderStyle.FixedSingle,
                TextAlign = HorizontalAlignment.Center
            };
            pairCard.Controls.Add(_pinBox);

            ModernButton copyPin = new ModernButton { Text = "复制", Location = new Point(268, 43), Size = new Size(64, 29) };
            copyPin.Click += (s, e) => { try { Clipboard.SetText(_pinBox.Text); ShowSaveMsg("已复制配对码", Theme.SuccessDark); } catch { } };
            pairCard.Controls.Add(copyPin);

            ModernButton genPin = new ModernButton { Text = "随机生成", Location = new Point(340, 43), Size = new Size(86, 29) };
            genPin.Click += (s, e) => { _pinBox.Text = AppConfig.GeneratePin(); };
            pairCard.Controls.Add(genPin);

            pairCard.Controls.Add(new Label
            {
                Text = "两台填一致即可",
                Location = new Point(436, 50),
                Size = new Size(112, 18),
                Font = Theme.FontSmall,
                ForeColor = Theme.TextMuted,
                BackColor = Color.Transparent
            });

            AddFieldLabel(pairCard, "本机名称", 18, 88, 72);
            _deviceNameBox = new TextBox { Location = new Point(98, 85), Size = new Size(172, 24), BorderStyle = BorderStyle.FixedSingle, BackColor = Theme.InputBg };
            pairCard.Controls.Add(_deviceNameBox);

            AddFieldLabel(pairCard, "TCP 端口", 286, 88, 66);
            _tcpPortNum = new NumericUpDown { Location = new Point(356, 85), Size = new Size(82, 24), Minimum = 1024, Maximum = 65535, BorderStyle = BorderStyle.FixedSingle };
            pairCard.Controls.Add(_tcpPortNum);

            _localIpChip = new Label
            {
                Text = GetPrimaryLocalIp(),
                Location = new Point(448, 87),
                Size = new Size(100, 20),
                Font = Theme.FontSmall,
                ForeColor = Theme.Accent,
                BackColor = Theme.AccentSoft,
                TextAlign = ContentAlignment.MiddleCenter,
                Cursor = Cursors.Hand
            };
            _localIpChip.Click += (s, e) => { try { Clipboard.SetText(GetPrimaryLocalIp()); ShowSaveMsg("已复制本机 IP", Theme.SuccessDark); } catch { } };
            pairCard.Controls.Add(_localIpChip);

            AddFieldLabel(pairCard, "手动对端 IP", 18, 126, 78);
            _peerIpBox = new TextBox { Location = new Point(98, 123), Size = new Size(172, 24), BorderStyle = BorderStyle.FixedSingle, BackColor = Theme.InputBg };
            pairCard.Controls.Add(_peerIpBox);
            pairCard.Controls.Add(new Label
            {
                Text = "留空默认自动局域网发现；系统会记住上次 IP 兜底",
                Location = new Point(282, 127),
                Size = new Size(266, 18),
                Font = Theme.FontSmall,
                ForeColor = Theme.TextMuted,
                BackColor = Color.Transparent
            });

            _pinPeerToggle = new ToggleSwitch { Location = new Point(18, 162) };
            pairCard.Controls.Add(_pinPeerToggle);
            _pinPeerDesc = new Label
            {
                Text = "锁定已配对的对端设备指纹（防止公共 Wi-Fi 上陌生设备接入）",
                Location = new Point(66, 164),
                Size = new Size(478, 20),
                Font = Theme.FontBody,
                ForeColor = Theme.TextPrimary,
                BackColor = Color.Transparent,
                Cursor = Cursors.Hand
            };
            _pinPeerDesc.Click += (s, e) => _pinPeerToggle.Checked = !_pinPeerToggle.Checked;
            pairCard.Controls.Add(_pinPeerDesc);
            page.Controls.Add(pairCard);

            // Card 2: Sync Mode & Limits
            CardPanel modeCard = new CardPanel { Location = new Point(22, 288), Size = new Size(560, 212) };
            modeCard.Controls.Add(new Label
            {
                Text = "同步策略与缓存上限",
                Location = new Point(18, 13),
                Size = new Size(200, 20),
                Font = Theme.FontSubheading,
                ForeColor = Theme.TextPrimary,
                BackColor = Color.Transparent
            });

            _modeCards = new ModeSelectCard[3];
            string[] mTitles = new string[] { "全自动（推荐）", "混合模式", "纯 KVM 切换" };
            string[] mDescs = new string[]
            {
                "文本、截图与小文件实时推送，切机直接 Ctrl+V。",
                "文本截图实时推送，文件在 KVM 切入时拉取。",
                "平时零网络流量，仅 KVM USB 切入时拉取。"
            };
            SyncMode[] mVals = new SyncMode[] { SyncMode.RealtimeAll, SyncMode.RealtimeSmall_KvmPullFiles, SyncMode.KvmOnly };
            for (int i = 0; i < 3; i++)
            {
                ModeSelectCard mc = new ModeSelectCard
                {
                    TitleText = mTitles[i],
                    DescText = mDescs[i],
                    ModeValue = mVals[i],
                    Location = new Point(16 + i * 180, 42),
                    Size = new Size(168, 86)
                };
                SyncMode capturedMode = mVals[i];
                mc.Click += (s, e) => SelectModeCard(capturedMode);
                _modeCards[i] = mc;
                modeCard.Controls.Add(mc);
            }

            AddFieldLabel(modeCard, "小文件自动上限 (MB)", 18, 144, 132);
            _autoFileLimitNum = new NumericUpDown { Location = new Point(156, 141), Size = new Size(86, 24), Minimum = 1, Maximum = 2048, BorderStyle = BorderStyle.FixedSingle };
            modeCard.Controls.Add(_autoFileLimitNum);

            AddFieldLabel(modeCard, "本地缓存上限 (MB)", 286, 144, 120);
            _maxCacheNum = new NumericUpDown { Location = new Point(414, 141), Size = new Size(92, 24), Minimum = 50, Maximum = 20480, BorderStyle = BorderStyle.FixedSingle };
            modeCard.Controls.Add(_maxCacheNum);

            _notifyToggle = new ToggleSwitch { Location = new Point(18, 177) };
            modeCard.Controls.Add(_notifyToggle);
            Label notifyLbl = new Label
            {
                Text = "收到文件或大文件待拉取通知时，显示托盘气泡提示",
                Location = new Point(66, 179),
                Size = new Size(460, 20),
                ForeColor = Theme.TextPrimary,
                BackColor = Color.Transparent,
                Cursor = Cursors.Hand
            };
            notifyLbl.Click += (s, e) => _notifyToggle.Checked = !_notifyToggle.Checked;
            modeCard.Controls.Add(notifyLbl);
            page.Controls.Add(modeCard);

            // Bottom Save Bar
            _saveStatusLabel = new Label
            {
                Text = "",
                Location = new Point(26, 520),
                Size = new Size(340, 22),
                Font = Theme.FontBodyBold,
                ForeColor = Theme.SuccessDark,
                BackColor = Color.Transparent
            };
            page.Controls.Add(_saveStatusLabel);

            ModernButton saveBtn = new ModernButton
            {
                Text = "保存并应用",
                Variant = ModernButtonVariant.Primary,
                Location = new Point(448, 514),
                Size = new Size(134, 36)
            };
            saveBtn.Click += OnSaveSettings;
            page.Controls.Add(saveBtn);

            return page;
        }

        private void SelectModeCard(SyncMode mode)
        {
            _selectedMode = mode;
            if (_modeCards == null) return;
            foreach (ModeSelectCard mc in _modeCards)
                mc.Selected = (mc.ModeValue == mode);
        }

        private void LoadConfigIntoSettings()
        {
            AppConfig cfg = _engine.Config;
            _pinBox.Text = cfg.RoomPin;
            _deviceNameBox.Text = cfg.DeviceName;
            _tcpPortNum.Value = Math.Max(1024, Math.Min(65535, cfg.TcpPort));
            _peerIpBox.Text = cfg.PeerAddress;
            _localIpChip.Text = GetPrimaryLocalIp();
            _pinPeerToggle.Checked = cfg.PinPeerIdentity;
            _pinPeerDesc.Text = string.IsNullOrEmpty(cfg.LastPeerName)
                ? "锁定已配对的对端设备指纹（防止公共 Wi-Fi 上陌生设备接入）"
                : "锁定已配对的对端设备指纹（当前记忆: " + cfg.LastPeerName + "）";
            SelectModeCard(cfg.GetSyncMode());
            _autoFileLimitNum.Value = Math.Max(1, Math.Min(2048, cfg.AutoFileLimitMB));
            _maxCacheNum.Value = Math.Max(50, Math.Min(20480, cfg.MaxCacheSizeMB));
            _notifyToggle.Checked = cfg.EnableNotifications;
        }

        private void OnSaveSettings(object sender, EventArgs e)
        {
            string pin = (_pinBox.Text ?? "").Trim();
            if (pin.Length < 4)
            {
                ShowSaveMsg("配对码至少需要 4 个字符", Theme.Danger);
                return;
            }
            AppConfig updated = _engine.Config.Clone();
            updated.RoomPin = pin;
            updated.DeviceName = string.IsNullOrWhiteSpace(_deviceNameBox.Text) ? Environment.MachineName : _deviceNameBox.Text.Trim();
            updated.TcpPort = (int)_tcpPortNum.Value;
            updated.PeerAddress = (_peerIpBox.Text ?? "").Trim();
            updated.SetSyncMode(_selectedMode);
            updated.AutoFileLimitMB = (int)_autoFileLimitNum.Value;
            updated.MaxCacheSizeMB = (int)_maxCacheNum.Value;
            updated.EnableNotifications = _notifyToggle.Checked;
            updated.PinPeerIdentity = _pinPeerToggle.Checked;
            updated.FirstRunCompleted = true;

            try
            {
                _engine.ApplyNewConfig(updated);
                ShowSaveMsg("✓ 已保存并生效", Theme.SuccessDark);
                RefreshLiveState();
            }
            catch (Exception ex)
            {
                ShowSaveMsg("保存失败: " + ex.Message, Theme.Danger);
            }
        }

        private void ShowSaveMsg(string text, Color color)
        {
            _saveStatusLabel.ForeColor = color;
            _saveStatusLabel.Text = text;
            _saveStatusTimer.Stop();
            _saveStatusTimer.Start();
        }

        #endregion

        #region KVM Hardware Page

        private Panel BuildKvmPage()
        {
            Panel page = new Panel { BackColor = Theme.WindowBg };
            AddPageHeader(page, "KVM 硬件联动", "检测物理 KVM 切换时的 USB 键鼠/声卡重连事件");

            CardPanel optCard = new CardPanel { Location = new Point(22, 74), Size = new Size(560, 102) };
            _kvmEnableToggle = new ToggleSwitch { Location = new Point(18, 20), Checked = _engine.Config.EnableKvmTrigger };
            _kvmEnableToggle.CheckedChanged += (s, e) => SaveKvmToggles();
            optCard.Controls.Add(_kvmEnableToggle);
            Label l1 = new Label
            {
                Text = "启用物理 KVM USB 切入自动拉取对端剪贴板",
                Location = new Point(66, 22),
                Size = new Size(460, 20),
                Font = Theme.FontBodyBold,
                ForeColor = Theme.TextPrimary,
                BackColor = Color.Transparent,
                Cursor = Cursors.Hand
            };
            l1.Click += (s, e) => _kvmEnableToggle.Checked = !_kvmEnableToggle.Checked;
            optCard.Controls.Add(l1);

            _kvmAnyUsbToggle = new ToggleSwitch { Location = new Point(18, 58), Checked = _engine.Config.TriggerOnAnyUsbDevice };
            _kvmAnyUsbToggle.CheckedChanged += (s, e) => SaveKvmToggles();
            optCard.Controls.Add(_kvmAnyUsbToggle);
            Label l2 = new Label
            {
                Text = "未绑定具体设备时，任意 USB 键鼠接入也触发拉取",
                Location = new Point(66, 60),
                Size = new Size(460, 20),
                ForeColor = Theme.TextSecondary,
                BackColor = Color.Transparent,
                Cursor = Cursors.Hand
            };
            l2.Click += (s, e) => _kvmAnyUsbToggle.Checked = !_kvmAnyUsbToggle.Checked;
            optCard.Controls.Add(l2);
            page.Controls.Add(optCard);

            CardPanel learnCard = new CardPanel { Location = new Point(22, 190), Size = new Size(560, 314) };
            learnCard.Controls.Add(new Label
            {
                Text = "学习我的 KVM 切换设备",
                Location = new Point(18, 14),
                Size = new Size(220, 20),
                Font = Theme.FontSubheading,
                ForeColor = Theme.TextPrimary,
                BackColor = Color.Transparent
            });
            _kvmLearnPill = new StatusPill { Location = new Point(428, 12), Size = new Size(116, 24) };
            _kvmLearnPill.SetState("待机", Theme.Offline, Theme.SubtleBg, Theme.Border, Theme.TextSecondary);
            learnCard.Controls.Add(_kvmLearnPill);

            learnCard.Controls.Add(new Label
            {
                Text = "点击「开始学习监听」后，按下物理 KVM 切到另一台电脑，等待 1 秒再切回来；下方会自动捕获重连的 VID/PID。",
                Location = new Point(18, 42),
                Size = new Size(524, 34),
                Font = Theme.FontSmall,
                ForeColor = Theme.TextSecondary,
                BackColor = Color.Transparent
            });

            _kvmDeviceList = new CheckedListBox
            {
                Location = new Point(18, 82),
                Size = new Size(524, 172),
                CheckOnClick = true,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Theme.SubtleBg,
                Font = Theme.FontMono
            };
            foreach (string id in _engine.Config.KvmTriggerDevices)
            {
                _kvmSeen.Add(id);
                _kvmDeviceList.Items.Add(id, true);
            }
            learnCard.Controls.Add(_kvmDeviceList);

            _kvmLearnBtn = new ModernButton
            {
                Text = "开始学习监听",
                Variant = ModernButtonVariant.Primary,
                Location = new Point(18, 266),
                Size = new Size(134, 34)
            };
            _kvmLearnBtn.Click += (s, e) =>
            {
                if (_isLearningKvm) StopKvmLearning();
                else StartKvmLearning();
            };
            learnCard.Controls.Add(_kvmLearnBtn);

            ModernButton clearBtn = new ModernButton
            {
                Text = "清空列表",
                Location = new Point(162, 266),
                Size = new Size(92, 34)
            };
            clearBtn.Click += (s, e) => { _kvmSeen.Clear(); _kvmDeviceList.Items.Clear(); };
            learnCard.Controls.Add(clearBtn);

            ModernButton saveKvmBtn = new ModernButton
            {
                Text = "保存绑定设备",
                Variant = ModernButtonVariant.Success,
                Location = new Point(408, 266),
                Size = new Size(134, 34)
            };
            saveKvmBtn.Click += OnSaveKvmDevices;
            learnCard.Controls.Add(saveKvmBtn);
            page.Controls.Add(learnCard);

            page.Controls.Add(new Label
            {
                Text = "提示：若来回切换后列表为空，说明 KVM 模拟保持了 USB 连接，保持「全自动」模式即可。",
                Location = new Point(24, 520),
                Size = new Size(556, 22),
                Font = Theme.FontSmall,
                ForeColor = Theme.TextMuted,
                BackColor = Color.Transparent
            });

            return page;
        }

        private void StartKvmLearning()
        {
            _isLearningKvm = true;
            _engine.KvmWatcher.SetLearningMode(true);
            _kvmLearnBtn.Text = "停止监听";
            _kvmLearnBtn.Variant = ModernButtonVariant.Danger;
            _kvmLearnPill.SetState("监听中…", Theme.Accent, Theme.AccentSoft, Theme.AccentBorder, Theme.Accent);
        }

        private void StopKvmLearning()
        {
            if (!_isLearningKvm) return;
            _isLearningKvm = false;
            _engine.KvmWatcher.SetLearningMode(false);
            if (_kvmLearnBtn != null && !_kvmLearnBtn.IsDisposed)
            {
                _kvmLearnBtn.Text = "开始学习监听";
                _kvmLearnBtn.Variant = ModernButtonVariant.Primary;
                _kvmLearnPill.SetState("待机", Theme.Offline, Theme.SubtleBg, Theme.Border, Theme.TextSecondary);
            }
        }

        private void OnUsbDeviceEvent(string vidPid, bool isArrival)
        {
            if (!_isLearningKvm || !isArrival || string.IsNullOrEmpty(vidPid)) return;
            try
            {
                BeginInvoke(new Action(() =>
                {
                    if (_kvmSeen.Add(vidPid))
                        _kvmDeviceList.Items.Add(vidPid, true);
                    _kvmLearnPill.SetState("已捕获 " + _kvmSeen.Count + " 项", Theme.Success, Theme.SuccessSoft, Theme.SuccessBorder, Theme.SuccessDark);
                }));
            }
            catch { }
        }

        private void SaveKvmToggles()
        {
            AppConfig updated = _engine.Config.Clone();
            updated.EnableKvmTrigger = _kvmEnableToggle.Checked;
            updated.TriggerOnAnyUsbDevice = _kvmAnyUsbToggle.Checked;
            _engine.ApplyNewConfig(updated);
        }

        private void OnSaveKvmDevices(object sender, EventArgs e)
        {
            StopKvmLearning();
            List<string> selected = new List<string>();
            foreach (object item in _kvmDeviceList.CheckedItems)
                selected.Add(item.ToString());
            AppConfig updated = _engine.Config.Clone();
            updated.KvmTriggerDevices = selected;
            updated.EnableKvmTrigger = true;
            _kvmEnableToggle.Checked = true;
            _engine.ApplyNewConfig(updated);
            MessageBox.Show(
                selected.Count > 0
                    ? "已绑定 " + selected.Count + " 个 KVM 切换设备！切回本机时将自动拉取同步。"
                    : "已清空绑定设备列表。",
                "KvmClip",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }

        #endregion

        #region History Page

        private Panel BuildHistoryPage()
        {
            Panel page = new Panel { BackColor = Theme.WindowBg };
            AddPageHeader(page, "历史记录", "最近 10 条接收记录，误覆盖剪贴板时一键恢复");

            ModernButton refreshBtn = new ModernButton
            {
                Text = "刷新列表",
                Location = new Point(494, 24),
                Size = new Size(88, 30)
            };
            refreshBtn.Click += (s, e) => RebuildHistoryList();
            page.Controls.Add(refreshBtn);

            _historyContainer = new Panel
            {
                Location = new Point(22, 74),
                Size = new Size(560, 476),
                AutoScroll = true,
                BackColor = Theme.WindowBg
            };
            page.Controls.Add(_historyContainer);
            return page;
        }

        private void RebuildHistoryList()
        {
            _historyContainer.Controls.Clear();
            List<ClipboardHistoryItem> items = _engine.GetHistory();
            if (items.Count == 0)
            {
                CardPanel empty = new CardPanel { Location = new Point(0, 0), Size = new Size(556, 120) };
                empty.Controls.Add(new Label
                {
                    Text = "还没有跨机接收记录\r\n在对端电脑复制文本、截图或文件后，这里会自动保存最近 10 条。",
                    Location = new Point(20, 34),
                    Size = new Size(516, 52),
                    Font = Theme.FontBody,
                    ForeColor = Theme.TextMuted,
                    TextAlign = ContentAlignment.MiddleCenter,
                    BackColor = Color.Transparent
                });
                _historyContainer.Controls.Add(empty);
                return;
            }

            int y = 0;
            int cardW = items.Count > 7 ? 536 : 556;
            foreach (ClipboardHistoryItem item in items)
            {
                ClipboardHistoryItem captured = item;
                CardPanel row = new CardPanel { Location = new Point(0, y), Size = new Size(cardW, 56) };
                Label badge = new Label
                {
                    Text = KindBadgeText(captured.ContentKind),
                    Location = new Point(14, 17),
                    Size = new Size(44, 22),
                    Font = Theme.FontSmall,
                    ForeColor = KindColor(captured.ContentKind),
                    BackColor = KindBg(captured.ContentKind),
                    TextAlign = ContentAlignment.MiddleCenter
                };
                row.Controls.Add(badge);

                row.Controls.Add(new Label
                {
                    Text = Truncate(captured.Summary, 48),
                    Location = new Point(68, 10),
                    Size = new Size(cardW - 180, 20),
                    Font = Theme.FontBodyBold,
                    ForeColor = Theme.TextPrimary,
                    BackColor = Color.Transparent
                });
                row.Controls.Add(new Label
                {
                    Text = captured.TimestampLocal.ToString("yyyy-MM-dd HH:mm:ss") + (captured.InlineTrimmed ? "  · 大图未保留内存副本" : ""),
                    Location = new Point(68, 32),
                    Size = new Size(cardW - 180, 16),
                    Font = Theme.FontSmall,
                    ForeColor = Theme.TextMuted,
                    BackColor = Color.Transparent
                });

                ModernButton btn = new ModernButton
                {
                    Text = "恢复到剪贴板",
                    Variant = ModernButtonVariant.Secondary,
                    Location = new Point(cardW - 108, 13),
                    Size = new Size(94, 30),
                    Font = Theme.FontSmall,
                    Enabled = !captured.InlineTrimmed
                };
                btn.Click += (s, e) => _engine.RestoreHistoryItem(captured);
                row.Controls.Add(btn);
                _historyContainer.Controls.Add(row);
                y += 64;
            }
        }

        #endregion

        #region System & Diagnostics Page

        private Panel BuildSystemPage()
        {
            Panel page = new Panel { BackColor = Theme.WindowBg };
            AddPageHeader(page, "系统与诊断", "一键后台常驻部署、防火墙自动放行与连通性自检");

            CardPanel deployCard = new CardPanel { Location = new Point(22, 74), Size = new Size(560, 174) };
            deployCard.Controls.Add(new Label
            {
                Text = "后台常驻部署（免命令行）",
                Location = new Point(18, 13),
                Size = new Size(260, 20),
                Font = Theme.FontSubheading,
                ForeColor = Theme.TextPrimary,
                BackColor = Color.Transparent
            });

            _sysFixedLabel = AddChecklistRow(deployCard, 18, 44, "固定目录安装: 检测中…");
            _sysAutoLabel = AddChecklistRow(deployCard, 18, 70, "静默开机自启: 检测中…");
            _sysFwLabel = AddChecklistRow(deployCard, 18, 96, "专用网络防火墙规则: 检测中…");

            _sysOneClickBtn = new ModernButton
            {
                Text = "一键启用常驻并放行防火墙",
                Variant = ModernButtonVariant.Primary,
                Location = new Point(18, 128),
                Size = new Size(218, 34)
            };
            _sysOneClickBtn.Click += (s, e) => TriggerOneClickInstall();
            deployCard.Controls.Add(_sysOneClickBtn);

            _sysToggleAutoBtn = new ModernButton
            {
                Text = "取消开机自启",
                Variant = ModernButtonVariant.Secondary,
                Location = new Point(246, 128),
                Size = new Size(124, 34)
            };
            _sysToggleAutoBtn.Click += OnToggleAutostartOnly;
            deployCard.Controls.Add(_sysToggleAutoBtn);

            ModernButton openCacheBtn = new ModernButton
            {
                Text = "打开缓存目录",
                Location = new Point(380, 128),
                Size = new Size(162, 34)
            };
            openCacheBtn.Click += (s, e) => OpenFolder(_engine.Cache.RootDir);
            deployCard.Controls.Add(openCacheBtn);
            page.Controls.Add(deployCard);

            CardPanel diagCard = new CardPanel { Location = new Point(22, 262), Size = new Size(560, 288) };
            diagCard.Controls.Add(new Label
            {
                Text = "连接诊断报告",
                Location = new Point(18, 13),
                Size = new Size(200, 20),
                Font = Theme.FontSubheading,
                ForeColor = Theme.TextPrimary,
                BackColor = Color.Transparent
            });

            _diagBox = new TextBox
            {
                Location = new Point(18, 40),
                Size = new Size(524, 194),
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = Theme.SubtleBg,
                BorderStyle = BorderStyle.FixedSingle,
                Font = Theme.FontMono,
                ForeColor = Theme.TextPrimary
            };
            diagCard.Controls.Add(_diagBox);

            ModernButton recheckBtn = new ModernButton
            {
                Text = "重新检测并重连",
                Variant = ModernButtonVariant.Secondary,
                Location = new Point(18, 244),
                Size = new Size(130, 32)
            };
            recheckBtn.Click += (s, e) =>
            {
                _engine.OnEnvironmentChanged("手动诊断重连");
                RefreshInstallStatusAsync();
                RunDiagnosticsAsync();
            };
            diagCard.Controls.Add(recheckBtn);

            ModernButton copyDiagBtn = new ModernButton { Text = "复制报告", Location = new Point(158, 244), Size = new Size(92, 32) };
            copyDiagBtn.Click += (s, e) => { try { Clipboard.SetText(_diagBox.Text); } catch { } };
            diagCard.Controls.Add(copyDiagBtn);

            ModernButton openLogBtn = new ModernButton { Text = "打开日志", Location = new Point(260, 244), Size = new Size(92, 32) };
            openLogBtn.Click += (s, e) =>
            {
                try
                {
                    if (!File.Exists(Logger.LogPath)) Logger.Info("日志已创建。");
                    Process.Start("notepad.exe", "\"" + Logger.LogPath + "\"");
                }
                catch { }
            };
            diagCard.Controls.Add(openLogBtn);

            ModernButton clearCacheBtn = new ModernButton
            {
                Text = "清理缓存",
                Variant = ModernButtonVariant.Danger,
                Location = new Point(448, 244),
                Size = new Size(94, 32)
            };
            clearCacheBtn.Click += (s, e) =>
            {
                long before = _engine.Cache.GetTotalSizeBytes();
                int count = _engine.Cache.ClearAll();
                MessageBox.Show(
                    string.Format("已清理 {0} 项缓存（释放约 {1}）。", count, CacheManager.FormatBytes(before)),
                    "KvmClip",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                RefreshLiveState();
                RunDiagnosticsAsync();
            };
            diagCard.Controls.Add(clearCacheBtn);

            page.Controls.Add(diagCard);
            return page;
        }

        private static Label AddChecklistRow(Control parent, int x, int y, string text)
        {
            Label lbl = new Label
            {
                Text = text,
                Location = new Point(x, y),
                Size = new Size(524, 20),
                Font = Theme.FontBody,
                ForeColor = Theme.TextSecondary,
                BackColor = Color.Transparent
            };
            parent.Controls.Add(lbl);
            return lbl;
        }

        private void OnToggleAutostartOnly(object sender, EventArgs e)
        {
            try
            {
                bool enabled = AutoStartHelper.IsEnabled();
                if (enabled)
                {
                    AutoStartHelper.SetEnabled(false, Application.ExecutablePath, true);
                }
                else
                {
                    string exe = SystemInstaller.IsRunningFromFixedDir(Application.ExecutablePath)
                        ? Application.ExecutablePath
                        : AppConfig.GetDefaultInstallExePath();
                    if (!File.Exists(exe)) exe = Application.ExecutablePath;
                    AutoStartHelper.SetEnabled(true, exe, true);
                }
                RefreshInstallStatusAsync();
            }
            catch (Exception ex)
            {
                MessageBox.Show("修改开机自启失败: " + ex.Message, "KvmClip", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void TriggerOneClickInstall()
        {
            _onboardingBtn.Enabled = false;
            _sysOneClickBtn.Enabled = false;
            string oldText = _sysOneClickBtn.Text;
            _sysOneClickBtn.Text = "正在配置…";

            AppConfig cfg = _engine.Config;
            bool needFw = _installStatus == null || !_installStatus.FirewallTcpOk || !_installStatus.FirewallUdpOk;

            Task.Run(() =>
            {
                OneClickInstallResult res = SystemInstaller.PerformOneClickSetup(
                    Application.ExecutablePath, cfg.TcpPort, cfg.DiscoveryPort, needFw);

                BeginInvoke(new Action(() =>
                {
                    _onboardingBtn.Enabled = true;
                    _sysOneClickBtn.Enabled = true;
                    _sysOneClickBtn.Text = oldText;

                    if (!res.Success)
                    {
                        MessageBox.Show(res.Message, "KvmClip", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return;
                    }

                    if (res.NeedsRelaunch)
                    {
                        MessageBox.Show(res.Message, "KvmClip", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        if (_onRequestRelaunchInstalled != null)
                            _onRequestRelaunchInstalled();
                        return;
                    }

                    MessageBox.Show(res.Message, "KvmClip", MessageBoxButtons.OK,
                        res.FirewallOk ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
                    RefreshInstallStatusAsync();
                    RunDiagnosticsAsync();
                }));
            });
        }

        private void RefreshInstallStatusAsync()
        {
            string exePath = Application.ExecutablePath;
            Task.Run(() =>
            {
                InstallStatus st = SystemInstaller.InspectCurrent(exePath);
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        _installStatus = st;
                        ApplyInstallStatusUi(st);
                    }));
                }
                catch { }
            });
        }

        private void ApplyInstallStatusUi(InstallStatus st)
        {
            if (st == null) return;

            _sysFixedLabel.Text = (st.IsFixedInstall ? "✓ " : "○ ") + "固定目录安装: " +
                (st.IsFixedInstall ? "已部署 (" + st.TargetExePath + ")" : "未部署（当前运行于临时/其他目录）");
            _sysFixedLabel.ForeColor = st.IsFixedInstall ? Theme.SuccessDark : Theme.WarningDark;

            bool autoOk = st.AutostartEnabled && st.AutostartPathValid;
            _sysAutoLabel.Text = (autoOk ? "✓ " : "○ ") + "静默开机自启: " +
                (autoOk ? "已开启（重启无弹窗）" : (st.AutostartEnabled ? "已开启但目标文件失效！" : "未开启"));
            _sysAutoLabel.ForeColor = autoOk ? Theme.SuccessDark : (st.AutostartEnabled ? Theme.Danger : Theme.WarningDark);

            bool fwOk = st.FirewallTcpOk && st.FirewallUdpOk;
            _sysFwLabel.Text = (fwOk ? "✓ " : "○ ") + "专用网络防火墙规则: " +
                (fwOk ? "已放行 TCP/UDP" : "尚未放行（点击下方一键添加）");
            _sysFwLabel.ForeColor = fwOk ? Theme.SuccessDark : Theme.WarningDark;

            _sysToggleAutoBtn.Text = st.AutostartEnabled ? "取消开机自启" : "开启开机自启";
            _sysOneClickBtn.Text = st.IsFullyReady ? "重新校验并修复常驻" : "一键启用常驻并放行防火墙";
            _sysOneClickBtn.Variant = st.IsFullyReady ? ModernButtonVariant.Secondary : ModernButtonVariant.Primary;

            _ovResidentVal.Text = st.IsFullyReady ? "已就绪 · 静默自启" : "待一键配置";
            _ovResidentVal.ForeColor = st.IsFullyReady ? Theme.SuccessDark : Theme.WarningDark;

            _onboardingBanner.Visible = !st.IsFullyReady;
            int heroY = st.IsFullyReady ? 82 : 138;
            int metricY = st.IsFullyReady ? 278 : 326;
            int bottomY = st.IsFullyReady ? 374 : 418;
            int histH = st.IsFullyReady ? 172 : 132;

            Control hero = _pages[0].Controls["HeroCard"];
            if (hero != null) hero.Location = new Point(22, heroY);
            for (int i = 0; i < 3; i++)
            {
                Control mc = _pages[0].Controls["MetricCard" + i];
                if (mc != null) mc.Location = new Point(mc.Location.X, metricY);
            }
            _ovPendingCard.Location = new Point(22, bottomY);
            Control histCard = _pages[0].Controls["OverviewHistoryCard"];
            if (histCard != null)
            {
                histCard.Location = new Point(22, bottomY);
                histCard.Size = new Size(560, histH);
                _ovHistoryList.Size = new Size(532, histH - 46);
            }
            if (!st.IsFullyReady)
            {
                _onboardingLabel.Text = !st.IsFixedInstall
                    ? "当前未安装至固定目录。点右侧按钮可自动部署、自启并放行防火墙。"
                    : (!fwOk ? "防火墙规则尚未放行，可能导致对端连不上本机。" : "尚未开启静默开机自启，点击右侧按钮立即启用。");
            }
        }

        private void RunDiagnosticsAsync()
        {
            if (_diagBox == null) return;
            _diagBox.Text = "正在检测本机网络、防火墙与双机状态…";
            Task.Run(() =>
            {
                string report = BuildDiagnosticsReport();
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        if (_diagBox != null && !_diagBox.IsDisposed)
                            _diagBox.Text = report;
                    }));
                }
                catch { }
            });
        }

        private string BuildDiagnosticsReport()
        {
            AppConfig cfg = _engine.Config;
            PeerInfo peer = _engine.ActivePeer;
            TransportDiagnostics diag = _engine.GetDiagnostics();
            InstallStatus st = SystemInstaller.InspectCurrent(Application.ExecutablePath);
            StringBuilder sb = new StringBuilder();

            sb.AppendLine("=== KvmClip 连接与常驻诊断 (" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + ") ===");
            sb.AppendLine("程序路径: " + st.CurrentExePath + (st.IsFixedInstall ? " [固定目录]" : " [非固定目录]"));
            sb.AppendLine("开机自启: " + (st.AutostartEnabled ? (st.AutostartPathValid ? "已开启且有效" : "路径已失效") : "未开启"));
            sb.AppendLine("配置备份: " + (File.Exists(AppConfig.GetBackupPath(_engine.ConfigPath)) ? "存在 (.bak)" : "无"));
            sb.AppendLine(string.Format("缓存占用: {0} / {1} MB | 历史: {2} 条",
                CacheManager.FormatBytes(_engine.Cache.GetTotalSizeBytes()), cfg.MaxCacheSizeMB, _engine.GetHistory().Count));
            sb.AppendLine();

            sb.AppendLine("--- 双机连接 ---");
            sb.AppendLine(string.Format("本机: {0} | TCP {1} | UDP {2} | 身份锁定: {3}",
                cfg.DeviceName, cfg.TcpPort, cfg.DiscoveryPort, cfg.PinPeerIdentity ? "开" : "关"));
            sb.AppendLine(peer != null && peer.IsOnline
                ? string.Format("[OK] 已连接: {0} ({1}:{2}) {3:0.0}ms", peer.DeviceName, peer.IpAddress, peer.TcpPort, peer.LastRttMs)
                : "[提示] 当前未连接对端");
            if (!string.IsNullOrEmpty(cfg.LastPeerIp))
                sb.AppendLine(string.Format("记忆端点: {0} ({1}:{2})", cfg.LastPeerName, cfg.LastPeerIp, cfg.LastPeerPort));
            if (!string.IsNullOrEmpty(diag.LastDnsResolvedIp))
                sb.AppendLine("主机名解析: " + diag.LastDnsResolvedIp);
            if (diag.LastClockSkewSeconds > 0)
                sb.AppendLine("[错误] 双机时钟偏差约 " + diag.LastClockSkewSeconds + " 秒（超过 5 分钟上限）");
            if (!string.IsNullOrEmpty(diag.LastPinMismatchIp) && (DateTime.UtcNow - diag.LastPinMismatchUtc).TotalMinutes < 10)
                sb.AppendLine("[错误] 发现配对码不一致节点: " + diag.LastPinMismatchIp);
            if (!string.IsNullOrEmpty(diag.LastAuthError))
                sb.AppendLine("[错误] 认证异常: " + diag.LastAuthError);
            if (!string.IsNullOrEmpty(diag.LastConnectError) && (peer == null || !peer.IsOnline))
                sb.AppendLine("[提示] 连接异常: " + diag.LastConnectError);
            sb.AppendLine("广播目标: " + string.Join(", ", diag.BroadcastTargets));
            sb.AppendLine();

            sb.AppendLine("--- 网络与防火墙 ---");
            sb.AppendLine("网络配置文件: " + (string.IsNullOrEmpty(st.NetworkProfileSummary) ? "未知" : st.NetworkProfileSummary));
            if (st.IsNetworkPublic)
                sb.AppendLine("[提示] 存在公用网络(Public)，请将局域网设为专用网络(Private)");
            sb.AppendLine("防火墙 TCP: " + (st.FirewallTcpOk ? "已启用" : "未放行"));
            sb.AppendLine("防火墙 UDP: " + (st.FirewallUdpOk ? "已启用" : "未放行"));
            return sb.ToString();
        }

        #endregion

        #region Helpers & Live Refresh

        private void OnEngineStateChanged()
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(new Action(RefreshLiveState)); }
            catch { }
        }

        private void RefreshLiveState()
        {
            if (IsDisposed) return;
            PeerInfo peer = _engine.ActivePeer;
            bool online = peer != null && peer.IsOnline;
            bool paused = _engine.Paused;
            bool busy = _engine.IsTransferring;

            if (paused)
                _sideStatusPill.SetState("已暂停同步", Theme.Warning, Theme.WarningSoft, Theme.WarningBorder, Theme.WarningDark);
            else if (busy)
                _sideStatusPill.SetState("正在传输…", Theme.Info, Theme.AccentSoft, Theme.AccentBorder, Theme.Accent);
            else if (online)
                _sideStatusPill.SetState("已连接 · " + Truncate(peer.DeviceName, 10), Theme.Success, Theme.SuccessSoft, Theme.SuccessBorder, Theme.SuccessDark);
            else
                _sideStatusPill.SetState("等待对端上线", Theme.Offline, Theme.SubtleBg, Theme.Border, Theme.TextSecondary);

            _ovPauseBtn.Text = paused ? "恢复同步" : "暂停同步";
            _ovPauseBtn.Variant = paused ? ModernButtonVariant.Success : ModernButtonVariant.Secondary;

            SyncMode mode = _engine.Config.GetSyncMode();
            _ovModeVal.Text = mode == SyncMode.RealtimeAll ? "全自动" : (mode == SyncMode.RealtimeSmall_KvmPullFiles ? "混合模式" : "纯 KVM 切换");
            _ovCacheVal.Text = string.Format("{0} / {1} MB",
                CacheManager.FormatBytes(_engine.Cache.GetTotalSizeBytes()),
                _engine.Config.MaxCacheSizeMB);

            PendingOffer offer = _engine.PendingOffer;
            _ovPendingCard.Visible = (offer != null);
            if (offer != null)
            {
                _ovPendingLabel.Text = "待拉取大文件: " + Truncate(offer.Summary, 40);
            }
            Control ovHist = _pages[0].Controls["OverviewHistoryCard"];
            if (ovHist != null)
            {
                ovHist.Visible = (offer == null);
            }

            _bridgeCanvas.Invalidate();
            if (_activeTab == 0 && offer == null) RebuildOverviewHistory();
            if (_activeTab == 3) RebuildHistoryList();
        }

        private static void AddPageHeader(Panel page, string title, string subtitle)
        {
            page.Controls.Add(new Label
            {
                Text = title,
                Location = new Point(22, 16),
                Size = new Size(380, 28),
                Font = Theme.FontTitle,
                ForeColor = Theme.TextPrimary,
                BackColor = Color.Transparent
            });
            page.Controls.Add(new Label
            {
                Text = subtitle,
                Location = new Point(23, 45),
                Size = new Size(440, 20),
                Font = Theme.FontSmall,
                ForeColor = Theme.TextMuted,
                BackColor = Color.Transparent
            });
        }

        private static void AddFieldLabel(Control parent, string text, int x, int y, int width)
        {
            parent.Controls.Add(new Label
            {
                Text = text,
                Location = new Point(x, y),
                Size = new Size(width, 20),
                Font = Theme.FontBody,
                ForeColor = Theme.TextSecondary,
                BackColor = Color.Transparent
            });
        }

        private static string KindBadgeText(string kind)
        {
            if (kind == "image") return "图片";
            if (kind == "files") return "文件";
            return "文本";
        }

        private static Color KindColor(string kind)
        {
            if (kind == "image") return Color.FromArgb(124, 58, 237);
            if (kind == "files") return Theme.WarningDark;
            return Theme.Accent;
        }

        private static Color KindBg(string kind)
        {
            if (kind == "image") return Color.FromArgb(245, 243, 255);
            if (kind == "files") return Theme.WarningSoft;
            return Theme.AccentSoft;
        }

        private static string GetPrimaryLocalIp()
        {
            string fallback = null;
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    string meta = (ni.Name + " " + ni.Description).ToLowerInvariant();
                    bool isVirtual =
                        meta.Contains("vethernet") || meta.Contains("hyper-v") || meta.Contains("wsl") ||
                        meta.Contains("vmware") || meta.Contains("virtualbox") || meta.Contains("clash") ||
                        meta.Contains("mihomo") || meta.Contains("meta") || meta.Contains("wintun") ||
                        meta.Contains("wireguard") || meta.Contains("tailscale") || meta.Contains("zerotier") ||
                        meta.Contains("tap-") || meta.Contains("vpn");

                    foreach (UnicastIPAddressInformation ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        string ip = ua.Address.ToString();
                        if (ip.StartsWith("169.254.", StringComparison.Ordinal)) continue;
                        if (ip.StartsWith("198.18.", StringComparison.Ordinal) || ip.StartsWith("198.19.", StringComparison.Ordinal)) continue;

                        bool isRfc1918 =
                            ip.StartsWith("192.168.", StringComparison.Ordinal) ||
                            ip.StartsWith("10.", StringComparison.Ordinal) ||
                            Is172Private(ip);

                        if (!isVirtual && isRfc1918)
                            return ip;
                        if (fallback == null && !isVirtual)
                            fallback = ip;
                    }
                }
            }
            catch { }
            return fallback ?? "未检测到局域网 IP";
        }

        private static bool Is172Private(string ip)
        {
            if (!ip.StartsWith("172.", StringComparison.Ordinal)) return false;
            string[] parts = ip.Split('.');
            int second;
            if (parts.Length >= 2 && int.TryParse(parts[1], out second))
                return second >= 16 && second <= 31;
            return false;
        }

        private static void OpenFolder(string path)
        {
            try
            {
                if (!Directory.Exists(path)) Directory.CreateDirectory(path);
                Process.Start("explorer.exe", "\"" + path + "\"");
            }
            catch { }
        }

        private static string Truncate(string s, int maxLen)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Length <= maxLen ? s : s.Substring(0, maxLen - 1) + "…";
        }

        private sealed class DoubleBufferedPanel : Panel
        {
            public DoubleBufferedPanel()
            {
                DoubleBuffered = true;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            }
        }

        #endregion
    }
}
