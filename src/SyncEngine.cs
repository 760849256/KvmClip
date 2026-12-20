using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace KvmClip
{
    public sealed class ClipboardHistoryItem
    {
        public string Id { get; set; }
        public string ContentKind { get; set; } // "text", "image", "files"
        public string ContentHash { get; set; }
        public string Summary { get; set; }
        public DateTime TimestampLocal { get; set; }
        public byte[] InlineBytes { get; set; }
        public List<string> TopLevelFilePaths { get; set; }
        public bool InlineTrimmed { get; set; }
    }

    public sealed class SyncEngine : IDisposable
    {
        private AppConfig _config;
        private readonly string _configPath;
        private readonly object _configSaveLock = new object();
        private CacheManager _cache;
        private readonly ClipboardService _clipboard;
        private readonly KvmWatcher _kvmWatcher;
        private readonly LanTransport _transport;

        private readonly object _stateLock = new object();
        private ClipboardSnapshot _localLatest;
        private readonly LinkedList<ClipboardSnapshot> _recentFileOffers = new LinkedList<ClipboardSnapshot>();
        private readonly LinkedList<ClipboardHistoryItem> _history = new LinkedList<ClipboardHistoryItem>();
        private PendingOffer _pendingOffer;
        private string _lastKnownPeerHash;
        private string _lastBatchDirectory;
        private bool _paused;
        private bool _transferring;
        private bool _disposed;

        public event Action StateChanged;
        public event Action<string, string, bool> NotifyUser; // (title, body, isWarning)

        public bool Paused { get { lock (_stateLock) return _paused; } }
        public bool IsTransferring { get { lock (_stateLock) return _transferring; } }
        public AppConfig Config { get { return _config; } }
        public string ConfigPath { get { return _configPath; } }
        public CacheManager Cache { get { return _cache; } }
        public KvmWatcher KvmWatcher { get { return _kvmWatcher; } }
        public string LastBatchDirectory { get { lock (_stateLock) return _lastBatchDirectory; } }

        public PendingOffer PendingOffer
        {
            get
            {
                lock (_stateLock)
                {
                    if (_pendingOffer == null) return null;
                    return new PendingOffer
                    {
                        OfferId = _pendingOffer.OfferId,
                        Summary = _pendingOffer.Summary,
                        TotalSizeBytes = _pendingOffer.TotalSizeBytes,
                        ContentHash = _pendingOffer.ContentHash,
                        Files = _pendingOffer.Files,
                        PeerIp = _pendingOffer.PeerIp,
                        PeerPort = _pendingOffer.PeerPort,
                        ReceivedUtc = _pendingOffer.ReceivedUtc
                    };
                }
            }
        }

        public PeerInfo ActivePeer
        {
            get { return _transport.GetActivePeer(); }
        }

        public SyncEngine(AppConfig config, string configPath, ClipboardService clipboard, KvmWatcher kvmWatcher)
        {
            _config = config.Clone();
            _configPath = configPath;
            _cache = new CacheManager(_config.CacheDirectory, _config.MaxCacheSizeMB);
            _clipboard = clipboard;
            _kvmWatcher = kvmWatcher;

            _clipboard.UpdateLimits(_config.MaxAutoTextMB, _config.MaxAutoImageMB, _config.MaxFilesPerBatch);
            _clipboard.LocalClipboardChanged += OnLocalClipboardChanged;

            _kvmWatcher.Configure(_config.EnableKvmTrigger, _config.TriggerOnAnyUsbDevice, _config.KvmTriggerDevices);
            _kvmWatcher.KvmSwitchedIn += OnKvmSwitchedIn;

            _transport = new LanTransport(
                _config,
                _cache,
                GetLocalLatest,
                FindOfferById,
                OnIncomingClipboardData,
                OnPeerUpdated,
                OnPinMismatch,
                OnTransferActivity);
            _transport.PeerEndpointVerified += OnPeerEndpointVerified;
        }

        public TransportDiagnostics GetDiagnostics()
        {
            return _transport.GetDiagnostics();
        }

        public void OnEnvironmentChanged(string reason)
        {
            if (_disposed) return;
            _transport.RestartDiscoveryAndProbe(reason);
        }

        public List<ClipboardHistoryItem> GetHistory()
        {
            lock (_stateLock)
            {
                return _history.ToList();
            }
        }

        public void RestoreHistoryItem(ClipboardHistoryItem item)
        {
            if (item == null) return;
            if (item.InlineTrimmed)
            {
                RaiseNotify("KvmClip", "该历史图片较大，未在内存中缓存完整数据。", true);
                return;
            }
            bool ok = false;
            if (item.ContentKind == "text")
            {
                string text = Encoding.UTF8.GetString(item.InlineBytes ?? new byte[0]);
                ok = _clipboard.ApplyText(text, item.ContentHash);
            }
            else if (item.ContentKind == "image")
            {
                ok = _clipboard.ApplyImage(item.InlineBytes, item.ContentHash);
            }
            else if (item.ContentKind == "files")
            {
                if (item.TopLevelFilePaths == null || item.TopLevelFilePaths.Count == 0)
                {
                    RaiseNotify("KvmClip", "历史文件记录无效。", true);
                    return;
                }
                bool anyExists = item.TopLevelFilePaths.Any(p => System.IO.File.Exists(p) || System.IO.Directory.Exists(p));
                if (!anyExists)
                {
                    RaiseNotify("KvmClip", "该历史文件缓存已被清理，请在源电脑重新复制。", true);
                    return;
                }
                ok = _clipboard.ApplyFiles(item.TopLevelFilePaths, item.ContentHash);
            }
            if (ok)
                RaiseNotify("已恢复历史剪贴板", item.Summary, false);
        }

        private void AddHistoryItem(ReceivedClipboardData data)
        {
            if (data == null || string.IsNullOrEmpty(data.ContentKind)) return;
            int maxItems = Math.Max(1, _config.HistoryMaxItems);

            bool trimImg = (data.ContentKind == "image" && data.InlineBytes != null && data.InlineBytes.Length > 4 * 1024 * 1024);
            ClipboardHistoryItem entry = new ClipboardHistoryItem
            {
                Id = Guid.NewGuid().ToString("N"),
                ContentKind = data.ContentKind,
                ContentHash = data.ContentHash,
                Summary = data.Summary ?? data.ContentKind,
                TimestampLocal = DateTime.Now,
                InlineBytes = (data.ContentKind == "text" || (data.ContentKind == "image" && !trimImg)) ? data.InlineBytes : null,
                TopLevelFilePaths = (data.TopLevelFilePaths != null) ? new List<string>(data.TopLevelFilePaths) : null,
                InlineTrimmed = trimImg
            };

            lock (_stateLock)
            {
                LinkedListNode<ClipboardHistoryItem> node = _history.First;
                while (node != null)
                {
                    LinkedListNode<ClipboardHistoryItem> next = node.Next;
                    if (!string.IsNullOrEmpty(entry.ContentHash) && node.Value.ContentHash == entry.ContentHash)
                        _history.Remove(node);
                    node = next;
                }

                _history.AddFirst(entry);

                // Keep at most 2 full image blobs in RAM to keep tray footprint tiny.
                int imageCount = 0;
                node = _history.First;
                while (node != null)
                {
                    if (node.Value.ContentKind == "image" && node.Value.InlineBytes != null)
                    {
                        imageCount++;
                        if (imageCount > 2)
                        {
                            node.Value.InlineBytes = null;
                            node.Value.InlineTrimmed = true;
                        }
                    }
                    node = node.Next;
                }

                while (_history.Count > maxItems)
                    _history.RemoveLast();
            }
        }

        private void OnPeerEndpointVerified(PeerInfo peer)
        {
            if (peer == null || string.IsNullOrEmpty(peer.IpAddress)) return;
            Task ignored = Task.Run(() =>
            {
                lock (_configSaveLock)
                {
                    bool changed =
                        _config.LastPeerDeviceId != (peer.DeviceId ?? "") ||
                        _config.LastPeerName != (peer.DeviceName ?? "") ||
                        _config.LastPeerIp != (peer.IpAddress ?? "") ||
                        _config.LastPeerPort != peer.TcpPort;
                    if (!changed) return;

                    _config.LastPeerDeviceId = peer.DeviceId ?? "";
                    _config.LastPeerName = peer.DeviceName ?? "";
                    _config.LastPeerIp = peer.IpAddress ?? "";
                    _config.LastPeerPort = peer.TcpPort;
                    try
                    {
                        _config.Save(_configPath);
                        Logger.Info(string.Format("已记住对端端点: {0} ({1}:{2})", _config.LastPeerName, _config.LastPeerIp, _config.LastPeerPort));
                    }
                    catch (Exception ex)
                    {
                        Logger.Warn("持久化对端端点失败: " + ex.Message);
                    }
                }
            });
            if (ignored == null) { }
        }

        public void Start()
        {
            _clipboard.StartListening();
            _transport.Start();
            // Seed current clipboard locally without pushing so pull works immediately.
            try
            {
                bool excluded;
                ClipboardSnapshot initSnap = _clipboard.CaptureCurrentClipboard(true, out excluded);
                if (initSnap != null && !excluded)
                {
                    RecordLocalSnapshot(initSnap);
                }
            }
            catch { }
            RaiseStateChanged();
        }

        public void ApplyNewConfig(AppConfig newConfig)
        {
            lock (_configSaveLock)
            {
                _config = newConfig.Clone();
                _config.Save(_configPath);
            }
            _cache = new CacheManager(_config.CacheDirectory, _config.MaxCacheSizeMB);
            _clipboard.UpdateLimits(_config.MaxAutoTextMB, _config.MaxAutoImageMB, _config.MaxFilesPerBatch);
            _kvmWatcher.Configure(_config.EnableKvmTrigger, _config.TriggerOnAnyUsbDevice, _config.KvmTriggerDevices);
            _transport.UpdateConfig(_config);
            RaiseStateChanged();
        }

        public void SetSyncMode(SyncMode mode)
        {
            AppConfig updated = _config.Clone();
            updated.SetSyncMode(mode);
            ApplyNewConfig(updated);
        }

        public void TogglePaused()
        {
            bool nowPaused;
            lock (_stateLock)
            {
                _paused = !_paused;
                nowPaused = _paused;
            }
            Logger.Info(nowPaused ? "用户已暂停同步。" : "用户已恢复同步。");
            RaiseStateChanged();
            RaiseNotify("KvmClip", nowPaused ? "已暂停剪贴板跨机同步" : "已恢复剪贴板跨机同步", false);
        }

        public void ClearPendingOffer()
        {
            lock (_stateLock)
            {
                _pendingOffer = null;
            }
            RaiseStateChanged();
        }

        private ClipboardSnapshot GetLocalLatest()
        {
            lock (_stateLock)
            {
                return _localLatest;
            }
        }

        private ClipboardSnapshot FindOfferById(string offerId)
        {
            if (string.IsNullOrEmpty(offerId)) return null;
            lock (_stateLock)
            {
                foreach (ClipboardSnapshot snap in _recentFileOffers)
                {
                    if (snap.ContentHash == offerId)
                        return snap;
                }
                if (_localLatest != null && _localLatest.ContentKind == "files" && _localLatest.ContentHash == offerId)
                    return _localLatest;
            }
            return null;
        }

        private void RecordLocalSnapshot(ClipboardSnapshot snap)
        {
            lock (_stateLock)
            {
                _localLatest = snap;
                if (snap.ContentKind == "files")
                {
                    LinkedListNode<ClipboardSnapshot> node = _recentFileOffers.First;
                    while (node != null)
                    {
                        LinkedListNode<ClipboardSnapshot> next = node.Next;
                        if (node.Value.ContentHash == snap.ContentHash)
                            _recentFileOffers.Remove(node);
                        node = next;
                    }
                    _recentFileOffers.AddFirst(snap);
                    while (_recentFileOffers.Count > 5)
                        _recentFileOffers.RemoveLast();
                }
            }
        }

        private void OnLocalClipboardChanged(ClipboardSnapshot snap)
        {
            if (snap == null) return;
            RecordLocalSnapshot(snap);

            if (Paused) return;
            SyncMode mode = _config.GetSyncMode();
            if (mode == SyncMode.KvmOnly)
            {
                Logger.Info("纯 KVM 模式：已缓存本地变更 (" + snap.Summary + ")，等待切机时被拉取。");
                return;
            }

            if (snap.ContentKind == "files" && mode == SyncMode.RealtimeSmall_KvmPullFiles)
            {
                long limitBytes = (long)_config.AutoFileLimitMB * 1024L * 1024L;
                if (snap.TotalSizeBytes > limitBytes)
                {
                    SendOfferAsync(snap);
                }
                else
                {
                    Logger.Info("文件将在 KVM 切机时按需拉取: " + snap.Summary);
                }
                return;
            }

            PushSnapshotSmartAsync(snap, false);
        }

        public void ForcePushCurrentAsync()
        {
            if (Paused)
            {
                RaiseNotify("KvmClip", "当前处于暂停状态，请先恢复同步。", true);
                return;
            }

            try
            {
                bool excluded;
                ClipboardSnapshot snap = _clipboard.CaptureCurrentClipboard(false, out excluded);
                if (excluded)
                {
                    RaiseNotify("KvmClip", "当前剪贴板内容受安全保护，已跳过推送。", true);
                    return;
                }
                if (snap == null)
                {
                    RaiseNotify("KvmClip", "当前剪贴板没有可同步的文本、图片或文件。", true);
                    return;
                }
                RecordLocalSnapshot(snap);
                PushSnapshotSmartAsync(snap, true);
            }
            catch (Exception ex)
            {
                RaiseNotify("KvmClip", "读取当前剪贴板失败: " + ex.Message, true);
            }
        }

        private void PushSnapshotSmartAsync(ClipboardSnapshot snap, bool isManual)
        {
            long limitBytes = (long)_config.AutoFileLimitMB * 1024L * 1024L;
            if (!isManual && snap.ContentKind == "files" && snap.TotalSizeBytes > limitBytes)
            {
                SendOfferAsync(snap);
                return;
            }

            Task.Run(() =>
            {
                string err;
                bool ok = _transport.PushSnapshot(snap, out err);
                if (ok)
                {
                    Logger.Info("已推送到对端: " + snap.Summary);
                    if (isManual)
                        RaiseNotify("已推送到对端", snap.Summary, false);
                }
                else if (isManual)
                {
                    RaiseNotify("推送失败", err ?? "未知错误", true);
                }
            });
        }

        private void SendOfferAsync(ClipboardSnapshot snap)
        {
            Task.Run(() =>
            {
                string err;
                bool ok = _transport.SendFileOffer(snap, snap.ContentHash, out err);
                if (ok)
                    Logger.Info("已发送大文件待拉取通知: " + snap.Summary);
            });
        }

        private void OnKvmSwitchedIn(string triggerId)
        {
            if (Paused) return;
            Task.Run(() =>
            {
                string lastHash;
                lock (_stateLock) lastHash = _lastKnownPeerHash;
                string err;
                ReceivedClipboardData data = _transport.PullLatest(lastHash, false, out err);
                if (data == null || data.Unchanged)
                {
                    if (!string.IsNullOrEmpty(err))
                        Logger.Warn("KVM 切入拉取失败: " + err);
                    return;
                }
                ApplyReceivedData(data, true);
            });
        }

        public void PullPendingOrLatestAsync(bool preferPendingOffer)
        {
            if (Paused)
            {
                RaiseNotify("KvmClip", "当前处于暂停状态，请先恢复同步。", true);
                return;
            }

            PendingOffer offer = preferPendingOffer ? PendingOffer : null;
            if (offer != null)
            {
                PullOfferAsync(offer);
                return;
            }

            Task.Run(() =>
            {
                RaiseNotify("KvmClip", "正在从对端拉取最新剪贴板…", false);
                string err;
                ReceivedClipboardData data = _transport.PullLatest(string.Empty, true, out err);
                if (data == null)
                {
                    if (!string.IsNullOrEmpty(err))
                        RaiseNotify("拉取失败", err, true);
                    else
                        RaiseNotify("KvmClip", "对端剪贴板当前为空。", false);
                    return;
                }
                if (data.Unchanged)
                {
                    RaiseNotify("KvmClip", "已是最新剪贴板内容。", false);
                    return;
                }
                ApplyReceivedData(data, true);
            });
        }

        public void PullOfferAsync(PendingOffer offer)
        {
            if (offer == null) return;
            Task.Run(() =>
            {
                RaiseNotify("正在拉取大文件", offer.Summary, false);
                string err;
                ReceivedClipboardData data = _transport.PullOffer(offer, out err);
                if (data == null)
                {
                    RaiseNotify("拉取大文件失败", err ?? "未知错误", true);
                    return;
                }
                lock (_stateLock)
                {
                    if (_pendingOffer != null && _pendingOffer.OfferId == offer.OfferId)
                        _pendingOffer = null;
                }
                RaiseStateChanged();
                ApplyReceivedData(data, true);
            });
        }

        private void OnIncomingClipboardData(ReceivedClipboardData data)
        {
            if (Paused || data == null) return;
            ApplyReceivedData(data, false);
        }

        private void ApplyReceivedData(ReceivedClipboardData data, bool alwaysNotifyFiles)
        {
            if (data.OfferOnly != null)
            {
                lock (_stateLock)
                {
                    _pendingOffer = data.OfferOnly;
                }
                RaiseStateChanged();
                RaiseNotify(
                    "收到大文件通知（未自动下载）",
                    data.OfferOnly.Summary + " — 按 Ctrl+Alt+V 或点击托盘菜单拉取",
                    false);
                return;
            }

            bool applied = false;
            if (data.ContentKind == "text")
            {
                string text = Encoding.UTF8.GetString(data.InlineBytes ?? new byte[0]);
                applied = _clipboard.ApplyText(text, data.ContentHash);
            }
            else if (data.ContentKind == "image")
            {
                applied = _clipboard.ApplyImage(data.InlineBytes, data.ContentHash);
            }
            else if (data.ContentKind == "files")
            {
                applied = _clipboard.ApplyFiles(data.TopLevelFilePaths, data.ContentHash);
                if (applied && !string.IsNullOrEmpty(data.BatchDirectory))
                {
                    lock (_stateLock)
                    {
                        _lastBatchDirectory = data.BatchDirectory;
                    }
                }
            }

            if (applied)
            {
                AddHistoryItem(data);
                lock (_stateLock)
                {
                    _lastKnownPeerHash = data.ContentHash;
                    if (_pendingOffer != null && _pendingOffer.ContentHash == data.ContentHash)
                        _pendingOffer = null;
                }
                Logger.Info("已同步对端剪贴板: " + data.Summary);
                RaiseStateChanged();
                if ((data.ContentKind == "files" && (_config.EnableNotifications || alwaysNotifyFiles)) ||
                    (alwaysNotifyFiles && _config.EnableNotifications))
                {
                    RaiseNotify("已收到剪贴板 — 可直接 Ctrl+V", data.Summary, false);
                }
            }
        }

        private void OnPeerUpdated(PeerInfo peer)
        {
            RaiseStateChanged();
        }

        private void OnPinMismatch(string remoteIp)
        {
            Logger.Warn("发现同局域网 KvmClip 设备但配对码不一致: " + remoteIp);
            RaiseNotify("配对码不一致", "检测到 " + remoteIp + " 也在运行 KvmClip，但配对码不同，请在设置中保持一致。", true);
        }

        private void OnTransferActivity(bool active)
        {
            lock (_stateLock)
            {
                _transferring = active;
            }
            RaiseStateChanged();
        }

        private void RaiseStateChanged()
        {
            Action handler = StateChanged;
            if (handler != null) handler();
        }

        private void RaiseNotify(string title, string body, bool isWarning)
        {
            if (!_config.EnableNotifications && !isWarning) return;
            Action<string, string, bool> handler = NotifyUser;
            if (handler != null) handler(title, body, isWarning);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _clipboard.LocalClipboardChanged -= OnLocalClipboardChanged;
            _kvmWatcher.KvmSwitchedIn -= OnKvmSwitchedIn;
            _transport.PeerEndpointVerified -= OnPeerEndpointVerified;
            _transport.Dispose();
        }
    }
}
