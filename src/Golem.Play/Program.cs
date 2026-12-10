using Avalonia;

namespace Golem.Play;

public static class Program
{
    public static string? ExplicitDataDir { get; private set; }
    public static int? ExplicitPort { get; private set; }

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
        }

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
