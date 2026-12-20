using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace KvmClip
{
    public enum SyncMode
    {
        RealtimeAll = 0,
        RealtimeSmall_KvmPullFiles = 1,
        KvmOnly = 2
    }

    public sealed class AppConfig
    {
        public string DeviceId { get; set; }
        public string DeviceName { get; set; }
        public string RoomPin { get; set; }
        public int DiscoveryPort { get; set; }
        public int TcpPort { get; set; }
        public string PeerAddress { get; set; }
        public int PeerPort { get; set; }
        public int AutoFileLimitMB { get; set; }
        public int MaxAutoTextMB { get; set; }
        public int MaxAutoImageMB { get; set; }
        public int MaxCacheSizeMB { get; set; }
        public int MaxFilesPerBatch { get; set; }
        public int SyncModeValue { get; set; }
        public bool EnableKvmTrigger { get; set; }
        public bool TriggerOnAnyUsbDevice { get; set; }
        public List<string> KvmTriggerDevices { get; set; }
        public bool EnableNotifications { get; set; }
        public bool EnableDiscovery { get; set; }
        public bool FirstRunCompleted { get; set; }
        public string CacheDirectory { get; set; }
        public bool IsLoopbackMode { get; set; }
        public string LastPeerDeviceId { get; set; }
        public string LastPeerName { get; set; }
        public string LastPeerIp { get; set; }
        public int LastPeerPort { get; set; }
        public bool PinPeerIdentity { get; set; }
        public int HistoryMaxItems { get; set; }
        public bool SilentOnAutostart { get; set; }

        public AppConfig()
        {
            DeviceId = Guid.NewGuid().ToString("N");
            DeviceName = Environment.MachineName;
            RoomPin = GeneratePin();
            DiscoveryPort = 45678;
            TcpPort = 45679;
            PeerAddress = string.Empty;
            PeerPort = 0;
            AutoFileLimitMB = 50;
            MaxAutoTextMB = 10;
            MaxAutoImageMB = 20;
            MaxCacheSizeMB = 512;
            MaxFilesPerBatch = 2000;
            SyncModeValue = (int)SyncMode.RealtimeAll;
            EnableKvmTrigger = true;
            TriggerOnAnyUsbDevice = false;
            KvmTriggerDevices = new List<string>();
            EnableNotifications = true;
            EnableDiscovery = true;
            FirstRunCompleted = false;
            CacheDirectory = GetDefaultCacheDirectory();
            IsLoopbackMode = false;
            LastPeerDeviceId = string.Empty;
            LastPeerName = string.Empty;
            LastPeerIp = string.Empty;
            LastPeerPort = 0;
            PinPeerIdentity = false;
            HistoryMaxItems = 10;
            SilentOnAutostart = true;
        }

        public SyncMode GetSyncMode()
        {
            if (SyncModeValue == (int)SyncMode.RealtimeSmall_KvmPullFiles)
                return SyncMode.RealtimeSmall_KvmPullFiles;
            if (SyncModeValue == (int)SyncMode.KvmOnly)
                return SyncMode.KvmOnly;
            return SyncMode.RealtimeAll;
        }

        public void SetSyncMode(SyncMode mode)
        {
            SyncModeValue = (int)mode;
        }

        public int EffectivePeerPort()
        {
            return PeerPort > 0 ? PeerPort : TcpPort;
        }

        public static string GeneratePin()
        {
            byte[] buf = new byte[4];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider())
            {
                rng.GetBytes(buf);
            }
            uint val = BitConverter.ToUInt32(buf, 0) % 1000000U;
            return val.ToString("D6");
        }

        public static string GetDefaultConfigPath()
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Path.Combine(appData, "KvmClip", "config.json");
        }

        public static string GetDefaultCacheDirectory()
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(localAppData, "KvmClip", "Cache");
        }

        public static string GetDefaultInstallExePath()
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(localAppData, "KvmClip", "KvmClip.exe");
        }

        public static string GetBackupPath(string configPath)
        {
            return configPath + ".bak";
        }

        public static AppConfig Load(string path, out bool existed)
        {
            bool recovered;
            bool corrupt;
            return Load(path, out existed, out recovered, out corrupt);
        }

        public static AppConfig Load(string path, out bool existed, out bool recoveredFromBackup, out bool bothCorrupt)
        {
            existed = File.Exists(path);
            recoveredFromBackup = false;
            bothCorrupt = false;
            string bakPath = GetBackupPath(path);
            bool bakExisted = File.Exists(bakPath);

            AppConfig cfg = null;
            if (existed)
            {
                cfg = TryReadConfigFile(path);
                if (cfg == null)
                {
                    Logger.Warn("主配置文件损坏，尝试从备份恢复: " + bakPath);
                }
            }

            if (cfg == null && bakExisted)
            {
                cfg = TryReadConfigFile(bakPath);
                if (cfg != null)
                {
                    recoveredFromBackup = true;
                    existed = true;
                    Logger.Info("已成功从备份文件恢复配置: " + bakPath);
                }
            }

            if (cfg == null)
            {
                if (existed || bakExisted)
                {
                    bothCorrupt = true;
                    Logger.Error("主配置与备份配置均无法解析，已生成临时配置（请重新确认配对码）。");
                }
                cfg = new AppConfig();
            }

            cfg.Normalize();
            if (recoveredFromBackup)
            {
                try { cfg.Save(path); } catch { }
            }
            return cfg;
        }

        private static AppConfig TryReadConfigFile(string filePath)
        {
            try
            {
                string json = File.ReadAllText(filePath, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json))
                    return null;
                JavaScriptSerializer ser = new JavaScriptSerializer();
                AppConfig cfg = ser.Deserialize<AppConfig>(json);
                if (cfg == null || string.IsNullOrWhiteSpace(cfg.RoomPin))
                    return null;
                return cfg;
            }
            catch (Exception ex)
            {
                Logger.Warn("读取配置文件失败 (" + filePath + "): " + ex.Message);
                return null;
            }
        }

        public void Normalize()
        {
            if (string.IsNullOrWhiteSpace(DeviceId))
                DeviceId = Guid.NewGuid().ToString("N");
            if (string.IsNullOrWhiteSpace(DeviceName))
                DeviceName = Environment.MachineName;
            if (RoomPin == null)
                RoomPin = GeneratePin();
            RoomPin = RoomPin.Trim();
            if (RoomPin.Length == 0)
                RoomPin = GeneratePin();

            if (DiscoveryPort < 1024 || DiscoveryPort > 65535)
                DiscoveryPort = 45678;
            if (TcpPort < 1024 || TcpPort > 65535)
                TcpPort = 45679;
            if (PeerPort < 0 || PeerPort > 65535)
                PeerPort = 0;
            if (PeerAddress == null)
                PeerAddress = string.Empty;
            PeerAddress = PeerAddress.Trim();

            if (AutoFileLimitMB < 1) AutoFileLimitMB = 1;
            if (AutoFileLimitMB > 2048) AutoFileLimitMB = 2048;
            if (MaxAutoTextMB < 1) MaxAutoTextMB = 1;
            if (MaxAutoTextMB > 50) MaxAutoTextMB = 50;
            if (MaxAutoImageMB < 1) MaxAutoImageMB = 1;
            if (MaxAutoImageMB > 100) MaxAutoImageMB = 100;
            if (MaxCacheSizeMB < 50) MaxCacheSizeMB = 50;
            if (MaxCacheSizeMB > 20480) MaxCacheSizeMB = 20480;
            if (MaxFilesPerBatch < 10) MaxFilesPerBatch = 10;
            if (MaxFilesPerBatch > 20000) MaxFilesPerBatch = 20000;

            if (KvmTriggerDevices == null)
                KvmTriggerDevices = new List<string>();
            if (string.IsNullOrWhiteSpace(CacheDirectory))
                CacheDirectory = GetDefaultCacheDirectory();
            if (LastPeerDeviceId == null)
                LastPeerDeviceId = string.Empty;
            if (LastPeerName == null)
                LastPeerName = string.Empty;
            if (LastPeerIp == null)
                LastPeerIp = string.Empty;
            if (LastPeerPort < 0 || LastPeerPort > 65535)
                LastPeerPort = 0;
            if (HistoryMaxItems < 1) HistoryMaxItems = 10;
            if (HistoryMaxItems > 30) HistoryMaxItems = 30;
        }

        public void Save(string path)
        {
            Normalize();
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            JavaScriptSerializer ser = new JavaScriptSerializer();
            string raw = ser.Serialize(this);
            string pretty = PrettyFormatJson(raw);
            string tmp = path + ".tmp";
            string bak = GetBackupPath(path);
            File.WriteAllText(tmp, pretty, new UTF8Encoding(false));
            if (File.Exists(path))
            {
                bool currentValid = (TryReadConfigFile(path) != null);
                if (currentValid)
                {
                    File.Replace(tmp, path, bak, true);
                }
                else
                {
                    File.Replace(tmp, path, null);
                }
            }
            else
            {
                File.Move(tmp, path);
                try { File.Copy(path, bak, true); } catch { }
            }
        }

        public AppConfig Clone()
        {
            JavaScriptSerializer ser = new JavaScriptSerializer();
            AppConfig copy = ser.Deserialize<AppConfig>(ser.Serialize(this));
            copy.Normalize();
            return copy;
        }

        private static string PrettyFormatJson(string json)
        {
            StringBuilder sb = new StringBuilder(json.Length * 2);
            int indent = 0;
            bool inString = false;
            bool escape = false;
            for (int i = 0; i < json.Length; i++)
            {
                char c = json[i];
                if (inString)
                {
                    sb.Append(c);
                    if (escape)
                        escape = false;
                    else if (c == '\\')
                        escape = true;
                    else if (c == '"')
                        inString = false;
                }
                else
                {
                    if (c == '"')
                    {
                        inString = true;
                        sb.Append(c);
                    }
                    else if (c == '{' || c == '[')
                    {
                        sb.Append(c);
                        sb.AppendLine();
                        indent++;
                        sb.Append(new string(' ', indent * 2));
                    }
                    else if (c == '}' || c == ']')
                    {
                        sb.AppendLine();
                        indent = Math.Max(0, indent - 1);
                        sb.Append(new string(' ', indent * 2));
                        sb.Append(c);
                    }
                    else if (c == ',')
                    {
                        sb.Append(c);
                        sb.AppendLine();
                        sb.Append(new string(' ', indent * 2));
                    }
                    else if (c == ':')
                    {
                        sb.Append(": ");
                    }
                    else if (!char.IsWhiteSpace(c))
                    {
                        sb.Append(c);
                    }
                }
            }
            return sb.ToString();
        }
    }

    public static class AutoStartHelper
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "KvmClip";

        public static string GetRegisteredCommand()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                {
                    if (key == null) return null;
                    return key.GetValue(ValueName) as string;
                }
            }
            catch
            {
                return null;
            }
        }

        public static string ExtractExePath(string command)
        {
            if (string.IsNullOrWhiteSpace(command)) return null;
            string trimmed = command.Trim();
            if (trimmed.StartsWith("\"", StringComparison.Ordinal))
            {
                int endQuote = trimmed.IndexOf('"', 1);
                if (endQuote > 1)
                    return trimmed.Substring(1, endQuote - 1);
            }
            int spaceIdx = trimmed.IndexOf(' ');
            return spaceIdx > 0 ? trimmed.Substring(0, spaceIdx) : trimmed;
        }

        public static bool IsEnabled()
        {
            return !string.IsNullOrWhiteSpace(GetRegisteredCommand());
        }

        public static bool IsRegisteredPathValid()
        {
            string exe = ExtractExePath(GetRegisteredCommand());
            return !string.IsNullOrEmpty(exe) && File.Exists(exe);
        }

        public static void SetEnabled(bool enabled, string exePath, bool silentFlag)
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
            {
                if (key == null) return;
                if (enabled)
                {
                    string cmd = "\"" + exePath + "\"" + (silentFlag ? " --silent" : "");
                    key.SetValue(ValueName, cmd);
                }
                else
                {
                    key.DeleteValue(ValueName, false);
                }
            }
        }

        public static void SetEnabled(bool enabled, string exePath)
        {
            SetEnabled(enabled, exePath, true);
        }
    }
}
