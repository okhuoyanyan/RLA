using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using EarLab.App.Views;

namespace EarLab.App.Services;

/// <summary>
/// RLA 内置 USB/IP 虚拟声卡全自动管理器：
/// - 自动定位随 RLA 打包的 RlaUsbAudio.exe（Go 用户态 UAC1 纯播放服务端）与纯 WHCP 签名 usbip2 驱动包；
/// - 一键自动拉起本地 127.0.0.1:3240 服务端并通过 usbip.exe attach 挂载，无需用户打开任何第三方软件或运行脚本；
/// - 支持一键卸载挂载并停止后台助手进程。
/// </summary>
public static class UsbIpVirtualCardManager
{
    public const int UsbIpPort = 3240;

    public static string? FindBundledServerExe() => FindRelative(
        Path.Combine("usbip", "RlaUsbAudio.exe"),
        Path.Combine("driver", "tools", "RlaUsbAudio", "RlaUsbAudio.exe"),
        Path.Combine("dist", "RLA", "usbip", "RlaUsbAudio.exe"));

    public static string? FindBundledDriverDir()
    {
        string? udeInf = FindRelative(
            Path.Combine("usbip", "drivers", "ude", "usbip2_ude.inf"),
            Path.Combine("driver", "usbip", "pkg", "drivers", "ude", "usbip2_ude.inf"));
        if (udeInf == null) return null;
        return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(udeInf)!, "..", ".."));
    }

    public static string? FindBundledInstallerExe() => FindRelative(
        Path.Combine("usbip", "USBip-0.9.8.1-x64.exe"),
        Path.Combine("driver", "vendor", "usbip-win2-0.9.8.1-x64.exe"),
        Path.Combine("dist", "RLA", "usbip", "USBip-0.9.8.1-x64.exe"));

    public static string? FindUsbipCli()
    {
        // 优先使用随 RLA 自带的 usbip.exe，彻底摆脱对独立安装版 USBip 的依赖
        string? bundled = FindRelative(
            Path.Combine("usbip", "usbip.exe"),
            Path.Combine("driver", "usbip", "pkg", "usbip.exe"));
        if (bundled != null) return bundled;
        string pf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "USBip", "usbip.exe");
        return File.Exists(pf) ? pf : null;
    }

    public static bool IsDriverInstalledAndRunning()
    {
        if (FindUsbipCli() == null) return false;
        try
        {
            var psi = new ProcessStartInfo("sc.exe", "query usbip2_ude")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true
            };
            using var p = Process.Start(psi);
            if (p == null) return false;
            string outText = p.StandardOutput.ReadToEnd();
            p.WaitForExit(3000);
            return p.ExitCode == 0 && outText.Contains("RUNNING", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public static bool IsServerListening()
    {
        try
        {
            using var tcp = new TcpClient();
            var ar = tcp.BeginConnect("127.0.0.1", UsbIpPort, null, null);
            bool ok = ar.AsyncWaitHandle.WaitOne(180);
            if (!ok) return false;
            tcp.EndConnect(ar);
            return true;
        }
        catch { return false; }
    }

    public static bool IsServerProcessRunning() =>
        Process.GetProcessesByName("RlaUsbAudio").Length > 0;

    /// <summary>
    /// 全自动准备 USB/IP 纯播放虚拟声卡：
    /// 1) 缺签名驱动时引导安装内置 usbip2 纯驱动包；
    /// 2) 后台静默启动内置 RlaUsbAudio.exe；
    /// 3) 若未挂载则通过 usbip.exe attach 接入（仅在需要时触发一次 UAC）；
    /// 4) 等待 Windows 枚举出「RLA AUDIO USB」播放端点。
    /// </summary>
    public static async Task<(bool Ok, string? Error)> EnsureReadyAndAttachAsync(
        EarLabSession session,
        System.Windows.Window? owner = null,
        Action<string>? onProgress = null,
        CancellationToken ct = default)
    {
        // 若端点已在线，直接秒过（不弹 UAC）
        session.RefreshDevices();
        if (session.RenderDevices.Any(EarLabSession.IsRlaUsbAudio))
            return (true, null);

        // 1. 检查微软 WHCP 签名的 usbip-win2 传输驱动（优先静默安装 RLA 内置的 2.5MB 纯驱动包，无任何第三方图标/界面！）
        if (!IsDriverInstalledAndRunning())
        {
            string? pkgDir = FindBundledDriverDir();
            string? installer = FindBundledInstallerExe();
            if (pkgDir == null && installer == null)
                return (false, "未检测到 USB/IP 传输驱动，且安装包内缺少内置驱动包。");

            bool confirm = RlaDialog.Confirm(
                owner,
                "启用内置虚拟声卡驱动",
                "首次使用 RLA 虚拟声卡（免测试模式）需要注册一次随软件自带的微软 WHCP 签名内核传输组件。\n\n" +
                "不安装任何独立第三方软件、不创建桌面快捷方式、不开启测试模式，完成后即可一键接管 Windows 声音。\n\n是否立即启用？",
                "立即启用",
                "取消");
            if (!confirm) return (false, "已取消启用虚拟声卡驱动。");

            onProgress?.Invoke("正在注册内置微软签名传输驱动（如弹出 UAC 请点「是」）…");
            try
            {
                if (pkgDir != null)
                {
                    string filterInf = Path.Combine(pkgDir, "drivers", "filter", "usbip2_filter.inf");
                    string udeInf = Path.Combine(pkgDir, "drivers", "ude", "usbip2_ude.inf");
                    string devnode = Path.Combine(pkgDir, "devnode.exe");
                    string psCmd =
                        $"pnputil.exe /add-driver '{filterInf.Replace("'", "''")}' /install | Out-Null; " +
                        $"& '{devnode.Replace("'", "''")}' install '{udeInf.Replace("'", "''")}' 'ROOT\\USBIP_WIN2\\UDE'";
                    var drvPsi = new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -Command \"{psCmd}\"")
                    {
                        UseShellExecute = true,
                        Verb = "runas",
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                    using var drvProc = Process.Start(drvPsi);
                    if (drvProc != null) await drvProc.WaitForExitAsync(ct);
                    await Task.Delay(1200, ct);
                }
                else
                {
                    var instPsi = new ProcessStartInfo(installer!, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART")
                    {
                        UseShellExecute = true,
                        Verb = "runas"
                    };
                    using var instProc = Process.Start(instPsi);
                    if (instProc != null) await instProc.WaitForExitAsync(ct);
                    await Task.Delay(1200, ct);
                }
            }
            catch (Exception ex)
            {
                return (false, "驱动注册未完成：" + ex.Message);
            }

            if (!IsDriverInstalledAndRunning())
                return (false, "驱动注册已结束，但 usbip2_ude 服务尚未启动。如首次注册可尝试重启一次电脑后重试。");
        }

        string? usbip = FindUsbipCli();
        if (usbip == null)
            return (false, "未找到 usbip.exe，请重新安装内置传输驱动。");

        // 2. 启动内置隐藏用户态服务端 RlaUsbAudio.exe
        if (!IsServerListening())
        {
            string? serverExe = FindBundledServerExe();
            if (serverExe == null)
                return (false, "未找到内置 RlaUsbAudio.exe（应位于软件目录 usbip\\RlaUsbAudio.exe）。");

            onProgress?.Invoke("正在启动内置 RLA 虚拟声卡服务端…");
            try
            {
                var srvPsi = new ProcessStartInfo(serverExe, "-headless -cables 1 -buffer-ms 250")
                {
                    WorkingDirectory = Path.GetDirectoryName(serverExe)!,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                Process.Start(srvPsi);
            }
            catch (Exception ex)
            {
                return (false, "启动 RlaUsbAudio.exe 失败：" + ex.Message);
            }

            bool listening = false;
            for (int i = 0; i < 30; i++)
            {
                ct.ThrowIfCancellationRequested();
                await Task.Delay(200, ct);
                if (IsServerListening()) { listening = true; break; }
            }
            if (!listening)
                return (false, "本地虚拟声卡服务 (127.0.0.1:3240) 未能在 6 秒内就绪。");
        }

        // 3. 若未挂载到 Windows 虚拟 USB 控制器则执行 attach（需要管理员权限）
        if (!IsPortAlreadyAttached(usbip))
        {
            onProgress?.Invoke("正在挂载 RLA AUDIO USB 虚拟声卡（如弹出 UAC 请点「是」）…");
            try
            {
                var attachPsi = new ProcessStartInfo(usbip, "attach -r 127.0.0.1 -b 1-1")
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using var attachProc = Process.Start(attachPsi);
                if (attachProc != null) await attachProc.WaitForExitAsync(ct);
                if (attachProc != null && attachProc.ExitCode != 0)
                    return (false, $"usbip attach 返回退出码 {attachProc.ExitCode}，请确认允许了管理员授权。");
            }
            catch (Exception ex)
            {
                return (false, "挂载虚拟声卡失败：" + ex.Message);
            }
        }

        // 4. 等待 Windows 内置 usbaudio.sys 完成端点枚举
        onProgress?.Invoke("正在等待 Windows 识别「RLA AUDIO USB」播放端点…");
        for (int i = 0; i < 24; i++)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(300, ct);
            session.RefreshDevices();
            if (session.RenderDevices.Any(EarLabSession.IsRlaUsbAudio))
                return (true, null);
        }

        return (false, "虚拟设备已挂载，但 Windows 暂未枚举出「RLA AUDIO USB」播放端点，请稍等几秒后点「刷新设备」。");
    }

    /// <summary>卸载本地 127.0.0.1:3240 虚拟 USB 端口并停止内置 RlaUsbAudio.exe 进程。</summary>
    public static async Task<(bool Ok, string? Error)> DetachAndStopAsync(
        EarLabSession session,
        Action<string>? onProgress = null,
        CancellationToken ct = default)
    {
        onProgress?.Invoke("正在卸载 RLA 虚拟声卡设备…");
        string? usbip = FindUsbipCli();
        if (usbip != null && IsDriverInstalledAndRunning())
        {
            var ports = FindAttachedLocalPorts(usbip);
            foreach (string port in ports)
            {
                try
                {
                    var psi = new ProcessStartInfo(usbip, $"detach -p {port}")
                    {
                        UseShellExecute = true,
                        Verb = "runas",
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                    using var p = Process.Start(psi);
                    if (p != null) await p.WaitForExitAsync(ct);
                }
                catch (Exception ex)
                {
                    return (false, $"卸载虚拟端口 {port} 失败：" + ex.Message);
                }
            }
        }

        foreach (var proc in Process.GetProcessesByName("RlaUsbAudio"))
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
        }

        await Task.Delay(500, ct);
        session.RefreshDevices();
        return (true, null);
    }

    private static bool IsPortAlreadyAttached(string usbipExe) =>
        FindAttachedLocalPorts(usbipExe).Count > 0;

    private static List<string> FindAttachedLocalPorts(string usbipExe)
    {
        var list = new List<string>();
        try
        {
            var psi = new ProcessStartInfo(usbipExe, "port")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var p = Process.Start(psi);
            if (p == null) return list;
            string txt = p.StandardOutput.ReadToEnd() + "\n" + p.StandardError.ReadToEnd();
            p.WaitForExit(3000);
            foreach (Match m in Regex.Matches(txt, @"(?ms)Port\s+(\d+):.*?->\s*usbip://127\.0\.0\.1:3240/"))
                list.Add(m.Groups[1].Value);
        }
        catch { }
        return list;
    }

    private static string? FindRelative(params string[] candidates)
    {
        var roots = new[]
        {
            AppContext.BaseDirectory,
            Directory.GetCurrentDirectory()
        };
        foreach (var start in roots)
        {
            string? dir = start;
            for (int depth = 0; depth < 6 && !string.IsNullOrEmpty(dir); depth++)
            {
                foreach (var rel in candidates)
                {
                    string full = Path.Combine(dir, rel);
                    if (File.Exists(full)) return full;
                }
                dir = Directory.GetParent(dir)?.FullName;
            }
        }
        return null;
    }
}
