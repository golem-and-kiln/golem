using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Avalonia;
using DecompObserver.Models;
using DecompObserver.Platforms;
using DecompObserver.Services;

namespace DecompObserver;

public static class Program
{
    private static readonly string DesktopSuffix = GetSafeDesktopSuffix();
    private static readonly string MutexName = $@"Local\GolemAppSingleInstance_v1_{DesktopSuffix}";
    private static readonly string PipeName = $"GolemAppPipe_v1_{DesktopSuffix}";

    private static MainWindow? _runningWindow;
    private static CancellationTokenSource? _pipeCts;

    [DllImport("user32.dll")]
    private static extern IntPtr GetThreadDesktop(uint dwThreadId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetUserObjectInformationW(IntPtr hObj, int nIndex, StringBuilder pvInfo, int nLength, out int lpnLengthNeeded);

    private static string GetSafeDesktopSuffix()
    {
        if (!OperatingSystem.IsWindows())
            return "default";
        try
        {
            IntPtr hDesk = GetThreadDesktop(GetCurrentThreadId());
            var sb = new StringBuilder(128);
            if (GetUserObjectInformationW(hDesk, 2, sb, sb.Capacity * 2, out _) && sb.Length > 0)
            {
                string raw = sb.ToString();
                var clean = new StringBuilder(raw.Length);
                foreach (char c in raw)
                    clean.Append(char.IsLetterOrDigit(c) ? c : '_');
                return clean.ToString();
            }
        }
        catch { }
        return "Default";
    }

    [STAThread]
    public static int Main(string[] args)
    {
        string? platformArg = null;
        string? gameArg = null;
        string? hubRootArg = null;
        string? viewArg = null;
        string? renderPngArg = null;
        string? renderPortPngArg = null;
        int? stepArg = null;
        bool focusArg = false;
        bool selfTestArg = false;
        bool statusJsonArg = false;
        string? connectGameArg = null;
        string? addRootArg = null;
        string? linkToolIdArg = null;
        string? linkToolPathArg = null;
        string? exportDecompArg = null;
        string? titleArg = null;
        string? outFileArg = null;
        bool noManifestArg = false;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "status" when i == 0:
                    statusJsonArg = true;
                    break;
                case "--json":
                    statusJsonArg = true;
                    break;
                case "--status-json":
                    statusJsonArg = true;
                    break;
                case "--connect-game" when i + 1 < args.Length:
                    connectGameArg = args[++i];
                    break;
                case "--add-root" when i + 1 < args.Length:
                    addRootArg = args[++i];
                    break;
                case "--link-tool" when i + 2 < args.Length:
                    linkToolIdArg = args[++i];
                    linkToolPathArg = args[++i];
                    break;
                case "--export-decomp" when i + 1 < args.Length:
                    exportDecompArg = args[++i];
                    break;
                case "--title" when i + 1 < args.Length:
                    titleArg = args[++i];
                    break;
                case "--out" when i + 1 < args.Length:
                    outFileArg = args[++i];
                    break;
                case "--no-manifest":
                    noManifestArg = true;
                    break;
                case "--platform" when i + 1 < args.Length:
                    platformArg = args[++i];
                    break;
                case "--game" when i + 1 < args.Length:
                    gameArg = args[++i];
                    break;
                case "--view" when i + 1 < args.Length:
                    viewArg = args[++i];
                    break;
                case "--hub-root" when i + 1 < args.Length:
                    hubRootArg = args[++i];
                    break;
                case "--repo-root" when i + 1 < args.Length:
                    hubRootArg ??= args[++i];
                    break;
                case "--step" when i + 1 < args.Length:
                    if (int.TryParse(args[++i], out int parsedStep))
                    {
                        stepArg = parsedStep;
                    }
                    break;
                case "--tab" when i + 1 < args.Length:
                    _ = args[++i]; // Legacy compatibility no-op
                    break;
                case "--layer" when i + 1 < args.Length:
                    _ = args[++i]; // Legacy compatibility no-op
                    break;
                case "--render-png" when i + 1 < args.Length:
                    renderPngArg = args[++i];
                    break;
                case "--render-port-png" when i + 1 < args.Length:
                    renderPortPngArg = args[++i];
                    break;
                case "--focus":
                    focusArg = true;
                    break;
                case "--pin" or "--topmost":
                    break; // Legacy compatibility no-op
                case "--self-test":
                    selfTestArg = true;
                    break;
            }
        }

        if (statusJsonArg
            || !string.IsNullOrWhiteSpace(connectGameArg)
            || !string.IsNullOrWhiteSpace(addRootArg)
            || !string.IsNullOrWhiteSpace(linkToolIdArg)
            || !string.IsNullOrWhiteSpace(exportDecompArg))
        {
            return RunHeadlessCliCommand(
                hubRootArg,
                statusJsonArg,
                connectGameArg,
                addRootArg,
                linkToolIdArg,
                linkToolPathArg,
                exportDecompArg,
                platformArg,
                titleArg,
                noManifestArg,
                outFileArg);
        }

        if (!string.IsNullOrWhiteSpace(renderPngArg) || !string.IsNullOrWhiteSpace(renderPortPngArg) || selfTestArg)
        {
            App.InitialPlatformArg = platformArg;
            App.InitialGameArg = gameArg;
            App.InitialViewArg = viewArg;
            App.ExplicitHubRootArg = hubRootArg;
            App.InitialStepArg = stepArg;
            App.RenderPngPathArg = renderPngArg;
            App.RenderPortPngPathArg = renderPortPngArg;
            App.SelfTestArg = selfTestArg;
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }

        using var mutex = new Mutex(true, MutexName, out bool createdNew);
        if (!createdNew)
        {
            TrySendSummonToExistingInstance(platformArg, gameArg, focusArg, viewArg);
            return 0;
        }

        App.InitialPlatformArg = platformArg;
        App.InitialGameArg = gameArg;
        App.InitialViewArg = viewArg;
        App.ExplicitHubRootArg = hubRootArg;
        App.InitialStepArg = stepArg;

        _pipeCts = new CancellationTokenSource();
        _ = RunNamedPipeServerAsync(_pipeCts.Token);

        try
        {
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            _pipeCts.Cancel();
        }
    }

    public static void RegisterRunningWindow(MainWindow win) => _runningWindow = win;

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    private static void TrySendSummonToExistingInstance(string? platformArg, string? gameArg, bool focus, string? viewArg)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(350);
            string msg = $"SWITCH|{platformArg ?? ""}|{gameArg ?? ""}|{(focus ? "1" : "0")}|{viewArg ?? ""}\n";
            byte[] bytes = Encoding.UTF8.GetBytes(msg);
            client.Write(bytes, 0, bytes.Length);
            client.Flush();
        }
        catch { }
    }

    private static async Task RunNamedPipeServerAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await server.WaitForConnectionAsync(ct);
                using var reader = new StreamReader(server, Encoding.UTF8);
                string? line = await reader.ReadLineAsync(ct);
                if (!string.IsNullOrWhiteSpace(line) && line.StartsWith("SWITCH|", StringComparison.Ordinal))
                {
                    string[] parts = line.Split('|');
                    string? plat = parts.Length > 1 && !string.IsNullOrWhiteSpace(parts[1]) ? parts[1] : null;
                    string? game = parts.Length > 2 && !string.IsNullOrWhiteSpace(parts[2]) ? parts[2] : null;
                    bool focus = parts.Length > 3 && parts[3] == "1";
                    string? view = parts.Length > 4 && !string.IsNullOrWhiteSpace(parts[4]) ? parts[4] : null;
                    _runningWindow?.HandleExternalSummon(plat, game, focus, view);
                }
            }
            catch (OperationCanceledException) { break; }
            catch { await Task.Delay(200, ct).ConfigureAwait(false); }
        }
    }

    private static int RunHeadlessCliCommand(
        string? explicitHubRoot,
        bool statusJson,
        string? connectGamePath,
        string? addRootPath,
        string? linkToolId,
        string? linkToolPath,
        string? exportDecompGame,
        string? platformArg,
        string? titleArg,
        bool noManifest,
        string? outFile)
    {
        var jsonOpts = new JsonSerializerOptions { WriteIndented = true };
        try
        {
            string hubRoot = PlatformRegistry.ResolveHubRoot(explicitHubRoot);
            var registry = new WorkspaceRegistryService();
            var toolchain = new ToolchainManagerService();
            IReadOnlyList<IPlatformProvider> providers = PlatformRegistry.CreateDefaultProviders();

            object? payload = null;

            if (!string.IsNullOrWhiteSpace(connectGamePath))
            {
                FolderInspectionResult inspected = WorkspaceRegistryService.InspectFolder(connectGamePath);
                string resolvedPlat = WorkspaceRegistryService.NormalizePlatformId(platformArg) ?? inspected.DetectedPlatform;
                ConnectedProjectEntry entry = registry.ConnectProject(new ConnectedProjectEntry
                {
                    Title = string.IsNullOrWhiteSpace(titleArg) ? inspected.SuggestedTitle : titleArg.Trim(),
                    Platform = resolvedPlat,
                    RootPath = inspected.RootPath,
                    Mode = inspected.SuggestedMode,
                    WriteLocalManifest = !noManifest,
                    Slots = inspected.DetectedSlots
                });
                var (_, records) = registry.ResolveAllProjects(hubRoot, providers);
                registry.WriteAiContextSnapshot(hubRoot, toolchain, records, resolvedPlat, entry.Title, "workspace");
                payload = new { ok = true, action = "connect-game", project = entry, context_path = registry.ContextFilePath };
            }
            else if (!string.IsNullOrWhiteSpace(addRootPath))
            {
                WatchedRootEntry root = registry.AddWatchedRoot(addRootPath, titleArg);
                var (_, records) = registry.ResolveAllProjects(hubRoot, providers);
                registry.WriteAiContextSnapshot(hubRoot, toolchain, records, PlatformIds.Ps2, null, "workspace");
                payload = new { ok = true, action = "add-root", watched_root = root, total_projects = records.Count, context_path = registry.ContextFilePath };
            }
            else if (!string.IsNullOrWhiteSpace(linkToolId))
            {
                ToolchainToolDef? tool = toolchain.Tools.FirstOrDefault(t => string.Equals(t.Id, linkToolId, StringComparison.OrdinalIgnoreCase));
                if (tool is null)
                {
                    throw new InvalidOperationException($"Unknown toolchain id '{linkToolId}'.");
                }
                ToolchainScanResult scan = toolchain.LinkExternalTool(tool, linkToolPath ?? "", hubRoot);
                var (_, records) = registry.ResolveAllProjects(hubRoot, providers);
                registry.WriteAiContextSnapshot(hubRoot, toolchain, records, PlatformIds.Ps2, null, "toolchain");
                payload = new { ok = true, action = "link-tool", tool_id = tool.Id, scan, context_path = registry.ContextFilePath };
            }
            else if (!string.IsNullOrWhiteSpace(exportDecompGame))
            {
                var (_, records) = registry.ResolveAllProjects(hubRoot, providers);
                ResolvedProjectRecord? targetRec = records.FirstOrDefault(r =>
                    string.Equals(r.Snapshot.Title, exportDecompGame, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(PublishSanitizerService.GetGameSlug(r.Snapshot.Title), PublishSanitizerService.GetGameSlug(exportDecompGame), StringComparison.OrdinalIgnoreCase));
                string? decompDir = targetRec?.Slots.Decomp;
                if ((string.IsNullOrWhiteSpace(decompDir) || !Directory.Exists(decompDir))
                    && !string.IsNullOrWhiteSpace(targetRec?.SemanticDir))
                {
                    string cand = Path.Combine(targetRec.SemanticDir, "decomp");
                    if (Directory.Exists(cand)) decompDir = cand;
                }
                if (targetRec is null || string.IsNullOrWhiteSpace(decompDir) || !Directory.Exists(decompDir))
                {
                    throw new InvalidOperationException($"Decomp project not found for '{exportDecompGame}'.");
                }
                string exportRoot = !string.IsNullOrWhiteSpace(explicitHubRoot)
                    ? hubRoot
                    : (!string.IsNullOrWhiteSpace(targetRec.SemanticDir)
                        && string.Equals(Directory.GetParent(targetRec.SemanticDir)?.Name, "semantic", StringComparison.OrdinalIgnoreCase)
                        && Directory.GetParent(targetRec.SemanticDir)?.Parent is DirectoryInfo gParent
                            ? gParent.FullName
                            : registry.GolemRoot);
                var exportResult = PublishSanitizerService.PrepareCleanGitExportAsync(
                    new SanitizeExportOptions(
                        exportRoot,
                        targetRec.Snapshot.Title,
                        targetRec.Platform,
                        decompDir,
                        null,
                        IncludeBridge: true),
                    msg => Console.WriteLine(msg)).GetAwaiter().GetResult();
                if (!exportResult.Success)
                {
                    throw new InvalidOperationException(exportResult.Error ?? "Sanitized export failed.");
                }
                payload = new
                {
                    ok = true,
                    action = "export-decomp",
                    game = targetRec.Snapshot.Title,
                    export_dir = exportResult.ExportDir,
                    file_count = exportResult.Audit.FileCount,
                    redacted_paths = exportResult.RedactedPaths,
                    audit_passed = exportResult.Audit.Passed
                };
            }
            else if (statusJson)
            {
                var (_, records) = registry.ResolveAllProjects(hubRoot, providers);
                GolemAiContextSnapshot ctx = registry.BuildAiContext(hubRoot, toolchain, records, PlatformIds.Ps2, null, "home");
                registry.WriteAiContextSnapshot(hubRoot, toolchain, records, PlatformIds.Ps2, null, "home");
                payload = ctx;
            }

            string json = JsonSerializer.Serialize(payload, jsonOpts) + "\n";
            if (!string.IsNullOrWhiteSpace(outFile))
            {
                string fullOut = Path.GetFullPath(outFile);
                Directory.CreateDirectory(Path.GetDirectoryName(fullOut)!);
                File.WriteAllText(fullOut, json);
            }
            Console.WriteLine(json);
            return 0;
        }
        catch (Exception ex)
        {
            string errJson = JsonSerializer.Serialize(new { ok = false, error = ex.Message }, jsonOpts) + "\n";
            if (!string.IsNullOrWhiteSpace(outFile))
            {
                try
                {
                    string fullOut = Path.GetFullPath(outFile);
                    Directory.CreateDirectory(Path.GetDirectoryName(fullOut)!);
                    File.WriteAllText(fullOut, errJson);
                }
                catch { }
            }
            Console.Error.WriteLine(errJson);
            return 1;
        }
    }
}
