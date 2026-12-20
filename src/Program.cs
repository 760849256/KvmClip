using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace KvmClip
{
    internal static class Program
    {
        [DllImport("kernel32.dll")]
        private static extern bool AttachConsole(int dwProcessId);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        private const int ATTACH_PARENT_PROCESS = -1;

        [STAThread]
        private static int Main(string[] args)
        {
            bool isSelfTest = false;
            bool skipFirstRunPopup = false;
            bool isSilentStart = false;
            bool openUiExplicit = false;
            bool waitMutex = false;
            string configPath = AppConfig.GetDefaultConfigPath();
            string overridePeer = null;
            string overridePin = null;
            int overridePort = 0;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (string.Equals(a, "--add-firewall", StringComparison.OrdinalIgnoreCase))
                {
                    int fwTcp = 45679;
                    int fwUdp = 45678;
                    if (i + 1 < args.Length) int.TryParse(args[i + 1], out fwTcp);
                    if (i + 2 < args.Length) int.TryParse(args[i + 2], out fwUdp);
                    return SystemInstaller.RunElevatedAddFirewall(fwTcp, fwUdp);
                }
                if (string.Equals(a, "--remove-firewall", StringComparison.OrdinalIgnoreCase))
                {
                    return SystemInstaller.RunElevatedRemoveFirewall();
                }
                if (string.Equals(a, "--self-test", StringComparison.OrdinalIgnoreCase))
                {
                    isSelfTest = true;
                }
                else if (string.Equals(a, "--silent", StringComparison.OrdinalIgnoreCase))
                {
                    isSilentStart = true;
                    skipFirstRunPopup = true;
                }
                else if (string.Equals(a, "--open-ui", StringComparison.OrdinalIgnoreCase))
                {
                    openUiExplicit = true;
                }
                else if (string.Equals(a, "--wait-mutex", StringComparison.OrdinalIgnoreCase))
                {
                    waitMutex = true;
                }
                else if (string.Equals(a, "--no-first-run-popup", StringComparison.OrdinalIgnoreCase))
                {
                    skipFirstRunPopup = true;
                }
                else if (string.Equals(a, "--config", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    configPath = Path.GetFullPath(args[++i]);
                }
                else if (string.Equals(a, "--peer", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    overridePeer = args[++i];
                }
                else if (string.Equals(a, "--pin", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    overridePin = args[++i];
                }
                else if (string.Equals(a, "--port", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    int.TryParse(args[++i], out overridePort);
                }
            }

            if (isSelfTest)
            {
                try { AttachConsole(ATTACH_PARENT_PROCESS); } catch { }
                return SelfTest.RunAll();
            }

            try { SetProcessDPIAware(); } catch { }

            string mutexKey = "Local\\KvmClip_" + CryptoHelper.Sha256Hex(configPath.ToLowerInvariant()).Substring(0, 16);
            bool createdNew = false;
            Mutex mutex = new Mutex(false, mutexKey);
            try
            {
                int waitMs = waitMutex ? 5000 : 0;
                try
                {
                    createdNew = mutex.WaitOne(waitMs, false);
                }
                catch (AbandonedMutexException)
                {
                    createdNew = true;
                }

                if (!createdNew)
                {
                    MessageBox.Show("KvmClip 已在后台运行，请双击任务栏右下角系统托盘图标打开主界面。", "KvmClip", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 0;
                }

                string logDir = Path.GetDirectoryName(configPath);
                if (!string.IsNullOrEmpty(logDir))
                {
                    Logger.Init(Path.Combine(logDir, "kvmclip.log"));
                }

                bool existed;
                bool recoveredFromBackup;
                bool bothCorrupt;
                AppConfig config = AppConfig.Load(configPath, out existed, out recoveredFromBackup, out bothCorrupt);
                if (!string.IsNullOrEmpty(overridePin))
                {
                    config.RoomPin = overridePin;
                    config.FirstRunCompleted = true;
                }
                if (overridePort >= 1024 && overridePort <= 65535)
                {
                    config.TcpPort = overridePort;
                }
                if (!string.IsNullOrEmpty(overridePeer))
                {
                    int colon = overridePeer.LastIndexOf(':');
                    if (colon > 0 && colon < overridePeer.Length - 1)
                    {
                        config.PeerAddress = overridePeer.Substring(0, colon);
                        int p;
                        if (int.TryParse(overridePeer.Substring(colon + 1), out p))
                            config.PeerPort = p;
                    }
                    else
                    {
                        config.PeerAddress = overridePeer;
                    }
                }

                if (!existed)
                {
                    config.Save(configPath);
                }

                Logger.Info(string.Format("KvmClip 启动 | 设备: {0} | 端口: {1} | 静默: {2} | 配置: {3}",
                    config.DeviceName, config.TcpPort, isSilentStart, configPath));

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.ThreadException += (s, e) => Logger.Error("UI 未处理异常", e.Exception);
                AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                {
                    Exception ex = e.ExceptionObject as Exception;
                    Logger.Error("全局未处理异常", ex);
                };

                bool isFirstRun = !existed && !config.FirstRunCompleted;
                bool showMainWindow = openUiExplicit || bothCorrupt || (!isSilentStart && !skipFirstRunPopup);
                string startupWarning = null;
                if (recoveredFromBackup)
                    startupWarning = "主配置文件曾异常损坏，已自动从备份 config.json.bak 恢复，配对未丢失。";
                else if (bothCorrupt)
                    startupWarning = "配置文件与备份均无法读取，已打开设置窗口，请重新确认两台电脑配对码。";

                using (TrayAppContext ctx = new TrayAppContext(config, configPath, showMainWindow, isFirstRun, startupWarning))
                {
                    Application.Run(ctx);
                }

                Logger.Info("KvmClip 正常退出。");
                return 0;
            }
            finally
            {
                if (createdNew)
                {
                    try { mutex.ReleaseMutex(); } catch { }
                }
                mutex.Dispose();
            }
        }
    }
}
