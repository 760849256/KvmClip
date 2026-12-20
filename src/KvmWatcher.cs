using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace KvmClip
{
    public sealed class KvmWatcher : NativeWindow, IDisposable
    {
        private const int WM_DEVICECHANGE = 0x0219;
        private const int DBT_DEVICEARRIVAL = 0x8000;
        private const int DBT_DEVICEREMOVECOMPLETE = 0x8004;
        private const int DBT_DEVTYP_DEVICEINTERFACE = 5;

        private static readonly Guid UsbDeviceClassGuid = new Guid("A5DCBF10-6530-11D2-901F-00C04FB951ED");
        private static readonly Guid HidDeviceClassGuid = new Guid("4D1E55B2-F16F-11CF-88CB-001111000030");

        private static readonly Regex VidPidRegex = new Regex(@"VID_([0-9A-Fa-f]{4})&PID_([0-9A-Fa-f]{4})", RegexOptions.Compiled);

        [StructLayout(LayoutKind.Sequential)]
        private struct DEV_BROADCAST_HDR
        {
            public int dbch_size;
            public int dbch_devicetype;
            public int dbch_reserved;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DEV_BROADCAST_DEVICEINTERFACE
        {
            public int dbcc_size;
            public int dbcc_devicetype;
            public int dbcc_reserved;
            public Guid dbcc_classguid;
            public char dbcc_name;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr RegisterDeviceNotification(IntPtr hRecipient, IntPtr notificationFilter, int flags);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnregisterDeviceNotification(IntPtr handle);

        private IntPtr _usbNotifyHandle;
        private IntPtr _hidNotifyHandle;
        private readonly Timer _debounceTimer;
        private DateTime _lastTriggerUtc = DateTime.MinValue;
        private readonly object _lock = new object();

        private bool _enabled = true;
        private bool _triggerOnAny = false;
        private HashSet<string> _watchedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private bool _learning;
        private bool _disposed;

        public event Action<string> KvmSwitchedIn;
        public event Action<string, bool> UsbDeviceChanged; // (vidPid, isArrival)

        public KvmWatcher()
        {
            _debounceTimer = new Timer();
            _debounceTimer.Interval = 350;
            _debounceTimer.Tick += OnDebounceTick;

            CreateParams cp = new CreateParams();
            cp.Caption = "KvmClip_UsbWatcher";
            cp.Parent = new IntPtr(-3); // HWND_MESSAGE
            CreateHandle(cp);

            _usbNotifyHandle = RegisterInterface(UsbDeviceClassGuid);
            _hidNotifyHandle = RegisterInterface(HidDeviceClassGuid);
            Logger.Info("已注册 USB/HID 热插拔监听 (WM_DEVICECHANGE)。");
        }

        public void Configure(bool enabled, bool triggerOnAny, IEnumerable<string> deviceIds)
        {
            lock (_lock)
            {
                _enabled = enabled;
                _triggerOnAny = triggerOnAny;
                _watchedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (deviceIds != null)
                {
                    foreach (string id in deviceIds)
                    {
                        if (!string.IsNullOrWhiteSpace(id))
                            _watchedIds.Add(id.Trim().ToUpperInvariant());
                    }
                }
            }
        }

        public void SetLearningMode(bool learning)
        {
            lock (_lock)
            {
                _learning = learning;
            }
        }

        private IntPtr RegisterInterface(Guid classGuid)
        {
            DEV_BROADCAST_DEVICEINTERFACE dbi = new DEV_BROADCAST_DEVICEINTERFACE();
            dbi.dbcc_size = Marshal.SizeOf(typeof(DEV_BROADCAST_DEVICEINTERFACE));
            dbi.dbcc_devicetype = DBT_DEVTYP_DEVICEINTERFACE;
            dbi.dbcc_classguid = classGuid;

            IntPtr ptr = Marshal.AllocHGlobal(dbi.dbcc_size);
            try
            {
                Marshal.StructureToPtr(dbi, ptr, false);
                return RegisterDeviceNotification(Handle, ptr, 0);
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_DEVICECHANGE && !_disposed)
            {
                int eventCode = m.WParam.ToInt32();
                if ((eventCode == DBT_DEVICEARRIVAL || eventCode == DBT_DEVICEREMOVECOMPLETE) && m.LParam != IntPtr.Zero)
                {
                    try
                    {
                        DEV_BROADCAST_HDR hdr = (DEV_BROADCAST_HDR)Marshal.PtrToStructure(m.LParam, typeof(DEV_BROADCAST_HDR));
                        if (hdr.dbch_devicetype == DBT_DEVTYP_DEVICEINTERFACE)
                        {
                            int nameOffset = (int)Marshal.OffsetOf(typeof(DEV_BROADCAST_DEVICEINTERFACE), "dbcc_name");
                            IntPtr namePtr = new IntPtr(m.LParam.ToInt64() + nameOffset);
                            string devName = Marshal.PtrToStringUni(namePtr);
                            string vidPid = ExtractVidPid(devName);
                            if (!string.IsNullOrEmpty(vidPid))
                            {
                                bool isArrival = (eventCode == DBT_DEVICEARRIVAL);
                                Logger.Info(string.Format("USB 设备事件: {0} {1}", isArrival ? "接入" : "拔出", vidPid));

                                Action<string, bool> devEvt = UsbDeviceChanged;
                                if (devEvt != null) devEvt(vidPid, isArrival);

                                if (isArrival)
                                {
                                    HandleArrival(vidPid);
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Logger.Warn("解析 USB 事件失败: " + ex.Message);
                    }
                }
            }
            base.WndProc(ref m);
        }

        private string _pendingTriggerId;

        private void HandleArrival(string vidPid)
        {
            bool shouldTrigger = false;
            lock (_lock)
            {
                if (!_enabled || _learning) return;
                if (_watchedIds.Contains(vidPid))
                    shouldTrigger = true;
                else if (_triggerOnAny && _watchedIds.Count == 0)
                    shouldTrigger = true;
            }

            if (shouldTrigger)
            {
                _pendingTriggerId = vidPid;
                _debounceTimer.Stop();
                _debounceTimer.Start();
            }
        }

        private void OnDebounceTick(object sender, EventArgs e)
        {
            _debounceTimer.Stop();
            if ((DateTime.UtcNow - _lastTriggerUtc).TotalSeconds < 2.5)
                return;
            _lastTriggerUtc = DateTime.UtcNow;

            string id = _pendingTriggerId ?? "USB";
            Logger.Info("检测到 KVM 切入事件 (" + id + ")，准备向对端拉取最新剪贴板。");
            Action<string> handler = KvmSwitchedIn;
            if (handler != null) handler(id);
        }

        private static string ExtractVidPid(string devicePath)
        {
            if (string.IsNullOrEmpty(devicePath)) return null;
            Match m = VidPidRegex.Match(devicePath);
            if (!m.Success) return null;
            return ("VID_" + m.Groups[1].Value + "&PID_" + m.Groups[2].Value).ToUpperInvariant();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _debounceTimer.Stop();
            _debounceTimer.Dispose();
            if (_usbNotifyHandle != IntPtr.Zero)
            {
                try { UnregisterDeviceNotification(_usbNotifyHandle); } catch { }
                _usbNotifyHandle = IntPtr.Zero;
            }
            if (_hidNotifyHandle != IntPtr.Zero)
            {
                try { UnregisterDeviceNotification(_hidNotifyHandle); } catch { }
                _hidNotifyHandle = IntPtr.Zero;
            }
            if (Handle != IntPtr.Zero)
            {
                DestroyHandle();
            }
        }
    }
}
