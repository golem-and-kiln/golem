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
    public static bool SkipAutoUpdateArg { get; private set; }
    public static bool PostUpdateArg { get; private set; }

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
            else if (args[i] == "--skip-auto-update")
            {
                SkipAutoUpdateArg = true;
            }
            else if (args[i] == "--post-update")
            {
                PostUpdateArg = true;
            }
        }

        int exitCode = BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        Environment.Exit(exitCode);
        return exitCode;
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
