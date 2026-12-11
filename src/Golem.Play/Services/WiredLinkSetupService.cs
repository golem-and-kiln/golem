using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace Golem.Play.Services;

public enum WiredLinkSetupStatus
{
    Ok,
    NeedsPassword,
    WrongPassword,
    NoUdc,
    Error
}

public sealed record WiredLinkSetupResult(
    bool Success,
    WiredLinkSetupStatus Status,
    string Summary,
    string Details);

public static class WiredLinkSetupService
{
    public const string HelperScriptPath = "/etc/golem/golem-usb-link.sh";
    public const string SudoersPath = "/etc/sudoers.d/golem-usb-link";
    public const string DefaultGadgetIp = "169.254.77.2";

    private const string HelperScriptContent =
        "#!/usr/bin/env bash\n" +
        "set -euo pipefail\n" +
        "G_DIR=\"/sys/kernel/config/usb_gadget/golem_play\"\n" +
        "GADGET_IP=\"169.254.77.2\"\n" +
        "\n" +
        "find_udc() {\n" +
        "  if [ -d /sys/class/udc ]; then\n" +
        "    ls /sys/class/udc 2>/dev/null | head -n 1 || true\n" +
        "  fi\n" +
        "}\n" +
        "\n" +
        "teardown_gadget() {\n" +
        "  if [ -d \"$G_DIR\" ]; then\n" +
        "    if [ -w \"$G_DIR/UDC\" ]; then echo \"\" > \"$G_DIR/UDC\" 2>/dev/null || true; fi\n" +
        "    rm -f \"$G_DIR/configs/c.1/ncm.usb0\" \"$G_DIR/os_desc/c.1\" 2>/dev/null || true\n" +
        "    rmdir \"$G_DIR/configs/c.1/strings/0x409\" \"$G_DIR/configs/c.1\" \"$G_DIR/functions/ncm.usb0\" \"$G_DIR/strings/0x409\" \"$G_DIR\" 2>/dev/null || true\n" +
        "  fi\n" +
        "}\n" +
        "\n" +
        "case \"${1:-start}\" in\n" +
        "  start)\n" +
        "    modprobe libcomposite 2>/dev/null || true\n" +
        "    modprobe usb_f_ncm 2>/dev/null || true\n" +
        "    mount -t configfs none /sys/kernel/config 2>/dev/null || true\n" +
        "    UDC_NAME=\"$(find_udc)\"\n" +
        "    if [ -z \"$UDC_NAME\" ] && [ -d /sys/class/usb_role ]; then\n" +
        "      for role_file in /sys/class/usb_role/*/role; do\n" +
        "        [ -e \"$role_file\" ] || continue\n" +
        "        echo device > \"$role_file\" 2>/dev/null || true\n" +
        "      done\n" +
        "      for _ in 1 2 3 4 5 6; do\n" +
        "        UDC_NAME=\"$(find_udc)\"\n" +
        "        [ -n \"$UDC_NAME\" ] && break\n" +
        "        sleep 0.25\n" +
        "      done\n" +
        "    fi\n" +
        "    if [ -z \"$UDC_NAME\" ]; then\n" +
        "      echo \"NO_UDC: No USB Device Controller (/sys/class/udc) exposed on this handheld. Try the other USB-C port, or enable USB Dual-Role Device (DRD) in BIOS.\" >&2\n" +
        "      exit 10\n" +
        "    fi\n" +
        "    teardown_gadget\n" +
        "    mkdir -p \"$G_DIR/strings/0x409\" \"$G_DIR/configs/c.1/strings/0x409\" \"$G_DIR/functions/ncm.usb0\"\n" +
        "    echo 0x1d6b > \"$G_DIR/idVendor\"\n" +
        "    echo 0x0104 > \"$G_DIR/idProduct\"\n" +
        "    echo 0x0100 > \"$G_DIR/bcdDevice\"\n" +
        "    echo 0x0200 > \"$G_DIR/bcdUSB\"\n" +
        "    echo 0xEF > \"$G_DIR/bDeviceClass\" 2>/dev/null || true\n" +
        "    echo 0x02 > \"$G_DIR/bDeviceSubClass\" 2>/dev/null || true\n" +
        "    echo 0x01 > \"$G_DIR/bDeviceProtocol\" 2>/dev/null || true\n" +
        "    echo \"golem-handheld\" > \"$G_DIR/strings/0x409/serialnumber\"\n" +
        "    echo \"Golem\" > \"$G_DIR/strings/0x409/manufacturer\"\n" +
        "    echo \"Golem Play USB Link\" > \"$G_DIR/strings/0x409/product\"\n" +
        "    echo \"CDC NCM\" > \"$G_DIR/configs/c.1/strings/0x409/configuration\"\n" +
        "    echo 250 > \"$G_DIR/configs/c.1/MaxPower\" 2>/dev/null || true\n" +
        "    echo \"02:67:6f:6c:65:01\" > \"$G_DIR/functions/ncm.usb0/dev_addr\" 2>/dev/null || true\n" +
        "    echo \"02:67:6f:6c:65:02\" > \"$G_DIR/functions/ncm.usb0/host_addr\" 2>/dev/null || true\n" +
        "    if [ -d \"$G_DIR/os_desc\" ]; then\n" +
        "      echo 1 > \"$G_DIR/os_desc/use\" 2>/dev/null || true\n" +
        "      echo 0xcd > \"$G_DIR/os_desc/b_vendor_code\" 2>/dev/null || true\n" +
        "      echo \"MSFT100\" > \"$G_DIR/os_desc/qw_sign\" 2>/dev/null || true\n" +
        "      mkdir -p \"$G_DIR/functions/ncm.usb0/os_desc/interface.ncm\" 2>/dev/null || true\n" +
        "      echo \"WINNCM\" > \"$G_DIR/functions/ncm.usb0/os_desc/interface.ncm/compatible_id\" 2>/dev/null || true\n" +
        "      ln -s \"$G_DIR/configs/c.1\" \"$G_DIR/os_desc/c.1\" 2>/dev/null || true\n" +
        "    fi\n" +
        "    ln -s \"$G_DIR/functions/ncm.usb0\" \"$G_DIR/configs/c.1/ncm.usb0\"\n" +
        "    echo \"$UDC_NAME\" > \"$G_DIR/UDC\"\n" +
        "    IFNAME=\"usb0\"\n" +
        "    if [ -r \"$G_DIR/functions/ncm.usb0/ifname\" ]; then\n" +
        "      READ_IF=\"$(tr -d '\\r\\n' < \"$G_DIR/functions/ncm.usb0/ifname\" 2>/dev/null || true)\"\n" +
        "      [ -n \"$READ_IF\" ] && IFNAME=\"$READ_IF\"\n" +
        "    fi\n" +
        "    for _ in 1 2 3 4 5 6 7 8; do\n" +
        "      ip link show \"$IFNAME\" >/dev/null 2>&1 && break\n" +
        "      sleep 0.25\n" +
        "    done\n" +
        "    if command -v nmcli >/dev/null 2>&1; then\n" +
        "      nmcli dev set \"$IFNAME\" managed no 2>/dev/null || true\n" +
        "    fi\n" +
        "    ip link set \"$IFNAME\" up\n" +
        "    ip addr replace \"${GADGET_IP}/16\" dev \"$IFNAME\"\n" +
        "    echo \"OK: UDC=$UDC_NAME IFACE=$IFNAME IP=$GADGET_IP\"\n" +
        "    ;;\n" +
        "  stop)\n" +
        "    teardown_gadget\n" +
        "    if [ -d /sys/class/usb_role ]; then\n" +
        "      for role_file in /sys/class/usb_role/*/role; do\n" +
        "        [ -e \"$role_file\" ] || continue\n" +
        "        echo host > \"$role_file\" 2>/dev/null || true\n" +
        "      done\n" +
        "    fi\n" +
        "    echo \"STOPPED\"\n" +
        "    ;;\n" +
        "  status)\n" +
        "    BOUND=0\n" +
        "    UDC_CUR=\"\"\n" +
        "    if [ -r \"$G_DIR/UDC\" ]; then\n" +
        "      UDC_CUR=\"$(tr -d '\\r\\n' < \"$G_DIR/UDC\" 2>/dev/null || true)\"\n" +
        "      [ -n \"$UDC_CUR\" ] && BOUND=1\n" +
        "    fi\n" +
        "    echo \"BOUND=$BOUND\"\n" +
        "    echo \"UDC=$UDC_CUR\"\n" +
        "    echo \"IP=$GADGET_IP\"\n" +
        "    ;;\n" +
        "  *)\n" +
        "    echo \"Usage: $0 {start|stop|status}\" >&2\n" +
        "    exit 2\n" +
        "    ;;\n" +
        "esac\n";

    public static bool IsHelperInstalledOnLinux()
    {
        if (!OperatingSystem.IsLinux()) return false;
        try
        {
            if (!File.Exists(HelperScriptPath)) return false;
            var (exit, _, _) = RunCommand("sudo", ["-n", HelperScriptPath, "status"], TimeSpan.FromSeconds(3));
            return exit == 0;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsGadgetActiveOnLinux()
    {
        if (!OperatingSystem.IsLinux()) return false;
        try
        {
            if (!File.Exists(HelperScriptPath)) return false;
            var (exit, stdout, _) = RunCommand("sudo", ["-n", HelperScriptPath, "status"], TimeSpan.FromSeconds(3));
            return exit == 0 && stdout.Contains("BOUND=1", StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    public static (bool HasAny, string Diagnostic) ProbeLinuxUdcCapability()
    {
        if (!OperatingSystem.IsLinux())
        {
            return (true, "Windows host");
        }

        try
        {
            string[] udcs = Directory.Exists("/sys/class/udc")
                ? Directory.GetFileSystemEntries("/sys/class/udc")
                : [];
            if (udcs.Length > 0)
            {
                return (true, $"UDC detected: {Path.GetFileName(udcs[0])}");
            }

            string[] roles = Directory.Exists("/sys/class/usb_role")
                ? Directory.GetFileSystemEntries("/sys/class/usb_role")
                : [];
            if (roles.Length > 0)
            {
                return (true, $"USB Dual-Role switch detected: {Path.GetFileName(roles[0])}");
            }

            return (false,
                "No USB Device Controller (/sys/class/udc) or USB Dual-Role switch was detected on this handheld. " +
                "Try the other USB-C port on your Legion Go S, or enable USB Dual-Role Device (DRD) / XHCI Device Mode in BIOS.");
        }
        catch (Exception ex)
        {
            return (true, $"Could not pre-check UDC ({ex.Message}); proceeding with root check.");
        }
    }

    public static Task<WiredLinkSetupResult> EnableWiredLinkAsync(string? sudoPassword = null, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsLinux())
        {
            string ips = FormatCurrentLinkLocalIps();
            string detail = string.IsNullOrEmpty(ips)
                ? "Windows natively binds UsbNcm (169.254.x.x) when your handheld connects over a USB-A to USB-C cable."
                : $"Windows natively binds UsbNcm (169.254.x.x). Active link-local IP(s): {ips}";
            return Task.FromResult(new WiredLinkSetupResult(
                true,
                WiredLinkSetupStatus.Ok,
                "USB-C Direct-Link ready on Windows.",
                detail));
        }

        return Task.Run(() => EnableOnLinux(sudoPassword, ct), ct);
    }

    public static Task<WiredLinkSetupResult> DisableWiredLinkAsync(CancellationToken ct = default)
    {
        if (!OperatingSystem.IsLinux())
        {
            return Task.FromResult(new WiredLinkSetupResult(
                true,
                WiredLinkSetupStatus.Ok,
                "USB-C Direct-Link disabled.",
                "Windows USB host ports remain in normal Host mode."));
        }

        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            if (!IsHelperInstalledOnLinux())
            {
                return new WiredLinkSetupResult(
                    true,
                    WiredLinkSetupStatus.Ok,
                    "USB-C gadget was not active.",
                    "Handheld USB-C ports are in normal Host mode.");
            }

            var (exit, stdout, stderr) = RunCommand("sudo", ["-n", HelperScriptPath, "stop"], TimeSpan.FromSeconds(6));
            if (exit == 0)
            {
                return new WiredLinkSetupResult(
                    true,
                    WiredLinkSetupStatus.Ok,
                    "USB-C port returned to normal Host mode.",
                    stdout.Trim());
            }

            string err = !string.IsNullOrWhiteSpace(stderr) ? stderr.Trim() : stdout.Trim();
            return new WiredLinkSetupResult(
                false,
                WiredLinkSetupStatus.Error,
                "Could not stop USB-C gadget.",
                err);
        }, ct);
    }

    private static WiredLinkSetupResult EnableOnLinux(string? sudoPassword, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        if (IsHelperInstalledOnLinux())
        {
            var (startExit, startOut, startErr) = RunCommand("sudo", ["-n", HelperScriptPath, "start"], TimeSpan.FromSeconds(10));
            return MapHelperStartResult(startExit, startOut, startErr, alreadyInstalled: true);
        }

        var (hasAnyUdc, udcDiag) = ProbeLinuxUdcCapability();
        if (!hasAnyUdc)
        {
            return new WiredLinkSetupResult(
                false,
                WiredLinkSetupStatus.NoUdc,
                "Handheld USB-C port does not expose Device Mode (UDC).",
                udcDiag);
        }

        // Check if passwordless sudo already works
        var (nopassExit, _, _) = RunCommand("sudo", ["-n", "true"], TimeSpan.FromSeconds(3));
        bool canUsePasswordless = nopassExit == 0;
        if (!canUsePasswordless && sudoPassword is null)
        {
            return new WiredLinkSetupResult(
                false,
                WiredLinkSetupStatus.NeedsPassword,
                "One-time SteamOS password required.",
                "Enter your SteamOS password once to install the USB-C Direct-Link helper.");
        }

        string installShell = BuildInstallAndStartShell();
        (int exit, string stdout, string stderr) runRes = canUsePasswordless
            ? RunCommand("sudo", ["-n", "sh", "-c", installShell], TimeSpan.FromSeconds(15))
            : RunCommand("sudo", ["-S", "-k", "-p", "", "sh", "-c", installShell], TimeSpan.FromSeconds(15), stdinLine: sudoPassword ?? "");

        string combined = $"{runRes.stderr}\n{runRes.stdout}".Trim();
        if (runRes.exit != 0 && IsSudoAuthFailure(combined))
        {
            return new WiredLinkSetupResult(
                false,
                WiredLinkSetupStatus.WrongPassword,
                "Incorrect SteamOS password.",
                "If you haven't set a SteamOS password yet, open Desktop Mode → Konsole and run `passwd` first, then retry.");
        }

        if (runRes.exit == 11)
        {
            return new WiredLinkSetupResult(
                false,
                WiredLinkSetupStatus.Error,
                "Failed sudoers validation.",
                combined);
        }

        return MapHelperStartResult(runRes.exit, runRes.stdout, runRes.stderr, alreadyInstalled: false);
    }

    private static WiredLinkSetupResult MapHelperStartResult(int exit, string stdout, string stderr, bool alreadyInstalled)
    {
        string combined = $"{stderr}\n{stdout}".Trim();
        if (exit == 10 || combined.Contains("NO_UDC:", StringComparison.OrdinalIgnoreCase))
        {
            return new WiredLinkSetupResult(
                false,
                WiredLinkSetupStatus.NoUdc,
                "No USB Device Controller (UDC) active on this handheld.",
                string.IsNullOrWhiteSpace(combined)
                    ? "Try the other USB-C port on your Legion Go S, or enable USB Dual-Role Device (DRD) / XHCI Device Mode in BIOS."
                    : combined);
        }

        if (exit == 0)
        {
            string summary = alreadyInstalled
                ? $"USB-C Direct-Link active at {DefaultGadgetIp}."
                : $"USB-C Direct-Link installed and active at {DefaultGadgetIp}.";
            string details = string.IsNullOrWhiteSpace(stdout)
                ? $"Plug a USB-A to USB-C data cable between this handheld and your Windows PC. Future activations won't ask for your password."
                : $"{stdout.Trim()}\nFuture USB-C activations won't ask for your password.";
            return new WiredLinkSetupResult(true, WiredLinkSetupStatus.Ok, summary, details);
        }

        return new WiredLinkSetupResult(
            false,
            WiredLinkSetupStatus.Error,
            $"USB-C gadget setup failed (exit {exit}).",
            string.IsNullOrWhiteSpace(combined) ? "Check kernel configfs / libcomposite support." : combined);
    }

    private static string BuildInstallAndStartShell()
    {
        string scriptB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(HelperScriptContent));
        string sudoersB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes($"ALL ALL=(root) NOPASSWD: {HelperScriptPath}\n"));

        return
            "set -e\n" +
            "mkdir -p /etc/golem /etc/sudoers.d\n" +
            $"printf '%s' '{scriptB64}' | base64 -d > {HelperScriptPath}\n" +
            $"chown root:root {HelperScriptPath}\n" +
            $"chmod 755 {HelperScriptPath}\n" +
            $"printf '%s' '{sudoersB64}' | base64 -d > {SudoersPath}.tmp\n" +
            $"chown root:root {SudoersPath}.tmp\n" +
            $"chmod 440 {SudoersPath}.tmp\n" +
            $"if ! visudo -cf {SudoersPath}.tmp >/dev/null 2>&1; then\n" +
            $"  rm -f {SudoersPath}.tmp\n" +
            "  exit 11\n" +
            "fi\n" +
            $"mv {SudoersPath}.tmp {SudoersPath}\n" +
            $"exec {HelperScriptPath} start\n";
    }

    private static bool IsSudoAuthFailure(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        return text.Contains("incorrect password", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Sorry, try again", StringComparison.OrdinalIgnoreCase)
            || text.Contains("no password was provided", StringComparison.OrdinalIgnoreCase)
            || text.Contains("authentication failure", StringComparison.OrdinalIgnoreCase);
    }

    private static string FormatCurrentLinkLocalIps()
    {
        try
        {
            var found = new List<string>();
            foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                foreach (UnicastIPAddressInformation ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    byte[] b = ua.Address.GetAddressBytes();
                    if (b.Length == 4 && b[0] == 169 && b[1] == 254)
                    {
                        found.Add($"{ua.Address} ({ni.Name})");
                    }
                }
            }
            return string.Join(", ", found);
        }
        catch
        {
            return "";
        }
    }

    private static (int ExitCode, string Stdout, string Stderr) RunCommand(
        string fileName,
        IReadOnlyList<string> args,
        TimeSpan timeout,
        string? stdinLine = null)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                RedirectStandardInput = stdinLine is not null,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (string a in args)
            {
                psi.ArgumentList.Add(a);
            }

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return (-1, "", $"Failed to start {fileName}");
            }

            if (stdinLine is not null)
            {
                proc.StandardInput.Write(stdinLine);
                proc.StandardInput.Write('\n');
                proc.StandardInput.Flush();
                proc.StandardInput.Close();
            }

            var stdoutSb = new StringBuilder();
            var stderrSb = new StringBuilder();
            proc.OutputDataReceived += (_, e) => { if (e.Data is not null) stdoutSb.AppendLine(e.Data); };
            proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) stderrSb.AppendLine(e.Data); };
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            if (!proc.WaitForExit((int)timeout.TotalMilliseconds))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return (-2, stdoutSb.ToString(), $"Timed out running {fileName}");
            }

            proc.WaitForExit();
            return (proc.ExitCode, stdoutSb.ToString(), stderrSb.ToString());
        }
        catch (Exception ex)
        {
            return (-1, "", ex.Message);
        }
    }
}
