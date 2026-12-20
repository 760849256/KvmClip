using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace KvmClip
{
    public sealed class CacheManager
    {
        private readonly string _rootDir;
        private readonly int _maxCacheMB;
        private readonly object _lock = new object();

        public string RootDir { get { return _rootDir; } }

        public CacheManager(string rootDir, int maxCacheMB)
        {
            _rootDir = rootDir;
            _maxCacheMB = Math.Max(50, maxCacheMB);
            EnsureRoot();
        }

        public void EnsureRoot()
        {
            lock (_lock)
            {
                if (!Directory.Exists(_rootDir))
                    Directory.CreateDirectory(_rootDir);
            }
        }

        public string CreateBatchDirectory(string tag)
        {
            EnsureRoot();
            string safeTag = SanitizeSegment(tag);
            string name = string.Format("{0:yyyyMMdd_HHmmss}_{1}_{2}",
                DateTime.Now, safeTag, Guid.NewGuid().ToString("N").Substring(0, 6));
            string path = Path.Combine(_rootDir, name);
            Directory.CreateDirectory(path);
            return path;
        }

        public string ResolveSafePath(string batchDir, string relPath)
        {
            if (string.IsNullOrWhiteSpace(relPath))
                throw new InvalidDataException("相对路径为空。");

            if (Path.IsPathRooted(relPath) || relPath.Contains(":"))
                throw new InvalidDataException("拒绝绝对路径或备用数据流: " + relPath);

            string normalized = relPath.Replace('/', '\\').TrimStart('\\');
            string[] parts = normalized.Split(new char[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
                throw new InvalidDataException("相对路径无效: " + relPath);

            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i];
                if (part == "." || part == "..")
                    throw new InvalidDataException("检测到路径穿越字符: " + relPath);
                if (part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    throw new InvalidDataException("路径包含非法字符: " + relPath);
                string trimmedEnd = part.TrimEnd(' ', '.');
                if (trimmedEnd.Length == 0)
                    throw new InvalidDataException("路径段无效: " + relPath);
                if (IsReservedWindowsName(trimmedEnd))
                    throw new InvalidDataException("路径包含 Windows 保留名: " + part);
            }

            string fullBatch = Path.GetFullPath(batchDir);
            if (!fullBatch.EndsWith("\\", StringComparison.Ordinal))
                fullBatch += "\\";
            string target = Path.GetFullPath(Path.Combine(fullBatch, string.Join("\\", parts)));
            if (!target.StartsWith(fullBatch, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("目标路径越界: " + relPath);
            return target;
        }

        public void CleanupOldBatches(string keepBatchDir)
        {
            lock (_lock)
            {
                try
                {
                    if (!Directory.Exists(_rootDir)) return;
                    long maxBytes = (long)_maxCacheMB * 1024L * 1024L;
                    string fullKeep = string.IsNullOrEmpty(keepBatchDir) ? null : Path.GetFullPath(keepBatchDir);

                    DirectoryInfo root = new DirectoryInfo(_rootDir);
                    List<DirectoryInfo> dirs = root.GetDirectories()
                        .OrderByDescending(d => d.CreationTimeUtc)
                        .ToList();

                    long total = 0;
                    foreach (DirectoryInfo dir in dirs)
                    {
                        long size = GetDirectorySize(dir);
                        bool isKeep = fullKeep != null &&
                            string.Equals(Path.GetFullPath(dir.FullName), fullKeep, StringComparison.OrdinalIgnoreCase);

                        if (!isKeep && (total + size > maxBytes || (DateTime.UtcNow - dir.CreationTimeUtc).TotalDays > 7))
                        {
                            TryDeleteDirectory(dir.FullName);
                        }
                        else
                        {
                            total += size;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Logger.Warn("清理缓存失败: " + ex.Message);
                }
            }
        }

        public int ClearAll()
        {
            lock (_lock)
            {
                int deleted = 0;
                if (!Directory.Exists(_rootDir)) return 0;
                foreach (string dir in Directory.GetDirectories(_rootDir))
                {
                    if (TryDeleteDirectory(dir))
                        deleted++;
                }
                foreach (string file in Directory.GetFiles(_rootDir))
                {
                    try
                    {
                        File.Delete(file);
                        deleted++;
                    }
                    catch { }
                }
                return deleted;
            }
        }

        public long GetTotalSizeBytes()
        {
            if (!Directory.Exists(_rootDir)) return 0;
            return GetDirectorySize(new DirectoryInfo(_rootDir));
        }

        public static string FormatBytes(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.0") + " KB";
            if (bytes < 1024L * 1024L * 1024L) return (bytes / (1024.0 * 1024.0)).ToString("0.0") + " MB";
            return (bytes / (1024.0 * 1024.0 * 1024.0)).ToString("0.00") + " GB";
        }

        private static long GetDirectorySize(DirectoryInfo dir)
        {
            long sum = 0;
            try
            {
                foreach (FileInfo f in dir.GetFiles())
                    sum += f.Length;
                foreach (DirectoryInfo sub in dir.GetDirectories())
                    sum += GetDirectorySize(sub);
            }
            catch { }
            return sum;
        }

        private static bool TryDeleteDirectory(string path)
        {
            try
            {
                Directory.Delete(path, true);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string SanitizeSegment(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "clip";
            char[] invalid = Path.GetInvalidFileNameChars();
            char[] chars = s.Trim().ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                if (Array.IndexOf(invalid, chars[i]) >= 0 || chars[i] == ' ')
                    chars[i] = '_';
            }
            string cleaned = new string(chars);
            return cleaned.Length > 24 ? cleaned.Substring(0, 24) : cleaned;
        }

        private static bool IsReservedWindowsName(string name)
        {
            string baseName = Path.GetFileNameWithoutExtension(name).ToUpperInvariant();
            switch (baseName)
            {
                case "CON":
                case "PRN":
                case "AUX":
                case "NUL":
                case "COM1": case "COM2": case "COM3": case "COM4": case "COM5":
                case "COM6": case "COM7": case "COM8": case "COM9":
                case "LPT1": case "LPT2": case "LPT3": case "LPT4": case "LPT5":
                case "LPT6": case "LPT7": case "LPT8": case "LPT9":
                    return true;
                default:
                    return false;
            }
        }
    }
}
