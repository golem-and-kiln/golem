using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Golem.Play.Services;
using Golem.Sync;

namespace Golem.Play;

public static class Program
{
    public static string? ExplicitDataDir { get; private set; }
    public static int? ExplicitPort { get; private set; }
    public static string? InitialViewArg { get; private set; }
    public static string? InitialGameIdArg { get; private set; }
    public static string? InitialDetailTabArg { get; private set; }
    public static string? RenderPngPathArg { get; private set; }
    public static int? RenderWidthArg { get; private set; }
    public static int? RenderHeightArg { get; private set; }
    public static bool SelfTestArg { get; private set; }
    public static bool SkipAutoUpdateArg { get; private set; }
    public static bool PostUpdateArg { get; private set; }
    public static bool ShowLinkPinArg { get; private set; }
    public static string? PendingLinuxExecPath { get; set; }
    public static string[]? PendingLinuxExecArgs { get; set; }
    public static Action? RequestShutdownCallback { get; set; }

    [DllImport("libc", EntryPoint = "_exit")]
    private static extern void PosixImmediateExit(int status);

    public static void ForceExitProcess(int exitCode)
    {
        ReleaseSingleInstanceLock();
        if (OperatingSystem.IsLinux())
        {
            try { PosixImmediateExit(exitCode); } catch { }
        }
        Environment.Exit(exitCode);
    }

    public static void StartHardExitFailsafe(int delayMs, int exitCode = 0)
    {
        int clampedDelay = Math.Max(200, delayMs);
        var failsafe = new Thread(() =>
        {
            Thread.Sleep(clampedDelay);
            ForceExitProcess(exitCode);
        })
        {
            IsBackground = true,
            Priority = ThreadPriority.Highest,
            Name = "GolemHardExitFailsafe"
        };
        failsafe.Start();
    }

    internal static bool ShouldImmediateExitOnSignal(ref int terminationRequestedFlag)
        => Interlocked.Exchange(ref terminationRequestedFlag, 1) != 0;

    private static IDisposable? _singleInstanceLock;
    private static int _terminationRequested;
    private static int _linuxRestartExecuted;

    public static void ReleaseSingleInstanceLock()
    {
        IDisposable? handle = Interlocked.Exchange(ref _singleInstanceLock, null);
        try { handle?.Dispose(); } catch { }
    }

    public static void ExecutePendingLinuxRestartNow()
    {
        if (Interlocked.Exchange(ref _linuxRestartExecuted, 1) != 0)
        {
            return;
        }

        string? execPath = PendingLinuxExecPath;
        string[] execArgs = PendingLinuxExecArgs ?? [];
        PendingLinuxExecPath = null;
        PendingLinuxExecArgs = null;
        if (!OperatingSystem.IsLinux() || string.IsNullOrWhiteSpace(execPath))
        {
            return;
        }

        ReleaseSingleInstanceLock();
        TryEnsureExecutable(execPath);
        SpawnLinuxPostExitRestarter(Environment.ProcessId, execPath, execArgs);
    }

    [STAThread]
    public static int Main(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--data-dir" && i + 1 < args.Length)
            {
                ExplicitDataDir = args[++i];
            }
            else if (args[i] == "--port" && i + 1 < args.Length && int.TryParse(args[i + 1], out int parsedPort) && parsedPort > 0)
            {
                ExplicitPort = parsedPort;
                i++;
            }
            else if (args[i] == "--view" && i + 1 < args.Length)
            {
                InitialViewArg = args[++i];
            }
            else if (args[i] == "--game" && i + 1 < args.Length)
            {
                InitialGameIdArg = args[++i];
            }
            else if (args[i] == "--detail-tab" && i + 1 < args.Length)
            {
                InitialDetailTabArg = args[++i];
            }
            else if (args[i] == "--render-png" && i + 1 < args.Length)
            {
                RenderPngPathArg = args[++i];
            }
            else if (args[i] == "--width" && i + 1 < args.Length && int.TryParse(args[i + 1], out int parsedW) && parsedW > 0)
            {
                RenderWidthArg = parsedW;
                i++;
            }
            else if (args[i] == "--height" && i + 1 < args.Length && int.TryParse(args[i + 1], out int parsedH) && parsedH > 0)
            {
                RenderHeightArg = parsedH;
                i++;
            }
            else if (args[i] == "--self-test")
            {
                SelfTestArg = true;
            }
            else if (args[i] == "--skip-auto-update")
            {
                SkipAutoUpdateArg = true;
            }
            else if (args[i] == "--post-update")
            {
                PostUpdateArg = true;
            }
            else if (args[i] == "--show-link-pin")
            {
                ShowLinkPinArg = true;
            }
        }

        if (!SelfTestArg && string.IsNullOrWhiteSpace(RenderPngPathArg) && string.IsNullOrWhiteSpace(ExplicitDataDir))
        {
            string defaultRoot = HandheldStorageManager.ResolveRootDir(null);
            SingleInstanceAcquireResult acq = SingleInstanceService.AcquireOrReplace(
                defaultRoot,
                replaceEvenIfRecent: PostUpdateArg);
            if (!acq.Acquired)
            {
                return 0;
            }
            _singleInstanceLock = acq.Handle;
        }

        IDisposable? sigTermReg = null;
        IDisposable? sigIntReg = null;
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                sigTermReg = PosixSignalRegistration.Create(PosixSignal.SIGTERM, OnTerminationSignal);
                sigIntReg = PosixSignalRegistration.Create(PosixSignal.SIGINT, OnTerminationSignal);
            }
            catch
            {
            }
        }

        int exitCode = BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        try { sigTermReg?.Dispose(); } catch { }
        try { sigIntReg?.Dispose(); } catch { }
        ReleaseSingleInstanceLock();

        if (OperatingSystem.IsLinux() && !string.IsNullOrWhiteSpace(PendingLinuxExecPath))
        {
            ExecutePendingLinuxRestartNow();
        }
        StartHardExitFailsafe(delayMs: 1000, exitCode: exitCode);
        Environment.Exit(exitCode);
        return exitCode;
    }

    private static void OnTerminationSignal(PosixSignalContext ctx)
    {
        if (ShouldImmediateExitOnSignal(ref _terminationRequested))
        {
            ForceExitProcess(0);
            return;
        }

        ctx.Cancel = true;
        PendingLinuxExecPath = null;
        string shutdownReason = ctx.Signal == PosixSignal.SIGINT ? "sigint" : "sigterm";

        StartHardExitFailsafe(delayMs: 1800, exitCode: 0);

        var cleanupThread = new Thread(() =>
        {
            try
            {
                GameLauncherService.TerminateActiveGameIfRunning(shutdownReason);
                RequestShutdownCallback?.Invoke();
            }
            catch
            {
                ForceExitProcess(0);
            }
        })
        {
            IsBackground = true,
            Name = "GolemSigCleanup"
        };
        cleanupThread.Start();
    }

    private static void TryEnsureExecutable(string path)
    {
        if (OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        try
        {
            UnixFileMode mode = File.GetUnixFileMode(path);
            File.SetUnixFileMode(path, mode | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
        }
        catch
        {
        }
    }

    private static void SpawnLinuxPostExitRestarter(int targetPid, string execPath, string[] extraArgs)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "/bin/bash",
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(execPath) ?? AppContext.BaseDirectory
            };
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(
                "pid=\"$1\"; shift; for _ in $(seq 1 80); do kill -0 \"$pid\" 2>/dev/null || break; sleep 0.1; done; " +
                "unset AVALONIA_GLOBAL_SCALE_FACTOR AVALONIA_SCREEN_SCALE_FACTORS; exec \"$@\"");
            psi.ArgumentList.Add("--");
            psi.ArgumentList.Add(targetPid.ToString(CultureInfo.InvariantCulture));
            psi.ArgumentList.Add(execPath);
            foreach (string a in extraArgs)
            {
                psi.ArgumentList.Add(a);
            }
            Process.Start(psi);
        }
        catch
        {
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
