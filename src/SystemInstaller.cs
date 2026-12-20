using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace KvmClip
{
    public sealed class InstallStatus
    {
        public string CurrentExePath { get; set; }
        public string TargetExePath { get; set; }
        public bool IsFixedInstall { get; set; }
        public bool AutostartEnabled { get; set; }
        public bool AutostartPathValid { get; set; }
        public string AutostartCommand { get; set; }
        public bool FirewallTcpOk { get; set; }
        public bool FirewallUdpOk { get; set; }
        public bool IsNetworkPublic { get; set; }
        public string NetworkProfileSummary { get; set; }

        public bool IsFullyReady
        {
            get { return IsFixedInstall && AutostartEnabled && AutostartPathValid && FirewallTcpOk && FirewallUdpOk; }
        }
    }

    public sealed class OneClickInstallResult
    {
        public bool Success { get; set; }
        public bool NeedsRelaunch { get; set; }
        public string TargetExePath { get; set; }
        public bool FirewallOk { get; set; }
        public bool UserCancelledUac { get; set; }
        public string Message { get; set; }
    }

    public static class SystemInstaller
    {
        public const string TcpRuleName = "KvmClip TCP Sync";
        public const string UdpRuleName = "KvmClip UDP Discovery";

        public static bool IsRunningFromFixedDir(string currentExePath)
        {
            if (string.IsNullOrEmpty(currentExePath)) return false;
            try
            {
                string cur = Path.GetFullPath(currentExePath);
                string target = Path.GetFullPath(AppConfig.GetDefaultInstallExePath());
                return string.Equals(cur, target, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        public static InstallStatus InspectCurrent(string currentExePath)
        {
            InstallStatus st = new InstallStatus
            {
                CurrentExePath = currentExePath,
                TargetExePath = AppConfig.GetDefaultInstallExePath(),
                IsFixedInstall = IsRunningFromFixedDir(currentExePath),
                AutostartEnabled = AutoStartHelper.IsEnabled(),
                AutostartPathValid = AutoStartHelper.IsRegisteredPathValid(),
                AutostartCommand = AutoStartHelper.GetRegisteredCommand() ?? ""
            };

            string fwOut = RunHidden(
                "powershell.exe",
                "-NoProfile -Command \"Get-NetFirewallRule -DisplayName 'KvmClip TCP Sync','KvmClip UDP Discovery' -ErrorAction SilentlyContinue | ForEach-Object { $_.DisplayName + '=' + $_.Enabled }\"");
            st.FirewallTcpOk = fwOut.IndexOf(TcpRuleName + "=True", StringComparison.OrdinalIgnoreCase) >= 0;
            st.FirewallUdpOk = fwOut.IndexOf(UdpRuleName + "=True", StringComparison.OrdinalIgnoreCase) >= 0;

            string profileOut = RunHidden(
                "powershell.exe",
                "-NoProfile -Command \"Get-NetConnectionProfile | ForEach-Object { $_.Name + ' = ' + $_.NetworkCategory }\"");
            st.NetworkProfileSummary = (profileOut ?? "").Replace("\r", " ").Replace("\n", "; ").Trim();
            st.IsNetworkPublic = st.NetworkProfileSummary.IndexOf("Public", StringComparison.OrdinalIgnoreCase) >= 0;
            return st;
        }

        public static OneClickInstallResult PerformOneClickSetup(string currentExePath, int tcpPort, int discoveryPort, bool includeFirewall)
        {
            OneClickInstallResult res = new OneClickInstallResult
            {
                TargetExePath = AppConfig.GetDefaultInstallExePath()
            };

            try
            {
                string targetDir = Path.GetDirectoryName(res.TargetExePath);
                if (!string.IsNullOrEmpty(targetDir) && !Directory.Exists(targetDir))
                    Directory.CreateDirectory(targetDir);

                bool alreadyFixed = IsRunningFromFixedDir(currentExePath);
                if (!alreadyFixed)
                {
                    StopOtherProcessAtPath(res.TargetExePath);
                    File.Copy(currentExePath, res.TargetExePath, true);
                    res.NeedsRelaunch = true;
                }

                // Enable silent startup pointing to the fixed installation path.
                AutoStartHelper.SetEnabled(true, res.TargetExePath, true);

                bool fwOk = true;
                if (includeFirewall)
                {
                    bool cancelled;
                    fwOk = ApplyFirewallRulesElevated(res.TargetExePath, tcpPort, discoveryPort, out cancelled);
                    res.UserCancelledUac = cancelled;
                }
                res.FirewallOk = fwOk;
                res.Success = true;

                if (fwOk && res.NeedsRelaunch)
                    res.Message = "已部署到固定目录、开启静默开机自启并放行防火墙！正在切换至常驻版…";
                else if (fwOk)
                    res.Message = "已完成固定目录常驻、静默开机自启与防火墙放行配置！";
                else if (res.UserCancelledUac)
                    res.Message = "已部署并开启静默开机自启（你取消了防火墙提权，可稍后随时重试）。";
                else
                    res.Message = "已部署并开启静默开机自启，但防火墙规则未添加成功。";
            }
            catch (Exception ex)
            {
                res.Success = false;
                res.NeedsRelaunch = false;
                res.Message = "自动部署失败: " + ex.Message;
                Logger.Error("一键常驻部署失败", ex);
            }
            return res;
        }

        public static bool ApplyFirewallRulesElevated(string exePath, int tcpPort, int discoveryPort, out bool userCancelled)
        {
            userCancelled = false;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = string.Format("--add-firewall {0} {1}", tcpPort, discoveryPort),
                    Verb = "runas",
                    UseShellExecute = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using (Process p = Process.Start(psi))
                {
                    if (p == null) return false;
                    p.WaitForExit(15000);
                    return p.ExitCode == 0;
                }
            }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode == 1223) // ERROR_CANCELLED
                    userCancelled = true;
                return false;
            }
            catch (Exception ex)
            {
                Logger.Warn("添加防火墙规则失败: " + ex.Message);
                return false;
            }
        }

        public static int RunElevatedAddFirewall(int tcpPort, int discoveryPort)
        {
            if (tcpPort < 1024 || tcpPort > 65535) tcpPort = 45679;
            if (discoveryPort < 1024 || discoveryPort > 65535) discoveryPort = 45678;
            string cmd = string.Format(
                "Remove-NetFirewallRule -DisplayName '{0}' -ErrorAction SilentlyContinue; " +
                "Remove-NetFirewallRule -DisplayName '{1}' -ErrorAction SilentlyContinue; " +
                "New-NetFirewallRule -DisplayName '{0}' -Direction Inbound -Action Allow -Protocol TCP -LocalPort {2} -Profile Private | Out-Null; " +
                "New-NetFirewallRule -DisplayName '{1}' -Direction Inbound -Action Allow -Protocol UDP -LocalPort {3} -Profile Private | Out-Null;",
                TcpRuleName, UdpRuleName, tcpPort, discoveryPort);
            return RunHiddenExitCode("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"" + cmd + "\"");
        }

        public static int RunElevatedRemoveFirewall()
        {
            string cmd = string.Format(
                "Remove-NetFirewallRule -DisplayName '{0}' -ErrorAction SilentlyContinue; " +
                "Remove-NetFirewallRule -DisplayName '{1}' -ErrorAction SilentlyContinue;",
                TcpRuleName, UdpRuleName);
            return RunHiddenExitCode("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"" + cmd + "\"");
        }

        public static void RelaunchInstalled(string targetExePath, bool openUi)
        {
            ProcessStartInfo psi = new ProcessStartInfo
            {
                FileName = targetExePath,
                Arguments = openUi ? "--wait-mutex --open-ui" : "--wait-mutex --silent",
                UseShellExecute = true
            };
            Process.Start(psi);
        }

        private static void StopOtherProcessAtPath(string targetExePath)
        {
            int selfPid = Process.GetCurrentProcess().Id;
            string fullTarget = Path.GetFullPath(targetExePath);
            foreach (Process p in Process.GetProcessesByName("KvmClip"))
            {
                if (p.Id == selfPid) continue;
                try
                {
                    string path = p.MainModule != null ? p.MainModule.FileName : null;
                    if (!string.IsNullOrEmpty(path) &&
                        string.Equals(Path.GetFullPath(path), fullTarget, StringComparison.OrdinalIgnoreCase))
                    {
                        p.Kill();
                        p.WaitForExit(3000);
                    }
                }
                catch { }
            }
        }

        public static string RunHidden(string fileName, string args)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = args,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8
                };
                using (Process p = Process.Start(psi))
                {
                    if (p == null) return "";
                    string outText = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(5000);
                    return outText ?? "";
                }
            }
            catch
            {
                return "";
            }
        }

        private static int RunHiddenExitCode(string fileName, string args)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = args,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using (Process p = Process.Start(psi))
                {
                    if (p == null) return 1;
                    p.WaitForExit(12000);
                    return p.ExitCode;
                }
            }
            catch
            {
                return 1;
            }
        }
    }
}
