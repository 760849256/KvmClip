using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace KvmClip
{
    public sealed class ClipboardSnapshot
    {
        public string ContentKind { get; set; } // "text", "image", "files"
        public string ContentHash { get; set; }
        public long TotalSizeBytes { get; set; }
        public string Summary { get; set; }
        public byte[] InlineBytes { get; set; } // UTF-8 text or PNG image bytes
        public List<FileEntryInfo> Files { get; set; }
        public Dictionary<string, string> LocalSourceMap { get; set; } // RelPath -> full path (never sent over network)
        public bool Truncated { get; set; }
        public DateTime CapturedUtc { get; set; }

        public ClipboardSnapshot()
        {
            Files = new List<FileEntryInfo>();
            LocalSourceMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            CapturedUtc = DateTime.UtcNow;
        }
    }

    public sealed class ClipboardService : NativeWindow, IDisposable
    {
        private const int WM_CLIPBOARDUPDATE = 0x031D;

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AddClipboardFormatListener(IntPtr hwnd);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

        private static readonly string[] ExcludedFormatNames = new string[]
        {
            "ExcludeClipboardContentFromMonitorProcessing",
            "Clipboard Viewer Ignore"
        };

        private readonly Control _uiInvoker;
        private readonly Timer _debounceTimer;
        private readonly object _suppressLock = new object();
        private string _suppressHash;
        private DateTime _suppressUntilUtc;
        private string _lastAppliedRemoteHash;
        private string _lastCapturedHash;
        private bool _listening;
        private bool _disposed;

        private int _maxTextMB = 10;
        private int _maxImageMB = 20;
        private int _maxFilesPerBatch = 2000;

        public event Action<ClipboardSnapshot> LocalClipboardChanged;

        public ClipboardService(Control uiInvoker)
        {
            _uiInvoker = uiInvoker;
            _debounceTimer = new Timer();
            _debounceTimer.Interval = 180;
            _debounceTimer.Tick += OnDebounceTick;

            CreateParams cp = new CreateParams();
            cp.Caption = "KvmClip_ClipboardListener";
            cp.Parent = new IntPtr(-3); // HWND_MESSAGE
            CreateHandle(cp);
        }

        public void UpdateLimits(int maxTextMB, int maxImageMB, int maxFilesPerBatch)
        {
            _maxTextMB = Math.Max(1, maxTextMB);
            _maxImageMB = Math.Max(1, maxImageMB);
            _maxFilesPerBatch = Math.Max(10, maxFilesPerBatch);
        }

        public void StartListening()
        {
            if (_listening) return;
            if (AddClipboardFormatListener(Handle))
            {
                _listening = true;
                Logger.Info("已启动 Win32 剪贴板事件监听 (WM_CLIPBOARDUPDATE)。");
            }
            else
            {
                int err = Marshal.GetLastWin32Error();
                Logger.Warn("AddClipboardFormatListener 失败，错误码: " + err);
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_CLIPBOARDUPDATE && !_disposed)
            {
                _debounceTimer.Stop();
                _debounceTimer.Start();
            }
            base.WndProc(ref m);
        }

        private void OnDebounceTick(object sender, EventArgs e)
        {
            _debounceTimer.Stop();
            try
            {
                bool excluded;
                ClipboardSnapshot snap = CaptureCurrentClipboard(false, out excluded);
                if (excluded)
                {
                    Logger.Info("检测到受保护/密码管理器剪贴板内容，已自动跳过同步。");
                    return;
                }
                if (snap == null) return;

                lock (_suppressLock)
                {
                    if (!string.IsNullOrEmpty(_suppressHash) &&
                        snap.ContentHash == _suppressHash &&
                        DateTime.UtcNow <= _suppressUntilUtc)
                    {
                        return;
                    }
                    if (!string.IsNullOrEmpty(_lastAppliedRemoteHash) &&
                        snap.ContentHash == _lastAppliedRemoteHash)
                    {
                        return;
                    }
                    if (snap.ContentHash == _lastCapturedHash)
                    {
                        return;
                    }
                    _lastCapturedHash = snap.ContentHash;
                }

                Action<ClipboardSnapshot> handler = LocalClipboardChanged;
                if (handler != null) handler(snap);
            }
            catch (Exception ex)
            {
                Logger.Warn("读取剪贴板变更失败: " + ex.Message);
            }
        }

        public void RememberSuppressHash(string hash)
        {
            lock (_suppressLock)
            {
                _suppressHash = hash;
                _suppressUntilUtc = DateTime.UtcNow.AddSeconds(4);
                _lastAppliedRemoteHash = hash;
                _lastCapturedHash = hash;
            }
        }

        public ClipboardSnapshot CaptureCurrentClipboard(bool ignoreDuplicate, out bool excluded)
        {
            excluded = false;
            ClipboardSnapshot result = null;
            bool localExcluded = false;

            RunOnSta(() =>
            {
                RetryClipboard(() =>
                {
                    IDataObject dataObj = Clipboard.GetDataObject();
                    if (dataObj == null)
                    {
                        result = null;
                        return;
                    }

                    if (ShouldExclude(dataObj))
                    {
                        localExcluded = true;
                        result = null;
                        return;
                    }

                    // Priority 1: FileDrop (files / folders)
                    if (dataObj.GetDataPresent(DataFormats.FileDrop))
                    {
                        string[] paths = dataObj.GetData(DataFormats.FileDrop) as string[];
                        if (paths != null && paths.Length > 0)
                        {
                            result = BuildFilesSnapshot(paths, _maxFilesPerBatch);
                            return;
                        }
                    }

                    // Priority 2: Image (prefer PNG stream to keep alpha transparency)
                    if (dataObj.GetDataPresent("PNG") || dataObj.GetDataPresent(DataFormats.Bitmap))
                    {
                        byte[] pngBytes = TryReadImageAsPng(dataObj);
                        if (pngBytes != null && pngBytes.Length > 0)
                        {
                            if (pngBytes.Length > (long)_maxImageMB * 1024L * 1024L)
                            {
                                Logger.Warn("剪贴板图片超过上限 " + _maxImageMB + " MB，已跳过。");
                                result = null;
                                return;
                            }
                            string hash = CryptoHelper.Sha256Hex(
                                CryptoHelper.Concat(Encoding.UTF8.GetBytes("img|"), pngBytes));
                            result = new ClipboardSnapshot
                            {
                                ContentKind = "image",
                                ContentHash = hash,
                                TotalSizeBytes = pngBytes.Length,
                                InlineBytes = pngBytes,
                                Summary = "图片 (" + CacheManager.FormatBytes(pngBytes.Length) + ")"
                            };
                            return;
                        }
                    }

                    // Priority 3: Unicode Text
                    if (dataObj.GetDataPresent(DataFormats.UnicodeText))
                    {
                        string text = dataObj.GetData(DataFormats.UnicodeText) as string;
                        if (!string.IsNullOrEmpty(text))
                        {
                            byte[] utf8 = Encoding.UTF8.GetBytes(text);
                            if (utf8.Length > (long)_maxTextMB * 1024L * 1024L)
                            {
                                Logger.Warn("剪贴板文本超过上限 " + _maxTextMB + " MB，已跳过。");
                                result = null;
                                return;
                            }
                            string hash = CryptoHelper.Sha256Hex(
                                CryptoHelper.Concat(Encoding.UTF8.GetBytes("txt|"), utf8));
                            string preview = text.Replace("\r", " ").Replace("\n", " ").Trim();
                            if (preview.Length > 36) preview = preview.Substring(0, 36) + "…";
                            result = new ClipboardSnapshot
                            {
                                ContentKind = "text",
                                ContentHash = hash,
                                TotalSizeBytes = utf8.Length,
                                InlineBytes = utf8,
                                Summary = string.IsNullOrEmpty(preview) ? "文本 (" + utf8.Length + " B)" : "文本: " + preview
                            };
                            return;
                        }
                    }

                    result = null;
                });
            });

            excluded = localExcluded;
            if (result != null && ignoreDuplicate)
            {
                lock (_suppressLock)
                {
                    _lastCapturedHash = result.ContentHash;
                }
            }
            return result;
        }

        public bool ApplyText(string text, string contentHash)
        {
            if (text == null) return false;
            RememberSuppressHash(contentHash);
            bool ok = false;
            RunOnSta(() =>
            {
                ok = RetryClipboard(() =>
                {
                    Clipboard.SetDataObject(text, true, 5, 40);
                });
            });
            return ok;
        }

        public bool ApplyImage(byte[] pngBytes, string contentHash)
        {
            if (pngBytes == null || pngBytes.Length == 0) return false;
            RememberSuppressHash(contentHash);
            bool ok = false;
            RunOnSta(() =>
            {
                ok = RetryClipboard(() =>
                {
                    using (MemoryStream decodeStream = new MemoryStream(pngBytes))
                    using (Image img = Image.FromStream(decodeStream))
                    using (Bitmap bmp = new Bitmap(img))
                    using (MemoryStream pngOut = new MemoryStream(pngBytes, false))
                    {
                        DataObject data = new DataObject();
                        data.SetImage(bmp);
                        data.SetData("PNG", false, pngOut);
                        Clipboard.SetDataObject(data, true, 5, 40);
                    }
                });
            });
            return ok;
        }

        public bool ApplyFiles(List<string> topLevelPaths, string contentHash)
        {
            if (topLevelPaths == null || topLevelPaths.Count == 0) return false;
            RememberSuppressHash(contentHash);
            bool ok = false;
            RunOnSta(() =>
            {
                ok = RetryClipboard(() =>
                {
                    StringCollection sc = new StringCollection();
                    foreach (string p in topLevelPaths)
                    {
                        if (File.Exists(p) || Directory.Exists(p))
                            sc.Add(p);
                    }
                    if (sc.Count == 0)
                        throw new FileNotFoundException("没有可写入剪贴板的缓存文件。");
                    DataObject data = new DataObject();
                    data.SetFileDropList(sc);
                    Clipboard.SetDataObject(data, true, 5, 40);
                });
            });
            return ok;
        }

        public static ClipboardSnapshot BuildFilesSnapshot(string[] rawPaths, int maxFiles)
        {
            List<FileEntryInfo> entries = new List<FileEntryInfo>();
            Dictionary<string, string> localMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> usedTopNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long totalSize = 0;
            bool truncated = false;
            int fileCount = 0;
            List<string> topDisplayNames = new List<string>();

            foreach (string raw in rawPaths)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string full;
                try { full = Path.GetFullPath(raw); }
                catch { continue; }

                bool isFile = File.Exists(full);
                bool isDir = Directory.Exists(full);
                if (!isFile && !isDir) continue;

                string baseName = Path.GetFileName(full.TrimEnd('\\', '/'));
                if (string.IsNullOrEmpty(baseName)) continue;

                string uniqueTop = MakeUniqueName(baseName, usedTopNames);
                topDisplayNames.Add(uniqueTop);

                if (isFile)
                {
                    FileInfo fi = new FileInfo(full);
                    if ((fi.Attributes & FileAttributes.ReparsePoint) != 0)
                        continue;
                    if (entries.Count >= maxFiles)
                    {
                        truncated = true;
                        break;
                    }
                    entries.Add(new FileEntryInfo
                    {
                        RelPath = uniqueTop,
                        Size = fi.Length,
                        IsDir = false,
                        LastWriteUtcTicks = fi.LastWriteTimeUtc.Ticks,
                        TopLevelName = uniqueTop
                    });
                    localMap[uniqueTop] = full;
                    totalSize += fi.Length;
                    fileCount++;
                }
                else
                {
                    if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
                        continue;
                    WalkDirectory(full, uniqueTop, uniqueTop, entries, localMap, maxFiles, ref totalSize, ref fileCount, ref truncated);
                    if (truncated) break;
                }
            }

            if (entries.Count == 0)
                return null;

            string hash = ComputeFilesHash(entries);
            string summary;
            if (topDisplayNames.Count == 1)
                summary = topDisplayNames[0] + " (" + CacheManager.FormatBytes(totalSize) + (fileCount > 1 ? ", " + fileCount + " 个文件" : "") + ")";
            else
                summary = topDisplayNames[0] + " 等 " + topDisplayNames.Count + " 项 (" + CacheManager.FormatBytes(totalSize) + ")";

            if (truncated)
                summary += " [超出文件数量上限]";

            return new ClipboardSnapshot
            {
                ContentKind = "files",
                ContentHash = hash,
                TotalSizeBytes = totalSize,
                Files = entries,
                LocalSourceMap = localMap,
                Summary = summary,
                Truncated = truncated
            };
        }

        public static string ComputeFilesHash(List<FileEntryInfo> entries)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("files|");
            foreach (FileEntryInfo e in entries.OrderBy(x => x.RelPath, StringComparer.OrdinalIgnoreCase))
            {
                sb.Append(e.RelPath.Replace('/', '\\').ToLowerInvariant());
                sb.Append('|');
                sb.Append(e.IsDir ? "D" : "F");
                sb.Append('|');
                sb.Append(e.Size);
                sb.Append('|');
                sb.Append(e.LastWriteUtcTicks);
                sb.Append('\n');
            }
            return CryptoHelper.Sha256Hex(sb.ToString());
        }

        private static void WalkDirectory(
            string dirPath,
            string relDir,
            string topLevel,
            List<FileEntryInfo> entries,
            Dictionary<string, string> localMap,
            int maxFiles,
            ref long totalSize,
            ref int fileCount,
            ref bool truncated)
        {
            if (entries.Count >= maxFiles)
            {
                truncated = true;
                return;
            }

            entries.Add(new FileEntryInfo
            {
                RelPath = relDir,
                Size = 0,
                IsDir = true,
                LastWriteUtcTicks = 0,
                TopLevelName = topLevel
            });

            string[] files;
            try { files = Directory.GetFiles(dirPath); }
            catch { return; }

            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            foreach (string f in files)
            {
                if (entries.Count >= maxFiles)
                {
                    truncated = true;
                    return;
                }
                try
                {
                    FileInfo fi = new FileInfo(f);
                    if ((fi.Attributes & FileAttributes.ReparsePoint) != 0)
                        continue;
                    string rel = relDir + "\\" + fi.Name;
                    entries.Add(new FileEntryInfo
                    {
                        RelPath = rel,
                        Size = fi.Length,
                        IsDir = false,
                        LastWriteUtcTicks = fi.LastWriteTimeUtc.Ticks,
                        TopLevelName = topLevel
                    });
                    localMap[rel] = f;
                    totalSize += fi.Length;
                    fileCount++;
                }
                catch { }
            }

            string[] subDirs;
            try { subDirs = Directory.GetDirectories(dirPath); }
            catch { return; }

            Array.Sort(subDirs, StringComparer.OrdinalIgnoreCase);
            foreach (string sub in subDirs)
            {
                if (entries.Count >= maxFiles)
                {
                    truncated = true;
                    return;
                }
                try
                {
                    if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0)
                        continue;
                    string name = Path.GetFileName(sub);
                    WalkDirectory(sub, relDir + "\\" + name, topLevel, entries, localMap, maxFiles, ref totalSize, ref fileCount, ref truncated);
                    if (truncated) return;
                }
                catch { }
            }
        }

        private static string MakeUniqueName(string name, HashSet<string> used)
        {
            if (used.Add(name))
                return name;
            string stem = Path.GetFileNameWithoutExtension(name);
            string ext = Path.GetExtension(name);
            for (int i = 2; i < 10000; i++)
            {
                string candidate = stem + "_" + i + ext;
                if (used.Add(candidate))
                    return candidate;
            }
            return name + "_" + Guid.NewGuid().ToString("N").Substring(0, 4);
        }

        private static bool ShouldExclude(IDataObject dataObj)
        {
            for (int i = 0; i < ExcludedFormatNames.Length; i++)
            {
                if (dataObj.GetDataPresent(ExcludedFormatNames[i]))
                    return true;
            }

            if (dataObj.GetDataPresent("CanIncludeInClipboardHistory"))
            {
                try
                {
                    object val = dataObj.GetData("CanIncludeInClipboardHistory");
                    if (val is MemoryStream)
                    {
                        MemoryStream ms = (MemoryStream)val;
                        if (ms.Length >= 4)
                        {
                            byte[] b = new byte[4];
                            ms.Position = 0;
                            ms.Read(b, 0, 4);
                            if (BitConverter.ToInt32(b, 0) == 0)
                                return true;
                        }
                    }
                    else if (val is int && ((int)val) == 0)
                    {
                        return true;
                    }
                }
                catch { }
            }
            return false;
        }

        private static byte[] TryReadImageAsPng(IDataObject dataObj)
        {
            try
            {
                if (dataObj.GetDataPresent("PNG"))
                {
                    object rawPng = dataObj.GetData("PNG");
                    MemoryStream ms = rawPng as MemoryStream;
                    if (ms != null && ms.Length > 0)
                    {
                        byte[] bytes = ms.ToArray();
                        // Verify readable image bytes
                        using (MemoryStream check = new MemoryStream(bytes))
                        using (Image img = Image.FromStream(check))
                        {
                            if (img.Width > 0 && img.Height > 0)
                                return bytes;
                        }
                    }
                }
            }
            catch { }

            try
            {
                Image bmp = dataObj.GetData(DataFormats.Bitmap) as Image;
                if (bmp != null)
                {
                    using (bmp)
                    using (MemoryStream outMs = new MemoryStream())
                    {
                        bmp.Save(outMs, ImageFormat.Png);
                        return outMs.ToArray();
                    }
                }
            }
            catch { }

            return null;
        }

        private void RunOnSta(Action action)
        {
            if (_uiInvoker != null && _uiInvoker.InvokeRequired)
            {
                _uiInvoker.Invoke(action);
            }
            else
            {
                action();
            }
        }

        private static bool RetryClipboard(Action action)
        {
            Exception last = null;
            for (int i = 0; i < 6; i++)
            {
                try
                {
                    action();
                    return true;
                }
                catch (ExternalException ex)
                {
                    last = ex;
                    System.Threading.Thread.Sleep(35 * (i + 1));
                }
                catch (Exception ex)
                {
                    Logger.Warn("剪贴板操作异常: " + ex.Message);
                    return false;
                }
            }
            if (last != null)
                Logger.Warn("剪贴板被其他程序占用，重试失败: " + last.Message);
            return false;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _debounceTimer.Stop();
            _debounceTimer.Dispose();
            if (_listening && Handle != IntPtr.Zero)
            {
                try { RemoveClipboardFormatListener(Handle); } catch { }
                _listening = false;
            }
            if (Handle != IntPtr.Zero)
            {
                DestroyHandle();
            }
        }
    }
}
