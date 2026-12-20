using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace KvmClip
{
    public sealed class PeerInfo
    {
        public string DeviceId { get; set; }
        public string DeviceName { get; set; }
        public string IpAddress { get; set; }
        public int TcpPort { get; set; }
        public DateTime LastSeenUtc { get; set; }
        public double LastRttMs { get; set; }
        public bool IsOnline
        {
            get { return (DateTime.UtcNow - LastSeenUtc).TotalSeconds < 18; }
        }
    }

    public sealed class PendingOffer
    {
        public string OfferId { get; set; }
        public string Summary { get; set; }
        public long TotalSizeBytes { get; set; }
        public string ContentHash { get; set; }
        public List<FileEntryInfo> Files { get; set; }
        public string PeerIp { get; set; }
        public int PeerPort { get; set; }
        public DateTime ReceivedUtc { get; set; }
    }

    public sealed class ReceivedClipboardData
    {
        public string ContentKind { get; set; }
        public string ContentHash { get; set; }
        public string Summary { get; set; }
        public byte[] InlineBytes { get; set; }
        public List<string> TopLevelFilePaths { get; set; }
        public string BatchDirectory { get; set; }
        public PendingOffer OfferOnly { get; set; }
        public bool Unchanged { get; set; }
    }

    public sealed class TransportDiagnostics
    {
        public string LastAuthError { get; set; }
        public long LastClockSkewSeconds { get; set; }
        public string LastPinMismatchIp { get; set; }
        public DateTime LastPinMismatchUtc { get; set; }
        public DateTime LastPingOkUtc { get; set; }
        public DateTime LastDiscoverySeenUtc { get; set; }
        public string LastConnectTarget { get; set; }
        public string LastDnsResolvedIp { get; set; }
        public string LastConnectError { get; set; }
        public List<string> BroadcastTargets { get; set; }

        public TransportDiagnostics()
        {
            BroadcastTargets = new List<string>();
        }
    }

    public sealed class LanTransport : IDisposable
    {
        private AppConfig _config;
        private KeyMaterial _keys;
        private readonly CacheManager _cache;
        private readonly Func<ClipboardSnapshot> _getLocalLatest;
        private readonly Func<string, ClipboardSnapshot> _findOfferById;
        private readonly Action<ReceivedClipboardData> _onIncomingData;
        private readonly Action<PeerInfo> _onPeerUpdated;
        private readonly Action<string> _onPinMismatchDetected;
        private readonly Action<bool> _onTransferActivity;

        private readonly object _lifecycleLock = new object();
        private readonly object _diagLock = new object();
        private TcpListener _tcpListener;
        private UdpClient _udpReceiver;
        private CancellationTokenSource _cts;
        private CancellationTokenSource _udpCts;
        private readonly object _peerLock = new object();
        private PeerInfo _activePeer;
        private DateTime _lastPinMismatchWarnUtc = DateTime.MinValue;
        private DateTime _lastDnsProbeUtc = DateTime.MinValue;
        private string _lastDnsResolvedIp = string.Empty;
        private string _lastAuthError = string.Empty;
        private long _lastClockSkewSeconds;
        private string _lastPinMismatchIp = string.Empty;
        private DateTime _lastPinMismatchUtc = DateTime.MinValue;
        private DateTime _lastPingOkUtc = DateTime.MinValue;
        private DateTime _lastDiscoverySeenUtc = DateTime.MinValue;
        private string _lastConnectTarget = string.Empty;
        private string _lastConnectError = string.Empty;
        private bool _disposed;

        public LanTransport(
            AppConfig config,
            CacheManager cache,
            Func<ClipboardSnapshot> getLocalLatest,
            Func<string, ClipboardSnapshot> findOfferById,
            Action<ReceivedClipboardData> onIncomingData,
            Action<PeerInfo> onPeerUpdated,
            Action<string> onPinMismatchDetected,
            Action<bool> onTransferActivity)
        {
            _config = config.Clone();
            _keys = KeyMaterial.FromPin(_config.RoomPin);
            _cache = cache;
            _getLocalLatest = getLocalLatest;
            _findOfferById = findOfferById;
            _onIncomingData = onIncomingData;
            _onPeerUpdated = onPeerUpdated;
            _onPinMismatchDetected = onPinMismatchDetected;
            _onTransferActivity = onTransferActivity;
        }

        public PeerInfo GetActivePeer()
        {
            lock (_peerLock)
            {
                if (_activePeer == null) return null;
                return new PeerInfo
                {
                    DeviceId = _activePeer.DeviceId,
                    DeviceName = _activePeer.DeviceName,
                    IpAddress = _activePeer.IpAddress,
                    TcpPort = _activePeer.TcpPort,
                    LastSeenUtc = _activePeer.LastSeenUtc,
                    LastRttMs = _activePeer.LastRttMs
                };
            }
        }

        public TransportDiagnostics GetDiagnostics()
        {
            List<string> bcasts = new List<string>();
            foreach (IPAddress ip in GetBroadcastTargets())
                bcasts.Add(ip.ToString());

            lock (_diagLock)
            {
                return new TransportDiagnostics
                {
                    LastAuthError = _lastAuthError,
                    LastClockSkewSeconds = _lastClockSkewSeconds,
                    LastPinMismatchIp = _lastPinMismatchIp,
                    LastPinMismatchUtc = _lastPinMismatchUtc,
                    LastPingOkUtc = _lastPingOkUtc,
                    LastDiscoverySeenUtc = _lastDiscoverySeenUtc,
                    LastConnectTarget = _lastConnectTarget,
                    LastDnsResolvedIp = _lastDnsResolvedIp,
                    LastConnectError = _lastConnectError,
                    BroadcastTargets = bcasts
                };
            }
        }

        public void Start()
        {
            lock (_lifecycleLock)
            {
                Stop();
                _cts = new CancellationTokenSource();
                CancellationToken token = _cts.Token;

                // Start TCP server (no admin privileges needed!)
                IPAddress bindAddr = _config.IsLoopbackMode ? IPAddress.Loopback : IPAddress.Any;
                _tcpListener = new TcpListener(bindAddr, _config.TcpPort);
                _tcpListener.Start(16);
                Logger.Info(string.Format("TCP 服务已启动: {0}:{1}", bindAddr, _config.TcpPort));

                Task ignoredAccept = Task.Run(() => AcceptLoopAsync(token));
                if (ignoredAccept == null) { }

                // Register manual peer or last known peer placeholder immediately.
                SeedFallbackPeer();

                if (_config.EnableDiscovery && !_config.IsLoopbackMode)
                {
                    StartUdpDiscoveryLocked();
                }

                Task ignoredPing = Task.Run(() => KeepAlivePingLoopAsync(token));
                if (ignoredPing == null) { }
            }
        }

        public void RestartDiscoveryAndProbe(string reason)
        {
            Logger.Info("检测到 " + reason + "，正在刷新局域网发现并重连对端…");
            lock (_lifecycleLock)
            {
                if (_disposed || _cts == null || _cts.IsCancellationRequested)
                    return;
                if (_config.EnableDiscovery && !_config.IsLoopbackMode)
                {
                    StopUdpDiscoveryLocked();
                    StartUdpDiscoveryLocked();
                }
            }
            Task ignored = Task.Run(() =>
            {
                SendSingleBroadcastBeacon();
                ProbeFallbackCandidates();
            });
            if (ignored == null) { }
        }

        public void UpdateConfig(AppConfig newConfig)
        {
            _config = newConfig.Clone();
            _keys = KeyMaterial.FromPin(_config.RoomPin);
            lock (_peerLock)
            {
                _activePeer = null;
            }
            lock (_diagLock)
            {
                _lastAuthError = string.Empty;
                _lastClockSkewSeconds = 0;
                _lastConnectError = string.Empty;
                _lastDnsProbeUtc = DateTime.MinValue;
            }
            Start();
        }

        private void SeedFallbackPeer()
        {
            if (!string.IsNullOrEmpty(_config.PeerAddress))
            {
                UpdatePeer(new PeerInfo
                {
                    DeviceId = "manual",
                    DeviceName = _config.PeerAddress,
                    IpAddress = _config.PeerAddress,
                    TcpPort = _config.EffectivePeerPort(),
                    LastSeenUtc = DateTime.MinValue
                }, false);
            }
            else if (!string.IsNullOrEmpty(_config.LastPeerIp))
            {
                UpdatePeer(new PeerInfo
                {
                    DeviceId = string.IsNullOrEmpty(_config.LastPeerDeviceId) ? "cached" : _config.LastPeerDeviceId,
                    DeviceName = string.IsNullOrEmpty(_config.LastPeerName) ? _config.LastPeerIp : _config.LastPeerName,
                    IpAddress = _config.LastPeerIp,
                    TcpPort = _config.LastPeerPort > 0 ? _config.LastPeerPort : _config.TcpPort,
                    LastSeenUtc = DateTime.MinValue
                }, false);
            }
        }

        private void StopUdpDiscoveryLocked()
        {
            if (_udpCts != null)
            {
                try { _udpCts.Cancel(); } catch { }
                try { _udpCts.Dispose(); } catch { }
                _udpCts = null;
            }
            if (_udpReceiver != null)
            {
                try { _udpReceiver.Close(); } catch { }
                _udpReceiver = null;
            }
        }

        private void StartUdpDiscoveryLocked()
        {
            try
            {
                _udpCts = new CancellationTokenSource();
                CancellationToken udpToken = _udpCts.Token;
                _udpReceiver = new UdpClient();
                _udpReceiver.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _udpReceiver.Client.Bind(new IPEndPoint(IPAddress.Any, _config.DiscoveryPort));
                _udpReceiver.EnableBroadcast = true;
                Logger.Info("UDP 局域网发现已启动，端口: " + _config.DiscoveryPort);

                Task ignoredRx = Task.Run(() => UdpReceiveLoopAsync(udpToken));
                Task ignoredTx = Task.Run(() => UdpBroadcastLoopAsync(udpToken));
                if (ignoredRx == null || ignoredTx == null) { }
            }
            catch (Exception ex)
            {
                Logger.Warn("启动 UDP 发现失败（可改用手动填写对端 IP）: " + ex.Message);
            }
        }

        private async Task UdpReceiveLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                bool shouldDelay = false;
                try
                {
                    UdpReceiveResult res = await _udpReceiver.ReceiveAsync().ConfigureAwait(false);
                    DiscoveryBeacon beacon;
                    bool isKvmPacket;
                    bool pinMatched;
                    bool decoded = DiscoveryBeacon.TryDecode(res.Buffer, _keys, out beacon, out isKvmPacket, out pinMatched);
                    if (isKvmPacket && !pinMatched)
                    {
                        string badIp = res.RemoteEndPoint.Address.ToString();
                        lock (_diagLock)
                        {
                            _lastPinMismatchIp = badIp;
                            _lastPinMismatchUtc = DateTime.UtcNow;
                        }
                        if ((DateTime.UtcNow - _lastPinMismatchWarnUtc).TotalSeconds > 30)
                        {
                            _lastPinMismatchWarnUtc = DateTime.UtcNow;
                            Action<string> warn = _onPinMismatchDetected;
                            if (warn != null) warn(badIp);
                        }
                        continue;
                    }
                    if (!decoded || beacon == null)
                        continue;
                    if (string.Equals(beacon.DeviceId, _config.DeviceId, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!IsPeerDeviceAllowed(beacon.DeviceId))
                    {
                        Logger.Warn("已启用对端身份锁定，忽略未信任设备广播: " + beacon.DeviceName + " (" + beacon.DeviceId + ")");
                        continue;
                    }

                    lock (_diagLock)
                    {
                        _lastDiscoverySeenUtc = DateTime.UtcNow;
                    }

                    string peerIp = res.RemoteEndPoint.Address.ToString();
                    PeerInfo peer = new PeerInfo
                    {
                        DeviceId = beacon.DeviceId,
                        DeviceName = beacon.DeviceName,
                        IpAddress = peerIp,
                        TcpPort = beacon.TcpPort,
                        LastSeenUtc = DateTime.UtcNow
                    };
                    UpdatePeer(peer, false);
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception)
                {
                    if (token.IsCancellationRequested) break;
                    shouldDelay = true;
                }
                if (shouldDelay)
                {
                    try { await Task.Delay(500, token).ConfigureAwait(false); }
                    catch { break; }
                }
            }
        }

        private async Task UdpBroadcastLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                SendSingleBroadcastBeacon();
                try
                {
                    await Task.Delay(3000, token).ConfigureAwait(false);
                }
                catch { break; }
            }
        }

        private void SendSingleBroadcastBeacon()
        {
            try
            {
                DiscoveryBeacon beacon = new DiscoveryBeacon
                {
                    DeviceId = _config.DeviceId,
                    DeviceName = _config.DeviceName,
                    TcpPort = _config.TcpPort
                };
                byte[] payload = beacon.EncodeSigned(_keys);
                List<IPAddress> targets = GetBroadcastTargets();
                using (UdpClient sender = new UdpClient())
                {
                    sender.EnableBroadcast = true;
                    foreach (IPAddress ip in targets)
                    {
                        try
                        {
                            sender.Send(payload, payload.Length, new IPEndPoint(ip, _config.DiscoveryPort));
                        }
                        catch { }
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Warn("UDP 广播异常: " + ex.Message);
            }
        }

        private async Task KeepAlivePingLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    ProbeFallbackCandidates();
                }
                catch { }

                try
                {
                    await Task.Delay(5000, token).ConfigureAwait(false);
                }
                catch { break; }
            }
        }

        private void ProbeFallbackCandidates()
        {
            List<KeyValuePair<string, int>> candidates = new List<KeyValuePair<string, int>>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            PeerInfo active = GetActivePeer();
            if (active != null && !string.IsNullOrEmpty(active.IpAddress))
            {
                AddCandidate(candidates, seen, active.IpAddress, active.TcpPort);
            }
            if (!string.IsNullOrEmpty(_config.PeerAddress))
            {
                AddCandidate(candidates, seen, _config.PeerAddress, _config.EffectivePeerPort());
            }
            if (!string.IsNullOrEmpty(_config.LastPeerIp))
            {
                AddCandidate(candidates, seen, _config.LastPeerIp,
                    _config.LastPeerPort > 0 ? _config.LastPeerPort : _config.TcpPort);
            }

            // Try hitting current/manual/cached IPs first.
            foreach (KeyValuePair<string, int> cand in candidates)
            {
                if (PingPeer(cand.Key, cand.Value))
                    return;
            }

            // Fallback: resolve last known peer hostname (handles DHCP IP drift when UDP broadcast is blocked).
            if (!_config.IsLoopbackMode &&
                !string.IsNullOrEmpty(_config.LastPeerName) &&
                !string.Equals(_config.LastPeerName, _config.DeviceName, StringComparison.OrdinalIgnoreCase) &&
                (DateTime.UtcNow - _lastDnsProbeUtc).TotalSeconds >= 20)
            {
                _lastDnsProbeUtc = DateTime.UtcNow;
                IPAddress ipCheck;
                if (!IPAddress.TryParse(_config.LastPeerName, out ipCheck))
                {
                    try
                    {
                        IPAddress[] addrs = Dns.GetHostAddresses(_config.LastPeerName);
                        int fallbackPort = _config.LastPeerPort > 0 ? _config.LastPeerPort : _config.TcpPort;
                        foreach (IPAddress addr in addrs)
                        {
                            if (addr.AddressFamily != AddressFamily.InterNetwork) continue;
                            string ipStr = addr.ToString();
                            lock (_diagLock) { _lastDnsResolvedIp = ipStr; }
                            if (!seen.Add(ipStr + ":" + fallbackPort)) continue;
                            if (PingPeer(ipStr, fallbackPort))
                            {
                                Logger.Info("通过主机名解析成功重连对端: " + _config.LastPeerName + " -> " + ipStr);
                                return;
                            }
                        }
                    }
                    catch { }
                }
            }
        }

        private static void AddCandidate(List<KeyValuePair<string, int>> list, HashSet<string> seen, string ip, int port)
        {
            if (string.IsNullOrWhiteSpace(ip) || port <= 0) return;
            string key = ip.Trim() + ":" + port;
            if (seen.Add(key))
                list.Add(new KeyValuePair<string, int>(ip.Trim(), port));
        }

        private bool IsPeerDeviceAllowed(string deviceId)
        {
            if (!_config.PinPeerIdentity) return true;
            if (string.IsNullOrEmpty(_config.LastPeerDeviceId)) return true;
            if (string.IsNullOrEmpty(deviceId)) return false;
            return string.Equals(_config.LastPeerDeviceId, deviceId, StringComparison.OrdinalIgnoreCase);
        }

        private async Task AcceptLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                bool shouldDelay = false;
                try
                {
                    TcpClient client = await _tcpListener.AcceptTcpClientAsync().ConfigureAwait(false);
                    Task ignored = Task.Run(() => HandleIncomingClient(client));
                    if (ignored == null) { }
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (SocketException)
                {
                    if (token.IsCancellationRequested) break;
                    shouldDelay = true;
                }
                catch (Exception ex)
                {
                    Logger.Warn("Accept 异常: " + ex.Message);
                }
                if (shouldDelay)
                {
                    try { await Task.Delay(200, token).ConfigureAwait(false); }
                    catch { break; }
                }
            }
        }

        private void HandleIncomingClient(TcpClient client)
        {
            try
            {
                client.NoDelay = true;
                client.ReceiveTimeout = 60000;
                client.SendTimeout = 60000;
                IPEndPoint remote = client.Client.RemoteEndPoint as IPEndPoint;
                string remoteIp = remote != null ? remote.Address.ToString() : "unknown";

                using (client)
                using (NetworkStream stream = client.GetStream())
                {
                    EncryptedSession session = EncryptedSession.PerformServerHandshake(stream, _keys);
                    ProtocolMessage req = session.ReceiveJson();
                    if (req == null) return;

                    if (!string.IsNullOrEmpty(req.DeviceId) && !IsPeerDeviceAllowed(req.DeviceId))
                    {
                        Logger.Warn("已启用对端身份锁定，拒绝未信任设备 TCP 连接: " + req.DeviceName + " (" + req.DeviceId + ")");
                        session.SendJson(new ProtocolMessage { Type = "ERROR", Status = "untrusted_peer", Message = "对端设备指纹未受信任" });
                        return;
                    }

                    if (string.Equals(req.Type, "PING", StringComparison.Ordinal))
                    {
                        if (!string.IsNullOrEmpty(req.DeviceId) && req.DeviceId != _config.DeviceId)
                        {
                            UpdatePeer(new PeerInfo
                            {
                                DeviceId = req.DeviceId,
                                DeviceName = req.DeviceName ?? remoteIp,
                                IpAddress = remoteIp,
                                TcpPort = req.Sequence > 0 ? (int)req.Sequence : _config.TcpPort,
                                LastSeenUtc = DateTime.UtcNow
                            }, true);
                        }
                        session.SendJson(new ProtocolMessage
                        {
                            Type = "PONG",
                            Status = "ok",
                            DeviceId = _config.DeviceId,
                            DeviceName = _config.DeviceName
                        });
                    }
                    else if (string.Equals(req.Type, "PUSH_CLIP", StringComparison.Ordinal))
                    {
                        NotifyTransfer(true);
                        try
                        {
                            ReceivedClipboardData data = ReceivePayload(session, req, remoteIp);
                            session.SendJson(new ProtocolMessage { Type = "ACK", Status = "ok" });
                            if (data != null && _onIncomingData != null)
                            {
                                _onIncomingData(data);
                            }
                        }
                        finally
                        {
                            NotifyTransfer(false);
                        }
                    }
                    else if (string.Equals(req.Type, "FILE_OFFER", StringComparison.Ordinal))
                    {
                        int peerPort = req.Sequence > 0 ? (int)req.Sequence : _config.TcpPort;
                        PendingOffer offer = new PendingOffer
                        {
                            OfferId = req.OfferId,
                            Summary = req.Summary,
                            TotalSizeBytes = req.PayloadSize,
                            ContentHash = req.ContentHash,
                            Files = req.Files ?? new List<FileEntryInfo>(),
                            PeerIp = remoteIp,
                            PeerPort = peerPort,
                            ReceivedUtc = DateTime.UtcNow
                        };
                        session.SendJson(new ProtocolMessage { Type = "ACK", Status = "ok" });
                        if (_onIncomingData != null)
                        {
                            _onIncomingData(new ReceivedClipboardData { OfferOnly = offer });
                        }
                    }
                    else if (string.Equals(req.Type, "PULL_LATEST", StringComparison.Ordinal))
                    {
                        NotifyTransfer(true);
                        try
                        {
                            ServeLatest(session, req);
                        }
                        finally
                        {
                            NotifyTransfer(false);
                        }
                    }
                    else if (string.Equals(req.Type, "PULL_FILES", StringComparison.Ordinal))
                    {
                        NotifyTransfer(true);
                        try
                        {
                            ServeOffer(session, req.OfferId);
                        }
                        finally
                        {
                            NotifyTransfer(false);
                        }
                    }
                    else
                    {
                        session.SendJson(new ProtocolMessage { Type = "ERROR", Status = "unknown_cmd", Message = "未知命令" });
                    }
                }
            }
            catch (ClockSkewException ex)
            {
                lock (_diagLock)
                {
                    _lastClockSkewSeconds = ex.SkewSeconds;
                    _lastAuthError = ex.Message;
                }
                Logger.Warn("时钟偏差拒绝连接: " + ex.Message);
            }
            catch (UnauthorizedAccessException ex)
            {
                lock (_diagLock)
                {
                    _lastAuthError = ex.Message;
                }
                Logger.Warn("拒绝未授权连接: " + ex.Message);
            }
            catch (Exception ex)
            {
                Logger.Warn("处理对端请求失败: " + ex.Message);
            }
        }

        private void ServeLatest(EncryptedSession session, ProtocolMessage req)
        {
            ClipboardSnapshot latest = _getLocalLatest != null ? _getLocalLatest() : null;
            if (latest == null)
            {
                session.SendJson(new ProtocolMessage
                {
                    Type = "LATEST_RESP",
                    Status = "empty",
                    ContentKind = "none"
                });
                return;
            }

            if (!string.IsNullOrEmpty(req.LastKnownHash) && latest.ContentHash == req.LastKnownHash)
            {
                session.SendJson(new ProtocolMessage
                {
                    Type = "LATEST_RESP",
                    Status = "unchanged",
                    ContentKind = latest.ContentKind,
                    ContentHash = latest.ContentHash
                });
                return;
            }

            long limitBytes = (long)_config.AutoFileLimitMB * 1024L * 1024L;
            bool offerOnly = latest.ContentKind == "files" && !req.AllowLargeFiles && latest.TotalSizeBytes > limitBytes;
            if (offerOnly)
            {
                session.SendJson(new ProtocolMessage
                {
                    Type = "LATEST_RESP",
                    Status = "ok",
                    DeviceId = _config.DeviceId,
                    DeviceName = _config.DeviceName,
                    ContentKind = "files",
                    ContentHash = latest.ContentHash,
                    OfferId = latest.ContentHash,
                    Sequence = _config.TcpPort,
                    PayloadSize = latest.TotalSizeBytes,
                    Summary = latest.Summary,
                    IsOfferOnly = true,
                    Files = latest.Files
                });
                return;
            }

            ProtocolMessage resp = new ProtocolMessage
            {
                Type = "LATEST_RESP",
                Status = "ok",
                DeviceId = _config.DeviceId,
                DeviceName = _config.DeviceName,
                ContentKind = latest.ContentKind,
                ContentHash = latest.ContentHash,
                PayloadSize = latest.TotalSizeBytes,
                Summary = latest.Summary,
                IsOfferOnly = false,
                Files = latest.Files
            };
            session.SendJson(resp);
            SendSnapshotData(session, latest);
        }

        private void ServeOffer(EncryptedSession session, string offerId)
        {
            ClipboardSnapshot snap = _findOfferById != null ? _findOfferById(offerId) : null;
            if (snap == null || snap.ContentKind != "files")
            {
                session.SendJson(new ProtocolMessage
                {
                    Type = "OFFER_RESP",
                    Status = "not_found",
                    Message = "源文件记录已过期或不存在，请在源电脑重新复制。"
                });
                return;
            }

            foreach (FileEntryInfo entry in snap.Files)
            {
                if (entry.IsDir) continue;
                string src;
                if (!snap.LocalSourceMap.TryGetValue(entry.RelPath, out src) || !File.Exists(src))
                {
                    session.SendJson(new ProtocolMessage
                    {
                        Type = "OFFER_RESP",
                        Status = "missing_file",
                        Message = "源文件已被移动或删除: " + entry.RelPath
                    });
                    return;
                }
            }

            session.SendJson(new ProtocolMessage
            {
                Type = "OFFER_RESP",
                Status = "ok",
                DeviceId = _config.DeviceId,
                DeviceName = _config.DeviceName,
                ContentKind = "files",
                ContentHash = snap.ContentHash,
                PayloadSize = snap.TotalSizeBytes,
                Summary = snap.Summary,
                Files = snap.Files
            });
            SendSnapshotData(session, snap);
        }

        private void SendSnapshotData(EncryptedSession session, ClipboardSnapshot snap)
        {
            if (snap.ContentKind == "text" || snap.ContentKind == "image")
            {
                session.SendBinaryBytes(snap.InlineBytes ?? new byte[0]);
            }
            else if (snap.ContentKind == "files")
            {
                foreach (FileEntryInfo entry in snap.Files)
                {
                    if (entry.IsDir) continue;
                    string fullPath = snap.LocalSourceMap[entry.RelPath];
                    using (FileStream fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        session.SendStream(fs, entry.Size, null);
                    }
                }
            }
        }

        private ReceivedClipboardData ReceivePayload(EncryptedSession session, ProtocolMessage meta, string remoteIp)
        {
            if (meta.IsOfferOnly && meta.ContentKind == "files")
            {
                return new ReceivedClipboardData
                {
                    OfferOnly = new PendingOffer
                    {
                        OfferId = string.IsNullOrEmpty(meta.OfferId) ? meta.ContentHash : meta.OfferId,
                        Summary = meta.Summary,
                        TotalSizeBytes = meta.PayloadSize,
                        ContentHash = meta.ContentHash,
                        Files = meta.Files ?? new List<FileEntryInfo>(),
                        PeerIp = remoteIp,
                        PeerPort = meta.Sequence > 0 ? (int)meta.Sequence : _config.TcpPort,
                        ReceivedUtc = DateTime.UtcNow
                    }
                };
            }

            if (meta.ContentKind == "text" || meta.ContentKind == "image")
            {
                byte[] bytes = session.ReceiveBinaryBytes(meta.PayloadSize);
                return new ReceivedClipboardData
                {
                    ContentKind = meta.ContentKind,
                    ContentHash = meta.ContentHash,
                    Summary = meta.Summary,
                    InlineBytes = bytes
                };
            }

            if (meta.ContentKind == "files")
            {
                string batchDir = _cache.CreateBatchDirectory("clip");
                try
                {
                    HashSet<string> topNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    List<FileEntryInfo> files = meta.Files ?? new List<FileEntryInfo>();
                    foreach (FileEntryInfo entry in files)
                    {
                        string target = _cache.ResolveSafePath(batchDir, entry.RelPath);
                        if (!string.IsNullOrEmpty(entry.TopLevelName))
                            topNames.Add(entry.TopLevelName);

                        if (entry.IsDir)
                        {
                            Directory.CreateDirectory(target);
                        }
                        else
                        {
                            string parent = Path.GetDirectoryName(target);
                            if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent))
                                Directory.CreateDirectory(parent);

                            using (FileStream fs = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
                            {
                                session.ReceiveStream(fs, entry.Size, null);
                            }
                            if (entry.LastWriteUtcTicks > 0)
                            {
                                try { File.SetLastWriteTimeUtc(target, new DateTime(entry.LastWriteUtcTicks, DateTimeKind.Utc)); }
                                catch { }
                            }
                        }
                    }

                    List<string> topPaths = new List<string>();
                    foreach (string top in topNames)
                    {
                        string p = _cache.ResolveSafePath(batchDir, top);
                        if (File.Exists(p) || Directory.Exists(p))
                            topPaths.Add(p);
                    }
                    if (topPaths.Count == 0)
                    {
                        foreach (string d in Directory.GetDirectories(batchDir)) topPaths.Add(d);
                        foreach (string f in Directory.GetFiles(batchDir)) topPaths.Add(f);
                    }

                    _cache.CleanupOldBatches(batchDir);

                    return new ReceivedClipboardData
                    {
                        ContentKind = "files",
                        ContentHash = meta.ContentHash,
                        Summary = meta.Summary,
                        BatchDirectory = batchDir,
                        TopLevelFilePaths = topPaths
                    };
                }
                catch
                {
                    try { Directory.Delete(batchDir, true); } catch { }
                    throw;
                }
            }

            return null;
        }

        public bool PingPeer(string ip, int port)
        {
            lock (_diagLock) { _lastConnectTarget = ip + ":" + port; }
            try
            {
                Stopwatch sw = Stopwatch.StartNew();
                using (TcpClient client = ConnectWithTimeout(ip, port, 1800))
                using (NetworkStream stream = client.GetStream())
                {
                    EncryptedSession session = EncryptedSession.PerformClientHandshake(stream, _keys);
                    session.SendJson(new ProtocolMessage
                    {
                        Type = "PING",
                        DeviceId = _config.DeviceId,
                        DeviceName = _config.DeviceName,
                        Sequence = _config.TcpPort
                    });
                    ProtocolMessage resp = session.ReceiveJson();
                    sw.Stop();
                    if (resp != null && resp.Status == "ok")
                    {
                        if (!IsPeerDeviceAllowed(resp.DeviceId))
                        {
                            lock (_diagLock)
                            {
                                _lastAuthError = "对端设备 ID 与锁定指纹不一致: " + (resp.DeviceName ?? ip);
                            }
                            return false;
                        }
                        lock (_diagLock)
                        {
                            _lastPingOkUtc = DateTime.UtcNow;
                            _lastAuthError = string.Empty;
                            _lastClockSkewSeconds = 0;
                            _lastConnectError = string.Empty;
                        }
                        UpdatePeer(new PeerInfo
                        {
                            DeviceId = resp.DeviceId,
                            DeviceName = resp.DeviceName ?? ip,
                            IpAddress = ip,
                            TcpPort = port,
                            LastSeenUtc = DateTime.UtcNow,
                            LastRttMs = sw.Elapsed.TotalMilliseconds
                        }, true);
                        return true;
                    }
                }
            }
            catch (ClockSkewException ex)
            {
                lock (_diagLock)
                {
                    _lastClockSkewSeconds = ex.SkewSeconds;
                    _lastAuthError = ex.Message;
                    _lastConnectError = ex.Message;
                }
                Logger.Warn("Ping 发现时钟偏差: " + ex.Message);
            }
            catch (UnauthorizedAccessException ex)
            {
                lock (_diagLock)
                {
                    _lastAuthError = ex.Message;
                    _lastConnectError = ex.Message;
                }
            }
            catch (Exception ex)
            {
                lock (_diagLock)
                {
                    _lastConnectError = ex.Message;
                }
            }
            return false;
        }

        public bool PushSnapshot(ClipboardSnapshot snap, out string errorMsg)
        {
            errorMsg = null;
            PeerInfo peer = ResolveTargetPeer();
            if (peer == null)
            {
                errorMsg = "尚未发现对端电脑";
                return false;
            }

            NotifyTransfer(true);
            try
            {
                using (TcpClient client = ConnectWithTimeout(peer.IpAddress, peer.TcpPort, 3000))
                using (NetworkStream stream = client.GetStream())
                {
                    client.ReceiveTimeout = 120000;
                    client.SendTimeout = 120000;
                    EncryptedSession session = EncryptedSession.PerformClientHandshake(stream, _keys);

                    ProtocolMessage cmd = new ProtocolMessage
                    {
                        Type = "PUSH_CLIP",
                        DeviceId = _config.DeviceId,
                        DeviceName = _config.DeviceName,
                        ContentKind = snap.ContentKind,
                        ContentHash = snap.ContentHash,
                        PayloadSize = snap.TotalSizeBytes,
                        Summary = snap.Summary,
                        Sequence = _config.TcpPort,
                        IsOfferOnly = false,
                        Files = snap.Files
                    };
                    session.SendJson(cmd);
                    SendSnapshotData(session, snap);
                    ProtocolMessage ack = session.ReceiveJson();
                    return ack != null && ack.Status == "ok";
                }
            }
            catch (Exception ex)
            {
                errorMsg = ex.Message;
                Logger.Warn("推送剪贴板失败: " + ex.Message);
                return false;
            }
            finally
            {
                NotifyTransfer(false);
            }
        }

        public bool SendFileOffer(ClipboardSnapshot snap, string offerId, out string errorMsg)
        {
            errorMsg = null;
            PeerInfo peer = ResolveTargetPeer();
            if (peer == null)
            {
                errorMsg = "尚未发现对端电脑";
                return false;
            }

            try
            {
                using (TcpClient client = ConnectWithTimeout(peer.IpAddress, peer.TcpPort, 2500))
                using (NetworkStream stream = client.GetStream())
                {
                    EncryptedSession session = EncryptedSession.PerformClientHandshake(stream, _keys);
                    session.SendJson(new ProtocolMessage
                    {
                        Type = "FILE_OFFER",
                        DeviceId = _config.DeviceId,
                        DeviceName = _config.DeviceName,
                        ContentKind = "files",
                        ContentHash = snap.ContentHash,
                        OfferId = offerId,
                        Sequence = _config.TcpPort,
                        PayloadSize = snap.TotalSizeBytes,
                        Summary = snap.Summary,
                        IsOfferOnly = true,
                        Files = snap.Files
                    });
                    ProtocolMessage ack = session.ReceiveJson();
                    return ack != null && ack.Status == "ok";
                }
            }
            catch (Exception ex)
            {
                errorMsg = ex.Message;
                Logger.Warn("发送大文件通知失败: " + ex.Message);
                return false;
            }
        }

        public ReceivedClipboardData PullLatest(string lastKnownHash, bool allowLargeFiles, out string errorMsg)
        {
            errorMsg = null;
            PeerInfo peer = ResolveTargetPeer();
            if (peer == null)
            {
                errorMsg = "尚未发现对端电脑";
                return null;
            }

            NotifyTransfer(true);
            try
            {
                using (TcpClient client = ConnectWithTimeout(peer.IpAddress, peer.TcpPort, 2500))
                using (NetworkStream stream = client.GetStream())
                {
                    client.ReceiveTimeout = 180000;
                    client.SendTimeout = 60000;
                    EncryptedSession session = EncryptedSession.PerformClientHandshake(stream, _keys);
                    session.SendJson(new ProtocolMessage
                    {
                        Type = "PULL_LATEST",
                        DeviceId = _config.DeviceId,
                        DeviceName = _config.DeviceName,
                        LastKnownHash = lastKnownHash ?? "",
                        AllowLargeFiles = allowLargeFiles
                    });
                    ProtocolMessage resp = session.ReceiveJson();
                    if (resp == null) return null;
                    if (resp.Status == "unchanged")
                        return new ReceivedClipboardData { Unchanged = true };
                    if (resp.Status == "empty" || resp.ContentKind == "none")
                        return null;
                    if (resp.Status != "ok")
                    {
                        errorMsg = resp.Message ?? resp.Status;
                        return null;
                    }
                    return ReceivePayload(session, resp, peer.IpAddress);
                }
            }
            catch (Exception ex)
            {
                errorMsg = ex.Message;
                Logger.Warn("拉取对端剪贴板失败: " + ex.Message);
                return null;
            }
            finally
            {
                NotifyTransfer(false);
            }
        }

        public ReceivedClipboardData PullOffer(PendingOffer offer, out string errorMsg)
        {
            errorMsg = null;
            if (offer == null)
            {
                errorMsg = "没有待拉取的文件";
                return null;
            }

            NotifyTransfer(true);
            try
            {
                using (TcpClient client = ConnectWithTimeout(offer.PeerIp, offer.PeerPort, 3000))
                using (NetworkStream stream = client.GetStream())
                {
                    client.ReceiveTimeout = 300000;
                    client.SendTimeout = 60000;
                    EncryptedSession session = EncryptedSession.PerformClientHandshake(stream, _keys);
                    session.SendJson(new ProtocolMessage
                    {
                        Type = "PULL_FILES",
                        DeviceId = _config.DeviceId,
                        DeviceName = _config.DeviceName,
                        OfferId = offer.OfferId
                    });
                    ProtocolMessage resp = session.ReceiveJson();
                    if (resp == null || resp.Status != "ok")
                    {
                        errorMsg = resp != null ? (resp.Message ?? resp.Status) : "对端无响应";
                        return null;
                    }
                    return ReceivePayload(session, resp, offer.PeerIp);
                }
            }
            catch (Exception ex)
            {
                errorMsg = ex.Message;
                Logger.Warn("拉取大文件失败: " + ex.Message);
                return null;
            }
            finally
            {
                NotifyTransfer(false);
            }
        }

        private PeerInfo ResolveTargetPeer()
        {
            PeerInfo peer = GetActivePeer();
            if (peer != null && !string.IsNullOrEmpty(peer.IpAddress))
            {
                return peer;
            }
            if (!string.IsNullOrEmpty(_config.PeerAddress))
            {
                return new PeerInfo
                {
                    DeviceId = "manual",
                    DeviceName = _config.PeerAddress,
                    IpAddress = _config.PeerAddress,
                    TcpPort = _config.EffectivePeerPort()
                };
            }
            if (!string.IsNullOrEmpty(_config.LastPeerIp))
            {
                return new PeerInfo
                {
                    DeviceId = _config.LastPeerDeviceId,
                    DeviceName = _config.LastPeerName,
                    IpAddress = _config.LastPeerIp,
                    TcpPort = _config.LastPeerPort > 0 ? _config.LastPeerPort : _config.TcpPort
                };
            }
            return null;
        }

        private void UpdatePeer(PeerInfo incoming, bool isVerifiedTcp)
        {
            PeerInfo snapshot;
            bool shouldNotifyVerified = false;
            lock (_peerLock)
            {
                if (_activePeer != null && incoming.LastRttMs <= 0 && _activePeer.DeviceId == incoming.DeviceId)
                {
                    incoming.LastRttMs = _activePeer.LastRttMs;
                }
                if (_activePeer != null && incoming.LastSeenUtc == DateTime.MinValue)
                {
                    incoming.LastSeenUtc = _activePeer.LastSeenUtc;
                }
                _activePeer = incoming;
                snapshot = new PeerInfo
                {
                    DeviceId = incoming.DeviceId,
                    DeviceName = incoming.DeviceName,
                    IpAddress = incoming.IpAddress,
                    TcpPort = incoming.TcpPort,
                    LastSeenUtc = incoming.LastSeenUtc,
                    LastRttMs = incoming.LastRttMs
                };

                if (isVerifiedTcp &&
                    !string.IsNullOrEmpty(incoming.DeviceId) &&
                    incoming.DeviceId != "manual" &&
                    incoming.DeviceId != "cached" &&
                    (incoming.DeviceId != _config.LastPeerDeviceId ||
                     incoming.DeviceName != _config.LastPeerName ||
                     incoming.IpAddress != _config.LastPeerIp ||
                     incoming.TcpPort != _config.LastPeerPort))
                {
                    _config.LastPeerDeviceId = incoming.DeviceId;
                    _config.LastPeerName = incoming.DeviceName;
                    _config.LastPeerIp = incoming.IpAddress;
                    _config.LastPeerPort = incoming.TcpPort;
                    shouldNotifyVerified = true;
                }
            }
            Action<PeerInfo> evt = _onPeerUpdated;
            if (evt != null) evt(snapshot);
            if (shouldNotifyVerified)
            {
                Action<PeerInfo> vevt = PeerEndpointVerified;
                if (vevt != null) vevt(snapshot);
            }
        }

        public event Action<PeerInfo> PeerEndpointVerified;

        private void NotifyTransfer(bool active)
        {
            Action<bool> evt = _onTransferActivity;
            if (evt != null) evt(active);
        }

        private static TcpClient ConnectWithTimeout(string ip, int port, int timeoutMs)
        {
            TcpClient client = new TcpClient();
            client.NoDelay = true;
            IAsyncResult ar = client.BeginConnect(ip, port, null, null);
            bool connected = ar.AsyncWaitHandle.WaitOne(timeoutMs, false);
            if (!connected)
            {
                try { client.Close(); } catch { }
                throw new TimeoutException("连接对端超时 (" + ip + ":" + port + ")");
            }
            client.EndConnect(ar);
            return client;
        }

        private static List<IPAddress> GetBroadcastTargets()
        {
            List<IPAddress> list = new List<IPAddress> { IPAddress.Broadcast };
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    IPInterfaceProperties props = ni.GetIPProperties();
                    foreach (UnicastIPAddressInformation ua in props.UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        if (ua.IPv4Mask == null) continue;
                        string ipStr = ua.Address.ToString();
                        if (ipStr.StartsWith("169.254.", StringComparison.Ordinal) ||
                            ipStr.StartsWith("198.18.", StringComparison.Ordinal) ||
                            ipStr.StartsWith("198.19.", StringComparison.Ordinal))
                            continue;
                        byte[] ipBytes = ua.Address.GetAddressBytes();
                        byte[] maskBytes = ua.IPv4Mask.GetAddressBytes();
                        byte[] bcast = new byte[4];
                        for (int i = 0; i < 4; i++)
                            bcast[i] = (byte)(ipBytes[i] | (~maskBytes[i]));
                        IPAddress addr = new IPAddress(bcast);
                        if (!list.Contains(addr)) list.Add(addr);
                    }
                }
            }
            catch { }
            return list;
        }

        public void Stop()
        {
            if (_cts != null)
            {
                try { _cts.Cancel(); } catch { }
                try { _cts.Dispose(); } catch { }
                _cts = null;
            }
            StopUdpDiscoveryLocked();
            if (_tcpListener != null)
            {
                try { _tcpListener.Stop(); } catch { }
                _tcpListener = null;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
        }
    }
}
