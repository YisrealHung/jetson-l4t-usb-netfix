using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Management;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace JetsonL4TNetFix
{
    internal sealed class UsbNetAdapterInfo
    {
        public string DeviceId { get; set; }
        public string Name { get; set; }
        public string NetConnectionId { get; set; }
        public string PnpDeviceId { get; set; }
        public string ServiceName { get; set; }
        public bool NetEnabled { get; set; }
        public bool IsRndis { get; set; }
        public bool IsNcm { get; set; }
    }

    internal static class Program
    {
        private const string JetsonIp = "192.168.55.1";
        private const int SshPort = 22;

        private static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            Console.Title = "Jetson L4T USB 衝突網卡修復工具";

            bool scanOnly = HasArg(args, "--scan-only") || HasArg(args, "-s");
            bool noPause = HasArg(args, "--no-pause");

            PrintHeader();

            bool isAdmin = IsAdministrator();
            Console.WriteLine("執行權限: {0}", isAdmin ? "系統管理員 (Administrator)" : "一般使用者 (無停用網卡權限)");
            Console.WriteLine();

            List<UsbNetAdapterInfo> adapters;
            try
            {
                adapters = ScanNvidiaUsbAdapters();
            }
            catch (Exception ex)
            {
                WriteColorLine(ConsoleColor.Red, "掃描網卡失敗: " + ex.Message);
                PauseIfNeeded(noPause);
                return 1;
            }

            if (adapters.Count == 0)
            {
                WriteColorLine(ConsoleColor.Yellow, "未偵測到 NVIDIA Jetson L4T USB 網卡 (USB\\VID_0955)。");
                Console.WriteLine("請確認：");
                Console.WriteLine("  1. Jetson Orin 已開機並完成進入系統。");
                Console.WriteLine("  2. USB 傳輸線已接在支援資料傳輸的 USB-C 埠並連接到電腦。");
                PauseIfNeeded(noPause);
                return 0;
            }

            Console.WriteLine("偵測到 {0} 張 NVIDIA USB 網卡：", adapters.Count);
            foreach (UsbNetAdapterInfo adapter in adapters)
            {
                string role = adapter.IsRndis ? "RNDIS (保留)" : (adapter.IsNcm ? "UsbNcm (衝突候選)" : "其他");
                string state = adapter.NetEnabled ? "啟用中" : "已停用";
                Console.WriteLine("  - [{0}] {1} ({2}) | 角色: {3}",
                    state,
                    string.IsNullOrEmpty(adapter.NetConnectionId) ? "(未命名)" : adapter.NetConnectionId,
                    adapter.Name,
                    role);
                Console.WriteLine("    PNP ID: {0}", adapter.PnpDeviceId);
            }
            Console.WriteLine();

            List<UsbNetAdapterInfo> enabledRndis = new List<UsbNetAdapterInfo>();
            List<UsbNetAdapterInfo> enabledNcm = new List<UsbNetAdapterInfo>();
            List<UsbNetAdapterInfo> enabledOthers = new List<UsbNetAdapterInfo>();

            foreach (UsbNetAdapterInfo adapter in adapters)
            {
                if (!adapter.NetEnabled)
                {
                    continue;
                }
                if (adapter.IsRndis)
                {
                    enabledRndis.Add(adapter);
                }
                else if (adapter.IsNcm)
                {
                    enabledNcm.Add(adapter);
                }
                else
                {
                    enabledOthers.Add(adapter);
                }
            }

            int totalEnabled = enabledRndis.Count + enabledNcm.Count + enabledOthers.Count;
            int exitCode = 0;

            if (totalEnabled <= 1)
            {
                if (enabledRndis.Count == 1 && adapters.Exists(a => a.IsNcm && !a.NetEnabled))
                {
                    WriteColorLine(ConsoleColor.Green, "狀態正常：RNDIS 網卡運作中，UsbNcm 衝突網卡已處於停用狀態，無需變更。");
                }
                else if (totalEnabled == 1)
                {
                    WriteColorLine(ConsoleColor.Green, "狀態正常：目前僅有一張 NVIDIA USB 網卡啟用，沒有雙網卡搶 IP 衝突。");
                }
                else
                {
                    WriteColorLine(ConsoleColor.Yellow, "注意：所有 NVIDIA USB 網卡目前皆處於停用狀態，請於網路連線中保留並啟用 RNDIS 網卡。");
                }
            }
            else if (enabledRndis.Count >= 1 && enabledNcm.Count >= 1)
            {
                WriteColorLine(ConsoleColor.Yellow,
                    string.Format("偵測到衝突：同時啟用了 {0} 張 RNDIS 與 {1} 張 UsbNcm 網卡，會造成 192.168.55.100 DHCP 互搶與斷線。",
                        enabledRndis.Count, enabledNcm.Count));

                if (scanOnly)
                {
                    Console.WriteLine("（目前為僅掃描模式 --scan-only，未進行停用操作）");
                }
                else if (!isAdmin)
                {
                    WriteColorLine(ConsoleColor.Red, "無法關閉衝突網卡：請對本程式按右鍵 ->「以系統管理員身分執行」。");
                    exitCode = 2;
                }
                else
                {
                    Console.WriteLine();
                    foreach (UsbNetAdapterInfo ncm in enabledNcm)
                    {
                        string label = string.IsNullOrEmpty(ncm.NetConnectionId) ? ncm.Name : ncm.NetConnectionId;
                        Console.Write("正在停用衝突網卡 [{0}] ({1}) ... ", label, ncm.Name);
                        string error;
                        if (DisableAdapter(ncm, out error))
                        {
                            WriteColorLine(ConsoleColor.Green, "成功");
                        }
                        else
                        {
                            WriteColorLine(ConsoleColor.Red, "失敗 (" + error + ")");
                            exitCode = 3;
                        }
                    }

                    // Give Windows a short moment to settle routes/DHCP on the remaining RNDIS adapter.
                    Thread.Sleep(2000);
                }
            }
            else
            {
                WriteColorLine(ConsoleColor.Yellow, "偵測到多張 NVIDIA USB 網卡同時啟用，但非標準 RNDIS + UsbNcm 組合，為避免誤關已略過自動停用。");
            }

            Console.WriteLine();
            CheckJetsonConnectivity();

            PauseIfNeeded(noPause);
            return exitCode;
        }

        private static void PrintHeader()
        {
            Console.WriteLine("==================================================");
            Console.WriteLine("  Jetson Orin L4T (192.168.55.1) USB 網卡修復工具");
            Console.WriteLine("==================================================");
        }

        private static bool HasArg(string[] args, string flag)
        {
            foreach (string arg in args)
            {
                if (string.Equals(arg, flag, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsAdministrator()
        {
            using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
            {
                WindowsPrincipal principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
        }

        private static List<UsbNetAdapterInfo> ScanNvidiaUsbAdapters()
        {
            var results = new List<UsbNetAdapterInfo>();
            var query = new ObjectQuery(
                "SELECT DeviceID, Name, NetConnectionID, NetEnabled, PNPDeviceID, ServiceName " +
                "FROM Win32_NetworkAdapter " +
                "WHERE PNPDeviceID IS NOT NULL");

            using (var searcher = new ManagementObjectSearcher(query))
            using (ManagementObjectCollection collection = searcher.Get())
            {
                foreach (ManagementObject obj in collection)
                {
                    string pnp = GetString(obj, "PNPDeviceID");
                    if (!pnp.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase) ||
                        !ContainsIgnoreCase(pnp, "VID_0955"))
                    {
                        continue;
                    }

                    string name = GetString(obj, "Name");
                    string service = GetString(obj, "ServiceName");

                    bool isRndis = ContainsIgnoreCase(service, "rndis") || ContainsIgnoreCase(name, "RNDIS");
                    bool isNcm = !isRndis &&
                                 (ContainsIgnoreCase(service, "UsbNcm") ||
                                  ContainsIgnoreCase(name, "UsbNcm") ||
                                  ContainsIgnoreCase(name, "NCM") ||
                                  ContainsIgnoreCase(name, "CDC ECM"));

                    results.Add(new UsbNetAdapterInfo
                    {
                        DeviceId = GetString(obj, "DeviceID"),
                        Name = name,
                        NetConnectionId = GetString(obj, "NetConnectionID"),
                        PnpDeviceId = pnp,
                        ServiceName = service,
                        NetEnabled = GetBool(obj, "NetEnabled"),
                        IsRndis = isRndis,
                        IsNcm = isNcm
                    });
                }
            }

            return results;
        }

        private static bool DisableAdapter(UsbNetAdapterInfo adapter, out string errorMessage)
        {
            errorMessage = null;

            // Primary: WMI Win32_NetworkAdapter.Disable()
            try
            {
                string escapedId = adapter.DeviceId.Replace("'", "''");
                using (var searcher = new ManagementObjectSearcher(
                    string.Format("SELECT * FROM Win32_NetworkAdapter WHERE DeviceID = '{0}'", escapedId)))
                using (ManagementObjectCollection items = searcher.Get())
                {
                    foreach (ManagementObject obj in items)
                    {
                        object res = obj.InvokeMethod("Disable", null);
                        if (res != null)
                        {
                            uint code = Convert.ToUInt32(res);
                            if (code == 0)
                            {
                                return true;
                            }
                            errorMessage = "WMI Disable 回傳代碼 " + code;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
            }

            // Fallback: netsh interface set interface "<NetConnectionID>" admin=disabled
            if (!string.IsNullOrEmpty(adapter.NetConnectionId))
            {
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = "netsh.exe",
                        Arguments = string.Format("interface set interface name=\"{0}\" admin=disabled", adapter.NetConnectionId),
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    };
                    using (Process proc = Process.Start(psi))
                    {
                        proc.WaitForExit(10000);
                        if (proc.ExitCode == 0)
                        {
                            errorMessage = null;
                            return true;
                        }
                        string stderr = proc.StandardError.ReadToEnd().Trim();
                        string stdout = proc.StandardOutput.ReadToEnd().Trim();
                        errorMessage = string.IsNullOrEmpty(stderr) ? stdout : stderr;
                    }
                }
                catch (Exception ex)
                {
                    errorMessage = ex.Message;
                }
            }

            if (string.IsNullOrEmpty(errorMessage))
            {
                errorMessage = "未知錯誤";
            }
            return false;
        }

        private static void CheckJetsonConnectivity()
        {
            Console.WriteLine("連線檢查 ({0})：", JetsonIp);

            bool pingOk = false;
            try
            {
                using (var ping = new Ping())
                {
                    PingReply reply = ping.Send(JetsonIp, 2000);
                    if (reply != null && reply.Status == IPStatus.Success)
                    {
                        pingOk = true;
                        WriteColorLine(ConsoleColor.Green,
                            string.Format("  - Ping {0}: 成功 ({1} ms)", JetsonIp, reply.RoundtripTime));
                    }
                    else
                    {
                        WriteColorLine(ConsoleColor.Yellow,
                            string.Format("  - Ping {0}: 失敗 ({1})", JetsonIp, reply != null ? reply.Status.ToString() : "無回應"));
                    }
                }
            }
            catch (Exception ex)
            {
                WriteColorLine(ConsoleColor.Yellow, "  - Ping 檢查異常: " + ex.Message);
            }

            try
            {
                using (var client = new TcpClient())
                {
                    IAsyncResult ar = client.BeginConnect(JetsonIp, SshPort, null, null);
                    bool connected = ar.AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(2));
                    if (connected && client.Connected)
                    {
                        client.EndConnect(ar);
                        WriteColorLine(ConsoleColor.Green, "  - SSH Port 22: 開放中，可執行 ssh ros2bot@192.168.55.1");
                    }
                    else
                    {
                        WriteColorLine(ConsoleColor.Yellow,
                            pingOk
                                ? "  - SSH Port 22: 尚未就緒或逾時，請稍候幾秒再試。"
                                : "  - SSH Port 22: 無法連線（可能尚未取得 192.168.55.100，請稍候 5 秒再試）。");
                    }
                }
            }
            catch (Exception ex)
            {
                WriteColorLine(ConsoleColor.Yellow, "  - SSH Port 22 檢查異常: " + ex.Message);
            }
        }

        private static string GetString(ManagementBaseObject obj, string prop)
        {
            object val = obj[prop];
            return val == null ? string.Empty : val.ToString();
        }

        private static bool GetBool(ManagementBaseObject obj, string prop)
        {
            object val = obj[prop];
            if (val == null)
            {
                return false;
            }
            bool parsed;
            return bool.TryParse(val.ToString(), out parsed) && parsed;
        }

        private static bool ContainsIgnoreCase(string source, string value)
        {
            if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(value))
            {
                return false;
            }
            return source.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void WriteColorLine(ConsoleColor color, string message)
        {
            ConsoleColor prev = Console.ForegroundColor;
            Console.ForegroundColor = color;
            Console.WriteLine(message);
            Console.ForegroundColor = prev;
        }

        private static void PauseIfNeeded(bool noPause)
        {
            if (noPause)
            {
                return;
            }
            Console.WriteLine();
            Console.Write("按任意鍵結束...");
            try
            {
                Console.ReadKey(true);
            }
            catch
            {
                // Ignore if stdin is redirected.
            }
        }
    }
}
