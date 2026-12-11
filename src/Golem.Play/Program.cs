using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;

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

    [DllImport("libc", SetLastError = true, EntryPoint = "execv")]
    private static extern int PosixExecv(IntPtr path, IntPtr[] argv);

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

        int exitCode = BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        if (OperatingSystem.IsLinux() && !string.IsNullOrWhiteSpace(PendingLinuxExecPath))
        {
            TryExecReplaceOnLinux(PendingLinuxExecPath, PendingLinuxExecArgs ?? []);
        }
        Environment.Exit(exitCode);
        return exitCode;
    }

    private static void TryExecReplaceOnLinux(string execPath, string[] extraArgs)
    {
        var allArgs = new List<string>(1 + extraArgs.Length) { execPath };
        allArgs.AddRange(extraArgs);

        IntPtr pathPtr = IntPtr.Zero;
        var argv = new IntPtr[allArgs.Count + 1];
        try
        {
            pathPtr = AllocUtf8(execPath);
            for (int i = 0; i < allArgs.Count; i++)
            {
                argv[i] = AllocUtf8(allArgs[i]);
            }
            argv[allArgs.Count] = IntPtr.Zero;
            PosixExecv(pathPtr, argv);
        }
        catch
        {
        }
        finally
        {
            if (pathPtr != IntPtr.Zero) Marshal.FreeHGlobal(pathPtr);
            for (int i = 0; i < argv.Length; i++)
            {
                if (argv[i] != IntPtr.Zero) Marshal.FreeHGlobal(argv[i]);
            }
        }

        // Fallback if execv failed
        try
        {
            var sb = new StringBuilder();
            sb.Append($"nohup '{execPath.Replace("'", "'\"'\"'")}'");
            foreach (string a in extraArgs)
            {
                sb.Append($" '{a.Replace("'", "'\"'\"'")}'");
            }
            sb.Append(" >/dev/null 2>&1 &");
            var psi = new ProcessStartInfo
            {
                FileName = "setsid",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("/bin/bash");
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(sb.ToString());
            Process.Start(psi);
        }
        catch
        {
        }
    }

    private static IntPtr AllocUtf8(string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        IntPtr ptr = Marshal.AllocHGlobal(bytes.Length + 1);
        Marshal.Copy(bytes, 0, ptr, bytes.Length);
        Marshal.WriteByte(ptr, bytes.Length, 0);
        return ptr;
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
