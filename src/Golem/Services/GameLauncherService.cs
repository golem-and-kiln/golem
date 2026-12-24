using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Golem.Sync;

namespace Golem.Play.Services;

public sealed class LaunchResult
{
    public bool Success { get; set; }
    public bool NeedsProtonDownload { get; set; }
    public bool ProcessAttempted { get; set; }
    public string LaunchMode { get; set; } = "";
    public int ExitCode { get; set; }
    public string Message { get; set; } = "";
    public string DiagnosticsReport { get; set; } = "";
    public List<string> NewInGameReports { get; set; } = [];
    public List<string> ExtraCrashLogPaths { get; set; } = [];
}

public sealed class GameLauncherService
{
    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int PosixKill(int pid, int sig);

    private static readonly object _activeChildLock = new();
    private static Process? _activeChildProcess;
    private static int _activeChildPid;
    private static HandheldStorageManager? _activeSessionStorage;
    private static string? _activeSessionGameId;
    private static string? _activeSessionPlatform;
    private static string? _activeSessionReleaseDir;
    private static string? _activeSessionExeDir;
    private static string? _activeSessionSettingsFile;
    private static string? _activeSessionLogPath;
    private static string? _activeSessionLaunchToken;
    private static string? _activeSessionPrefixDir;
    private static string? _activeSessionProtonScript;
    private static bool _activeSessionUseProton;
    private static bool _activeSessionEnableBugReporting;
    private static volatile bool _hostTerminationInProgress;
    private static volatile string? _hostTerminationReason;

    public static bool ContainsLaunchTokenInProcEnviron(ReadOnlySpan<byte> environBytes, string launchToken)
    {
        if (string.IsNullOrWhiteSpace(launchToken) || environBytes.IsEmpty) return false;
        byte[] target = Encoding.UTF8.GetBytes($"GOLEM_LAUNCH_TOKEN={launchToken}");
        ReadOnlySpan<byte> remaining = environBytes;
        while (!remaining.IsEmpty)
        {
            int nulIdx = remaining.IndexOf((byte)0);
            ReadOnlySpan<byte> entry = nulIdx >= 0 ? remaining[..nulIdx] : remaining;
            if (entry.SequenceEqual(target))
            {
                return true;
            }
            if (nulIdx < 0) break;
            remaining = remaining[(nulIdx + 1)..];
        }
        return false;
    }

    private static bool SafeHasExited(Process proc)
    {
        try
        {
            return proc.HasExited;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return true;
        }
    }

    public static bool IsActiveGameProcessRunning()
    {
        lock (_activeChildLock)
        {
            return _activeChildProcess is { } p && !SafeHasExited(p);
        }
    }

    public static bool IsTargetExeInProcCmdline(string? rawCmdline, string? targetExeFileName)
    {
        if (string.IsNullOrWhiteSpace(rawCmdline) || string.IsNullOrWhiteSpace(targetExeFileName))
        {
            return false;
        }

        int nulIdx = rawCmdline.IndexOf('\0');
        string argv0 = (nulIdx >= 0 ? rawCmdline[..nulIdx] : rawCmdline).Trim().Trim('"');
        if (argv0.Length < targetExeFileName.Length)
        {
            return false;
        }

        if (!argv0.EndsWith(targetExeFileName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (argv0.Length == targetExeFileName.Length)
        {
            return true;
        }

        char prev = argv0[argv0.Length - targetExeFileName.Length - 1];
        return prev is '/' or '\\';
    }

    private static List<int> FindLinuxPidsMatchingTargetExe(string? launchToken, string targetExeFileName, int excludePid)
    {
        var matches = new List<int>();
        if (!OperatingSystem.IsLinux() || string.IsNullOrWhiteSpace(launchToken) || string.IsNullOrWhiteSpace(targetExeFileName))
        {
            return matches;
        }

        foreach (int pid in FindLinuxPidsByLaunchToken(launchToken, excludePid))
        {
            string cmdlinePath = Path.Combine("/proc", pid.ToString(CultureInfo.InvariantCulture), "cmdline");
            try
            {
                string rawCmdline = File.ReadAllText(cmdlinePath, Encoding.UTF8);
                if (IsTargetExeInProcCmdline(rawCmdline, targetExeFileName))
                {
                    matches.Add(pid);
                }
            }
            catch
            {
            }
        }

        return matches;
    }

    public static bool ShouldRetrySilentEarlyFailure(
        bool isCancellationRequested,
        bool isHostTerminating,
        int exitCode,
        TimeSpan elapsed,
        bool hasMeaningfulOutput)
    {
        if (isCancellationRequested || isHostTerminating || exitCode == 0 || elapsed.TotalSeconds >= 10.0 || hasMeaningfulOutput)
        {
            return false;
        }
        return true;
    }

    public static bool ShouldResumeGamepadAfterLaunch(bool hostTerminating, string? hostTerminationReason)
        => !hostTerminating || string.Equals(hostTerminationReason, "user_cancel", StringComparison.OrdinalIgnoreCase);

    private static List<int> FindLinuxPidsByLaunchToken(string? launchToken, int excludePid)
    {
        var pids = new List<int>();
        if (!OperatingSystem.IsLinux() || string.IsNullOrWhiteSpace(launchToken))
        {
            return pids;
        }

        try
        {
            foreach (string procDir in Directory.EnumerateDirectories("/proc"))
            {
                string name = Path.GetFileName(procDir);
                if (!int.TryParse(name, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pid)
                    || pid <= 1
                    || pid == excludePid)
                {
                    continue;
                }

                string envPath = Path.Combine(procDir, "environ");
                try
                {
                    byte[] envBytes = File.ReadAllBytes(envPath);
                    if (ContainsLaunchTokenInProcEnviron(envBytes, launchToken))
                    {
                        pids.Add(pid);
                    }
                }
                catch
                {
                }
            }
        }
        catch
        {
        }

        return pids;
    }

    private static void TryRunWineserverKill(string? protonScript, string prefixDir)
    {
        if (!OperatingSystem.IsLinux() || string.IsNullOrWhiteSpace(prefixDir))
        {
            return;
        }

        string pfxPath = Path.Combine(prefixDir, "pfx");
        if (!Directory.Exists(pfxPath))
        {
            return;
        }

        string? protonDir = !string.IsNullOrWhiteSpace(protonScript) ? Path.GetDirectoryName(protonScript) : null;
        if (string.IsNullOrWhiteSpace(protonDir))
        {
            return;
        }

        string[] candidates =
        [
            Path.Combine(protonDir, "files", "bin", "wineserver"),
            Path.Combine(protonDir, "dist", "bin", "wineserver")
        ];
        string? wineserver = candidates.FirstOrDefault(File.Exists);
        if (string.IsNullOrWhiteSpace(wineserver))
        {
            return;
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = wineserver,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-k");
            psi.Environment["WINEPREFIX"] = pfxPath;
            using Process? helper = Process.Start(psi);
            if (helper is not null && !helper.WaitForExit(400))
            {
                try { helper.Kill(entireProcessTree: true); } catch { }
            }
        }
        catch
        {
        }
    }

    public static bool ShouldShowVerboseTerminal(bool developerMode, bool verbosePcPortTerminalSetting)
        => developerMode && verbosePcPortTerminalSetting;

    public static bool IsNormalUserTerminationExit(
        int exitCode,
        TimeSpan sessionElapsed,
        bool hostTerminating,
        bool hasHardCrashArtifact,
        bool hasFatalLogSignature,
        bool watchdogCleanedUp = false)
    {
        if (exitCode == 0) return true;
        if (hasHardCrashArtifact || hasFatalLogSignature) return false;
        if (hostTerminating || watchdogCleanedUp) return true;

        bool isOsTerminationCode = exitCode is 129 or 130 or 137 or 143 or unchecked((int)0xC000013A);
        return isOsTerminationCode && sessionElapsed >= TimeSpan.FromSeconds(15);
    }

    private readonly HandheldStorageManager _storage;
    private readonly GamepadInputService _gamepad;

    public GameLauncherService(HandheldStorageManager storage, GamepadInputService gamepad)
    {
        _storage = storage;
        _gamepad = gamepad;
    }

    public static void TerminateActiveGameIfRunning(string reason = "host_shutdown")
    {
        Process? proc;
        int pid;
        HandheldStorageManager? storage;
        string? sessionGameId;
        string? sessionPlatform;
        string? sessionReleaseDir;
        string? sessionExeDir;
        string? sessionSettingsFile;
        string? sessionLogPath;
        string? sessionLaunchToken;
        string? sessionPrefixDir;
        string? sessionProtonScript;
        bool sessionUseProton;
        bool sessionEnableBugReporting;
        lock (_activeChildLock)
        {
            _hostTerminationInProgress = true;
            _hostTerminationReason = reason;
            proc = _activeChildProcess;
            pid = _activeChildPid;
            storage = _activeSessionStorage;
            sessionGameId = _activeSessionGameId;
            sessionPlatform = _activeSessionPlatform;
            sessionReleaseDir = _activeSessionReleaseDir;
            sessionExeDir = _activeSessionExeDir;
            sessionSettingsFile = _activeSessionSettingsFile;
            sessionLogPath = _activeSessionLogPath;
            sessionLaunchToken = _activeSessionLaunchToken;
            sessionPrefixDir = _activeSessionPrefixDir;
            sessionProtonScript = _activeSessionProtonScript;
            sessionUseProton = _activeSessionUseProton;
            sessionEnableBugReporting = _activeSessionEnableBugReporting;
            _activeChildProcess = null;
            _activeChildPid = 0;
            _activeSessionStorage = null;
            _activeSessionGameId = null;
            _activeSessionPlatform = null;
            _activeSessionReleaseDir = null;
            _activeSessionExeDir = null;
            _activeSessionSettingsFile = null;
            _activeSessionLogPath = null;
            _activeSessionLaunchToken = null;
            _activeSessionPrefixDir = null;
            _activeSessionProtonScript = null;
            _activeSessionUseProton = false;
            _activeSessionEnableBugReporting = false;
        }

        DateTime shutdownUtc = DateTime.UtcNow;
        if (storage is not null && sessionEnableBugReporting)
        {
            try
            {
                if (string.Equals(reason, "app_update_restart", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(reason, "user_cancel", StringComparison.OrdinalIgnoreCase))
                {
                    BugBundlePacker.ClearActiveLaunchSession(storage);
                }
                else
                {
                    BugBundlePacker.MarkActiveLaunchSessionHostShutdown(storage, reason, shutdownUtc);
                }
            }
            catch
            {
            }
        }

        if (!string.IsNullOrWhiteSpace(sessionLogPath))
        {
            try
            {
                AppendLogLine(sessionLogPath, $"=== Host Shutdown ({reason}) {shutdownUtc:O} ===");
            }
            catch
            {
            }
        }

        if (OperatingSystem.IsLinux())
        {
            if (sessionUseProton && !string.IsNullOrWhiteSpace(sessionPrefixDir))
            {
                TryRunWineserverKill(sessionProtonScript, sessionPrefixDir);
            }

            List<int> tokenPids = FindLinuxPidsByLaunchToken(sessionLaunchToken, Environment.ProcessId);
            foreach (int tp in tokenPids)
            {
                try { _ = PosixKill(tp, 15); } catch { }
            }

            if (tokenPids.Count > 0)
            {
                DateTime waitDeadline = DateTime.UtcNow.AddMilliseconds(250);
                while (DateTime.UtcNow < waitDeadline)
                {
                    if (FindLinuxPidsByLaunchToken(sessionLaunchToken, Environment.ProcessId).Count == 0)
                    {
                        break;
                    }
                    Thread.Sleep(25);
                }
            }
        }

        if (proc is not null)
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                }
            }
            catch
            {
            }
        }
        else if (pid > 0)
        {
            try
            {
                using Process p = Process.GetProcessById(pid);
                if (!p.HasExited) p.Kill(entireProcessTree: true);
            }
            catch
            {
            }
        }

        if (OperatingSystem.IsLinux() && !string.IsNullOrWhiteSpace(sessionLaunchToken))
        {
            foreach (int survivor in FindLinuxPidsByLaunchToken(sessionLaunchToken, Environment.ProcessId))
            {
                try { _ = PosixKill(survivor, 9); } catch { }
            }
        }

        try
        {
            if (sessionUseProton && !string.IsNullOrWhiteSpace(sessionExeDir))
            {
                RestoreDisabledWindowsDxvk(sessionExeDir);
            }
        }
        catch
        {
        }

        try
        {
            if (storage is not null && !string.IsNullOrWhiteSpace(sessionSettingsFile)
                && !string.IsNullOrWhiteSpace(sessionReleaseDir) && !string.IsNullOrWhiteSpace(sessionExeDir))
            {
                SyncModifiedSettingsBack(sessionReleaseDir, sessionExeDir, sessionSettingsFile, storage, sessionGameId, sessionPlatform);
            }
        }
        catch
        {
        }

        try
        {
            if (storage is not null && !string.IsNullOrWhiteSpace(sessionGameId))
            {
                storage.ScanAndMarkLocalPlaySaves(sessionGameId);
            }
        }
        catch
        {
        }
    }

    public static bool RequiresProton(InstalledGameState game, bool forceProton)
    {
        if (!OperatingSystem.IsLinux()) return false;
        bool useNative = !forceProton && game.HasLinuxBinary;
        return !useNative && game.HasWindowsBinary;
    }

    public static string ToProtonPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return path;
        if (path.StartsWith('/'))
        {
            return "Z:" + path.Replace('/', '\\');
        }
        return path;
    }

    public static string? DiscoverProtonScript(string? customProtonPath)
    {
        if (!string.IsNullOrWhiteSpace(customProtonPath) && File.Exists(customProtonPath.Trim()))
        {
            return customProtonPath.Trim();
        }

        if (!OperatingSystem.IsLinux()) return null;

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] steamRoots =
        [
            Path.Combine(home, ".steam", "steam"),
            Path.Combine(home, ".local", "share", "Steam"),
            Path.Combine(home, ".steam", "root")
        ];

        var candidates = new List<(int Priority, string VersionName, string ProtonPath)>();

        foreach (string root in steamRoots.Distinct(StringComparer.Ordinal))
        {
            string commonDir = Path.Combine(root, "steamapps", "common");
            if (Directory.Exists(commonDir))
            {
                foreach (string dir in Directory.EnumerateDirectories(commonDir, "Proton*"))
                {
                    string script = Path.Combine(dir, "proton");
                    if (!File.Exists(script)) continue;
                    string name = Path.GetFileName(dir);
                    int prio = name.Contains("Experimental", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
                    candidates.Add((prio, name, script));
                }
            }

            string compatDir = Path.Combine(root, "compatibilitytools.d");
            if (Directory.Exists(compatDir))
            {
                foreach (string dir in Directory.EnumerateDirectories(compatDir))
                {
                    string script = Path.Combine(dir, "proton");
                    if (!File.Exists(script)) continue;
                    candidates.Add((0, Path.GetFileName(dir), script));
                }
            }
        }

        return candidates
            .OrderByDescending(c => c.Priority)
            .ThenByDescending(c => c.VersionName, StringComparer.OrdinalIgnoreCase)
            .Select(c => c.ProtonPath)
            .FirstOrDefault();
    }

    public async Task<LaunchResult> LaunchGameAsync(
        InstalledGameState game,
        bool forceProton,
        bool developerMode,
        Action<string>? onStatus,
        CancellationToken ct = default,
        bool enableBugReporting = false)
    {
        ReleaseManifest? manifest = game.Manifest;
        if (manifest is null)
        {
            return new LaunchResult { Success = false, Message = "Missing release manifest.json." };
        }

        string? romPath = _storage.ResolveRomPath(manifest);
        bool requiresRom = !string.IsNullOrWhiteSpace(manifest.RomFileName)
            || !string.Equals(manifest.Platform, "pc", StringComparison.OrdinalIgnoreCase);
        if (requiresRom && string.IsNullOrWhiteSpace(romPath))
        {
            return new LaunchResult
            {
                Success = false,
                Message = $"No matching ROM found for {game.GameTitle}. Open Settings → General → Open ROMs Folder and drop your retail ROM/ISO inside."
            };
        }

        string? linuxExe = !string.IsNullOrWhiteSpace(manifest.LinuxRelativeExe)
            ? SyncPathHelper.GetSafeSubPath(game.ActiveReleaseDir, manifest.LinuxRelativeExe)
            : null;
        string? winExe = !string.IsNullOrWhiteSpace(manifest.WindowsRelativeExe)
            ? SyncPathHelper.GetSafeSubPath(game.ActiveReleaseDir, manifest.WindowsRelativeExe)
            : null;

        bool useLinuxNative = OperatingSystem.IsLinux() && !forceProton && linuxExe is not null && File.Exists(linuxExe);
        bool useProton = OperatingSystem.IsLinux() && !useLinuxNative && winExe is not null && File.Exists(winExe);
        bool useWindowsDirect = OperatingSystem.IsWindows() && winExe is not null && File.Exists(winExe);

        if (!useLinuxNative && !useProton && !useWindowsDirect)
        {
            return new LaunchResult
            {
                Success = false,
                Message = "No runnable binary found in this RC release for the current OS."
            };
        }

        List<ProtonManagerService.ProtonLaunchCandidate> protonCandidates = [];
        string? protonScript = null;
        string? protonLogDir = null;
        string? prefixDir = null;
        string? sniperEntry = null;
        if (useProton)
        {
            protonCandidates = ProtonManagerService.ResolveProtonCandidatesForLaunch(_storage);
            protonScript = protonCandidates.FirstOrDefault()?.ProtonScriptPath;
            if (protonCandidates.Count == 0 || string.IsNullOrWhiteSpace(protonScript))
            {
                return new LaunchResult
                {
                    Success = false,
                    NeedsProtonDownload = true,
                    Message = $"Proton runtime ('{_storage.Settings.SelectedProtonVersion}') is required to launch {game.GameTitle} on Linux/SteamOS."
                };
            }
            prefixDir = _storage.GetProtonPrefixDir(game.GameId);
            Directory.CreateDirectory(prefixDir);
            protonLogDir = Path.Combine(prefixDir, "golem_proton_logs");
            try { Directory.CreateDirectory(protonLogDir); } catch { }
            sniperEntry = ProtonManagerService.DiscoverSteamLinuxRuntimeSniper();
        }

        string memcardDir = _storage.GetGameMemcardDir(game.GameId);
        string inGameReportsDir = _storage.GetGameInGameReportsDir(game.GameId);
        string settingsFile = _storage.GetGameSettingsFile(game.GameId);

        string effectiveRomPath = useProton && !string.IsNullOrWhiteSpace(romPath) ? ToProtonPath(romPath) : (romPath ?? "");
        string effectiveMemcardDir = useProton ? ToProtonPath(memcardDir) : memcardDir;

        // Apply per-game Golem controls + rom_path into settings.json before launch
        GameControlsConfig controlsCfg = _storage.LoadOrCreateControls(game.GameId, game.Platform);
        PortControlsTranslator.ApplyControlsToSettingsJson(settingsFile, controlsCfg);
        if (!string.IsNullOrWhiteSpace(effectiveRomPath))
        {
            UpdateSettingsRomPath(settingsFile, effectiveRomPath);
        }

        // Ports resolve userdata/ relative to the directory containing the executable (or its parent).
        string targetExe = useLinuxNative ? linuxExe! : winExe!;
        string exeDir = Path.GetDirectoryName(targetExe) ?? game.ActiveReleaseDir;

        // Safety net: if a PC bundle ever points at a *Patcher.exe, resolve/auto-apply silently to the real game EXE.
        if (string.Equals(manifest.Platform, "pc", StringComparison.OrdinalIgnoreCase)
            && !useLinuxNative
            && Path.GetFileNameWithoutExtension(targetExe).Contains("patcher", StringComparison.OrdinalIgnoreCase))
        {
            string? resolvedGameExe = TryResolveOrAutoApplyPcPatcher(targetExe, exeDir, romPath, useProton, protonScript, onStatus);
            if (!string.IsNullOrWhiteSpace(resolvedGameExe) && File.Exists(resolvedGameExe))
            {
                targetExe = resolvedGameExe;
                winExe = resolvedGameExe;
                exeDir = Path.GetDirectoryName(targetExe) ?? exeDir;
            }
        }

        HashSet<string> beforeReports = enableBugReporting && Directory.Exists(inGameReportsDir)
            ? Directory.EnumerateFiles(inGameReportsDir, "*.zip").Select(Path.GetFileName).Where(n => n != null).Cast<string>().ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        bool copiedSaves = BindSacredUserdataFolders(game.ActiveReleaseDir, exeDir, memcardDir, inGameReportsDir, settingsFile, enableBugReporting);

        string launchMode = useLinuxNative ? "linux-x64" : useProton ? "win-x64 (Proton)" : "win-x64";
        onStatus?.Invoke($"Launching {game.GameTitle} ({game.ActiveVersion}) via {launchMode}...");

        var args = new List<string>();
        if (!string.IsNullOrWhiteSpace(effectiveRomPath))
        {
            args.Add(string.IsNullOrWhiteSpace(manifest.RomArgFlag) ? "--rom" : manifest.RomArgFlag);
            args.Add(effectiveRomPath);
        }
        if (!string.IsNullOrWhiteSpace(manifest.MemcardArgFlag))
        {
            args.Add(manifest.MemcardArgFlag);
            args.Add(effectiveMemcardDir);
        }
        foreach (string extra in manifest.ExtraArgs)
        {
            if (!string.IsNullOrWhiteSpace(extra)) args.Add(extra);
        }

        static bool IsNonZeroId(string? v) =>
            !string.IsNullOrWhiteSpace(v) && !string.Equals(v.Trim(), "0", StringComparison.Ordinal);

        string? existingCompatAppId = Environment.GetEnvironmentVariable("STEAM_COMPAT_APP_ID");
        string? existingSteamAppId = Environment.GetEnvironmentVariable("SteamAppId");
        string? existingSteamGameId = Environment.GetEnvironmentVariable("SteamGameId");
        string compatResolved = IsNonZeroId(existingCompatAppId) ? existingCompatAppId!.Trim()
            : (IsNonZeroId(existingSteamAppId) ? existingSteamAppId!.Trim()
            : (IsNonZeroId(existingSteamGameId) ? existingSteamGameId!.Trim() : "0"));

        (int Width, int Height)? detectedDisplay = DetectCurrentDisplayResolution();
        bool showVerboseTerminal = ShouldShowVerboseTerminal(developerMode, _storage.Settings.VerbosePcPortTerminal);
        string launchToken = Guid.NewGuid().ToString("N");

        ProcessStartInfo BuildAttemptStartInfo(string? activeProtonScript, bool allowSniper, bool enableProtonLogFile)
        {
            var attemptPsi = new ProcessStartInfo
            {
                WorkingDirectory = exeDir,
                UseShellExecute = false,
                RedirectStandardOutput = useWindowsDirect ? !showVerboseTerminal : true,
                RedirectStandardError = useWindowsDirect ? !showVerboseTerminal : true,
                CreateNoWindow = !showVerboseTerminal
            };

            if (useProton)
            {
                TryEnsureUnixExecutable(activeProtonScript);
                string? effectiveSniper = allowSniper ? sniperEntry : null;
                if (!string.IsNullOrWhiteSpace(effectiveSniper))
                {
                    TryEnsureUnixExecutable(effectiveSniper);
                    attemptPsi.FileName = effectiveSniper;
                    attemptPsi.ArgumentList.Add("--verb=waitforexitandrun");
                    attemptPsi.ArgumentList.Add("--");
                    attemptPsi.ArgumentList.Add(activeProtonScript!);
                    attemptPsi.ArgumentList.Add("waitforexitandrun");
                    attemptPsi.ArgumentList.Add(winExe!);
                }
                else
                {
                    attemptPsi.FileName = "python3";
                    attemptPsi.ArgumentList.Add(activeProtonScript!);
                    attemptPsi.ArgumentList.Add("waitforexitandrun");
                    attemptPsi.ArgumentList.Add(winExe!);
                }
                foreach (string a in args) attemptPsi.ArgumentList.Add(a);

                ConfigureProtonEnvironment(
                    attemptPsi.Environment,
                    exeDir,
                    game.ActiveReleaseDir,
                    activeProtonScript!,
                    effectiveSniper,
                    prefixDir!,
                    ProtonManagerService.DiscoverSteamClientRoot(),
                    compatResolved,
                    existingSteamAppId,
                    existingSteamGameId,
                    romPath,
                    _storage.RootDir,
                    memcardDir,
                    protonLogDir!,
                    developerMode,
                    enableProtonLogFile);

                if (!attemptPsi.Environment.ContainsKey("DXVK_CONFIG_FILE"))
                {
                    string[] confCandidates =
                    [
                        Path.Combine(exeDir, "dxvk.conf"),
                        Path.Combine(Directory.GetParent(exeDir)?.FullName ?? exeDir, "dxvk.conf"),
                        Path.Combine(game.ActiveReleaseDir, "win-x64", "dxvk.conf"),
                        Path.Combine(game.ActiveReleaseDir, "dxvk.conf")
                    ];
                    string? dxvkConf = confCandidates.FirstOrDefault(File.Exists);
                    if (!string.IsNullOrWhiteSpace(dxvkConf))
                    {
                        attemptPsi.Environment["DXVK_CONFIG_FILE"] = dxvkConf;
                    }
                }
            }
            else
            {
                TryEnsureUnixExecutable(targetExe);
                attemptPsi.FileName = targetExe;
                foreach (string a in args) attemptPsi.ArgumentList.Add(a);
            }

            attemptPsi.Environment["SDL_GAMECONTROLLER_ALLOW_STEAM_VIRTUAL_GAMEPAD"] = "1";
            attemptPsi.Environment["SDL_GAMECONTROLLER_USE_BUTTON_LABELS"] = "0";
            attemptPsi.Environment["GOLEM_NO_CRASH_DIALOG"] = "1";
            attemptPsi.Environment["GOLEM_LAUNCH_TOKEN"] = launchToken;
            attemptPsi.Environment["GOLEM_VERBOSE_TERMINAL"] = showVerboseTerminal ? "1" : "0";
            attemptPsi.Environment["GOLEM_BUG_REPORT_ENABLED"] = enableBugReporting ? "1" : "0";
            if (detectedDisplay is { Width: > 0, Height: > 0 } dispRes)
            {
                attemptPsi.Environment["GOLEM_DISPLAY_WIDTH"] = dispRes.Width.ToString(CultureInfo.InvariantCulture);
                attemptPsi.Environment["GOLEM_DISPLAY_HEIGHT"] = dispRes.Height.ToString(CultureInfo.InvariantCulture);
                attemptPsi.Environment["GOLEM_DISPLAY_ASPECT"] = ((double)dispRes.Width / dispRes.Height).ToString("F6", CultureInfo.InvariantCulture);
            }
            attemptPsi.Environment["GOLEM_GAMEPAD_MODE"] =
                (SteamShortcutService.IsRunningInsideGamingMode() || _gamepad.IsConnected) ? "1" : "0";
            return attemptPsi;
        }

        string logPath = _storage.GetGameLogPath(game.GameId);
        var diagSb = new StringBuilder();
        diagSb.AppendLine($"Game: {game.GameTitle} ({game.GameId}) | Platform={game.Platform} | RC={game.ActiveVersion}");
        diagSb.AppendLine($"LaunchMode: {launchMode}");
        diagSb.AppendLine($"TargetExe: {targetExe} (Exists={File.Exists(targetExe)})");
        diagSb.AppendLine($"WorkDir: {exeDir} (Exists={Directory.Exists(exeDir)})");
        try
        {
            if (Directory.Exists(exeDir))
            {
                string[] exeDirFiles = Directory.EnumerateFiles(exeDir, "*", SearchOption.TopDirectoryOnly)
                    .Select(f =>
                    {
                        var fi = new FileInfo(f);
                        return $"{fi.Name}({fi.Length}B)";
                    })
                    .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
                    .Take(32)
                    .ToArray();
                diagSb.AppendLine($"ExeDirFiles: {(exeDirFiles.Length > 0 ? string.Join(", ", exeDirFiles) : "<empty>")}");
            }
        }
        catch { }

        long sessionLogStartOffset = 0;
        try { if (File.Exists(logPath)) sessionLogStartOffset = new FileInfo(logPath).Length; } catch { }
        AppendLogLine(logPath, $"=== Session Start {DateTime.UtcNow:O} | {game.GameTitle} {game.ActiveVersion} | {launchMode} | Exe={targetExe} ===");
        string detectedDisplayLabel = detectedDisplay is { } dd ? $"{dd.Width}x{dd.Height}" : "<unknown>";
        diagSb.AppendLine($"DetectedDisplay: {detectedDisplayLabel}");
        if (useProton)
        {
            DisableBundledWindowsDxvkForProton(exeDir, line => AppendLogLine(logPath, line));
            AppendLogLine(logPath, $"[Proton] Detected Linux display resolution: {detectedDisplayLabel}");
            diagSb.AppendLine($"DetectedLinuxDisplay: {detectedDisplayLabel}");
            string candSummary = string.Join(", ", protonCandidates.Select(c => c.IsKnownBroken ? $"{c.Name}(known-broken)" : c.Name));
            AppendLogLine(logPath, $"[ProtonCandidates] {candSummary}");
            diagSb.AppendLine($"ProtonCandidates: {candSummary}");
            diagSb.AppendLine($"SniperEntry: {sniperEntry ?? "<missing>"}");
            diagSb.AppendLine($"SteamClientRoot: {ProtonManagerService.DiscoverSteamClientRoot()}");
            string pfxVerFile = Path.Combine(prefixDir!, "version");
            string pfxVer = File.Exists(pfxVerFile) ? (File.ReadAllText(pfxVerFile).Trim()) : "<none>";
            diagSb.AppendLine($"PrefixDir: {prefixDir} | PfxExists={Directory.Exists(Path.Combine(prefixDir!, "pfx"))} | PrefixVersion={pfxVer}");
            diagSb.AppendLine($"ProtonLogDir: {protonLogDir}");
        }
        string? envSteamAppId = Environment.GetEnvironmentVariable("SteamAppId");
        string? envSteamGameId = Environment.GetEnvironmentVariable("SteamGameId");
        string? envCompatAppId = existingCompatAppId;
        string? sdlGcConfig = Environment.GetEnvironmentVariable("SDL_GAMECONTROLLERCONFIG");
        AppendLogLine(
            logPath,
            $"[Env] SteamAppId={envSteamAppId ?? "<unset>"} | SteamGameId={envSteamGameId ?? "<unset>"} | STEAM_COMPAT_APP_ID={envCompatAppId ?? "<unset>"} | SDL_GAMECONTROLLERCONFIG={(string.IsNullOrEmpty(sdlGcConfig) ? "missing" : $"present(len={sdlGcConfig.Length})")}");
        diagSb.AppendLine($"InheritedEnv: SteamAppId={envSteamAppId ?? "<unset>"} | SteamGameId={envSteamGameId ?? "<unset>"} | STEAM_COMPAT_APP_ID={envCompatAppId ?? "<unset>"}");

        _gamepad.Pause();
        _hostTerminationInProgress = false;
        _hostTerminationReason = null;
        int exitCode = -1;
        DateTime sessionStartUtc = DateTime.UtcNow;
        TimeSpan totalSessionElapsed = TimeSpan.Zero;
        bool processAttempted = true;
        if (enableBugReporting)
        {
            BugBundlePacker.WriteActiveLaunchSession(_storage, new ActiveLaunchSessionRecord
            {
                GameId = game.GameId,
                GameTitle = game.GameTitle,
                Platform = game.Platform,
                ActiveVersion = game.ActiveVersion,
                LaunchMode = launchMode,
                ReleaseDir = game.ActiveReleaseDir,
                ExeDir = exeDir,
                StartedUtc = sessionStartUtc.ToString("O"),
                LogStartOffset = sessionLogStartOffset
            });
        }
        lock (_activeChildLock)
        {
            _activeSessionStorage = _storage;
            _activeSessionGameId = game.GameId;
            _activeSessionPlatform = game.Platform;
            _activeSessionReleaseDir = game.ActiveReleaseDir;
            _activeSessionExeDir = exeDir;
            _activeSessionSettingsFile = settingsFile;
            _activeSessionLogPath = logPath;
            _activeSessionLaunchToken = launchToken;
            _activeSessionPrefixDir = prefixDir;
            _activeSessionProtonScript = protonScript;
            _activeSessionUseProton = useProton;
            _activeSessionEnableBugReporting = enableBugReporting;
        }
        var outputTail = new List<string>(16);
        ProtonManagerService.ProtonLaunchCandidate? lastProtonCandidate = useProton ? protonCandidates[0] : null;
        bool usedFallbackRunner = false;
        bool watchdogCleanedUp = false;
        try
        {
            async Task<(int ExitCode, TimeSpan Elapsed, bool Started, string? ErrorMessage)> RunProcessAttemptAsync(
                string label,
                ProcessStartInfo attemptPsi,
                ProtonManagerService.ProtonLaunchCandidate? cand)
            {
                if (cand is not null)
                {
                    lastProtonCandidate = cand;
                    lock (_activeChildLock)
                    {
                        if (string.Equals(_activeSessionLaunchToken, launchToken, StringComparison.Ordinal))
                        {
                            _activeSessionProtonScript = cand.ProtonScriptPath;
                        }
                    }
                }
                lock (outputTail) outputTail.Clear();
                DateTime attemptStartUtc = DateTime.UtcNow;

                AppendLogLine(logPath, $"[Launch:{label}] WorkDir={exeDir} | ExeExists={File.Exists(targetExe)} | ProtonScript={cand?.ProtonScriptPath ?? "<none>"} | Runner={attemptPsi.FileName}");
                if (useProton)
                {
                    if (attemptPsi.Environment.TryGetValue("DXVK_CONFIG_FILE", out string? cfgPath))
                    {
                        AppendLogLine(logPath, $"[Proton] DXVK_CONFIG_FILE={cfgPath}");
                    }
                    attemptPsi.Environment.TryGetValue("STEAM_COMPAT_INSTALL_PATH", out string? pInstall);
                    attemptPsi.Environment.TryGetValue("STEAM_COMPAT_TOOL_PATHS", out string? pTools);
                    attemptPsi.Environment.TryGetValue("STEAM_COMPAT_DATA_PATH", out string? pData);
                    attemptPsi.Environment.TryGetValue("STEAM_COMPAT_MOUNTS", out string? pMounts);
                    attemptPsi.Environment.TryGetValue("PROTON_LOG", out string? pLogFlag);
                    AppendLogLine(logPath, $"[ProtonEnv] PROTON_LOG={pLogFlag ?? "0"} | INSTALL={pInstall ?? "<unset>"} | TOOLS={pTools ?? "<unset>"} | DATA={pData ?? "<unset>"} | MOUNTS={pMounts ?? "<unset>"}");
                    AppendLogLine(logPath, $"[ProtonArgs] {string.Join(" ", attemptPsi.ArgumentList.Select(a => a.Contains(' ') ? $"\"{a}\"" : a))}");
                }

                using var proc = new Process { StartInfo = attemptPsi, EnableRaisingEvents = true };
                var logGate = new object();
                var crashSnippet = new List<string>(32);
                bool capturingCrash = false;
                bool crashCaptureDone = false;
                string[] crashTriggers =
                [
                    "wine: Unhandled",
                    "Unhandled exception:",
                    "Backtrace:",
                    "[VEH/Crash]",
                    "[FATAL]",
                    "Assertion failed",
                    "Segmentation fault"
                ];
                void RecordCrashLine(string line)
                {
                    if (crashCaptureDone || string.IsNullOrWhiteSpace(line)) return;
                    if (line.Contains("gameoverlayrenderer.so", StringComparison.OrdinalIgnoreCase)
                        || line.Contains("ld.so: object", StringComparison.OrdinalIgnoreCase)
                        || line.Contains("fixme:", StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }
                    if (!capturingCrash)
                    {
                        foreach (string trigger in crashTriggers)
                        {
                            if (line.Contains(trigger, StringComparison.OrdinalIgnoreCase))
                            {
                                capturingCrash = true;
                                break;
                            }
                        }
                        if (!capturingCrash) return;
                    }
                    string probe = line.TrimStart();
                    if (probe.StartsWith("Modules:", StringComparison.Ordinal)
                        || probe.StartsWith("Threads:", StringComparison.Ordinal))
                    {
                        crashCaptureDone = true;
                        return;
                    }
                    if (crashSnippet.Count < 30)
                    {
                        crashSnippet.Add(line.TrimEnd());
                    }
                    else
                    {
                        crashCaptureDone = true;
                    }
                }
                proc.OutputDataReceived += (_, e) =>
                {
                    if (string.IsNullOrEmpty(e.Data)) return;
                    lock (logGate)
                    {
                        AppendLogLine(logPath, e.Data);
                        lock (outputTail)
                        {
                            if (outputTail.Count >= 12) outputTail.RemoveAt(0);
                            outputTail.Add(e.Data);
                            RecordCrashLine(e.Data);
                        }
                    }
                };
                proc.ErrorDataReceived += (_, e) =>
                {
                    if (string.IsNullOrEmpty(e.Data)) return;
                    lock (logGate)
                    {
                        AppendLogLine(logPath, $"[stderr] {e.Data}");
                        lock (outputTail)
                        {
                            if (outputTail.Count >= 12) outputTail.RemoveAt(0);
                            outputTail.Add(e.Data);
                            RecordCrashLine(e.Data);
                        }
                    }
                };

                if (!proc.Start())
                {
                    return (-1, DateTime.UtcNow - attemptStartUtc, false, "Process failed to start.");
                }

                lock (_activeChildLock)
                {
                    _activeChildProcess = proc;
                    try { _activeChildPid = proc.Id; } catch { _activeChildPid = 0; }
                }

                CancellationTokenSource? watchdogCts = null;
                try
                {
                    if (attemptPsi.RedirectStandardOutput) proc.BeginOutputReadLine();
                    if (attemptPsi.RedirectStandardError) proc.BeginErrorReadLine();

                    if (useProton && OperatingSystem.IsLinux() && !string.IsNullOrWhiteSpace(winExe))
                    {
                        string targetExeName = Path.GetFileName(winExe);
                        watchdogCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        CancellationToken wdCt = watchdogCts.Token;
                        string? wdProtonScript = cand?.ProtonScriptPath;
                        string? wdPrefixDir = prefixDir;
                        _ = Task.Run(async () =>
                        {
                            bool sawTargetExe = false;
                            int missingStreak = 0;
                            while (!wdCt.IsCancellationRequested && !SafeHasExited(proc))
                            {
                                try
                                {
                                    await Task.Delay(1000, wdCt).ConfigureAwait(false);
                                }
                                catch (OperationCanceledException)
                                {
                                    break;
                                }

                                if (wdCt.IsCancellationRequested || SafeHasExited(proc)) break;

                                if (FindLinuxPidsMatchingTargetExe(launchToken, targetExeName, Environment.ProcessId).Count > 0)
                                {
                                    sawTargetExe = true;
                                    missingStreak = 0;
                                    continue;
                                }

                                if (sawTargetExe)
                                {
                                    missingStreak++;
                                    if (missingStreak >= 4 && !_hostTerminationInProgress)
                                    {
                                        watchdogCleanedUp = true;
                                        AppendLogLine(logPath, $"[ProtonWatchdog] Target executable '{targetExeName}' exited while Proton wrapper lingered; cleaning up Wine prefix.");
                                        if (!string.IsNullOrWhiteSpace(wdPrefixDir))
                                        {
                                            TryRunWineserverKill(wdProtonScript, wdPrefixDir);
                                        }
                                        List<int> tokenPids = FindLinuxPidsByLaunchToken(launchToken, Environment.ProcessId);
                                        foreach (int tp in tokenPids)
                                        {
                                            try { _ = PosixKill(tp, 15); } catch { }
                                        }
                                        if (tokenPids.Count > 0)
                                        {
                                            try { await Task.Delay(250, wdCt).ConfigureAwait(false); } catch (OperationCanceledException) { }
                                            foreach (int survivor in FindLinuxPidsByLaunchToken(launchToken, Environment.ProcessId))
                                            {
                                                try { _ = PosixKill(survivor, 9); } catch { }
                                            }
                                        }
                                        try
                                        {
                                            if (!SafeHasExited(proc))
                                            {
                                                proc.Kill(entireProcessTree: true);
                                            }
                                        }
                                        catch
                                        {
                                        }
                                        break;
                                    }
                                }
                            }
                        }, wdCt);
                    }

                    await proc.WaitForExitAsync(ct).ConfigureAwait(false);
                }
                finally
                {
                    if (watchdogCts is not null)
                    {
                        try { watchdogCts.Cancel(); } catch { }
                        try { watchdogCts.Dispose(); } catch { }
                    }
                    lock (_activeChildLock)
                    {
                        if (ReferenceEquals(_activeChildProcess, proc))
                        {
                            _activeChildProcess = null;
                            _activeChildPid = 0;
                        }
                    }
                }
                int code = proc.ExitCode;
                TimeSpan elapsed = DateTime.UtcNow - attemptStartUtc;
                AppendLogLine(logPath, $"=== Attempt End ({label}) {DateTime.UtcNow:O} | ExitCode={code} | Elapsed={elapsed.TotalSeconds:F2}s ===");

                diagSb.AppendLine();
                diagSb.AppendLine($"[Attempt: {label}]");
                diagSb.AppendLine($"Runner: {attemptPsi.FileName}");
                if (cand is not null)
                {
                    diagSb.AppendLine($"Proton: {cand.Name} (Managed={cand.IsManaged}, KnownBroken={cand.IsKnownBroken}, Script={cand.ProtonScriptPath})");
                }
                diagSb.AppendLine($"Args: {string.Join(" ", attemptPsi.ArgumentList.Select(a => a.Contains(' ') ? $"\"{a}\"" : a))}");
                if (useProton)
                {
                    foreach (string k in new[] { "PROTON_LOG", "WINEDEBUG", "STEAM_COMPAT_APP_ID", "STEAM_COMPAT_INSTALL_PATH", "STEAM_COMPAT_TOOL_PATHS", "STEAM_COMPAT_DATA_PATH", "STEAM_COMPAT_MOUNTS", "DXVK_CONFIG_FILE", "LD_PRELOAD" })
                    {
                        if (attemptPsi.Environment.TryGetValue(k, out string? evVal) && !string.IsNullOrEmpty(evVal))
                        {
                            diagSb.AppendLine($"Env {k}={evVal}");
                        }
                    }
                }
                diagSb.AppendLine($"Result: ExitCode={code} | Elapsed={elapsed.TotalSeconds:F2}s");
                string[] meaningfulAttemptLines;
                string[] crashExcerptLines;
                lock (outputTail)
                {
                    meaningfulAttemptLines = outputTail
                        .Where(l => !string.IsNullOrWhiteSpace(l)
                                 && !l.Contains("gameoverlayrenderer.so", StringComparison.OrdinalIgnoreCase)
                                 && !l.Contains("ld.so: object", StringComparison.OrdinalIgnoreCase))
                        .TakeLast(15)
                        .ToArray();
                    crashExcerptLines = crashSnippet.ToArray();
                }
                if (crashExcerptLines.Length > 0)
                {
                    diagSb.AppendLine("CapturedCrashExcerpt:");
                    foreach (string cl in crashExcerptLines)
                    {
                        diagSb.AppendLine($"  {cl}");
                    }
                }
                if (meaningfulAttemptLines.Length > 0)
                {
                    diagSb.AppendLine("CapturedOutputTail:");
                    foreach (string ol in meaningfulAttemptLines)
                    {
                        diagSb.AppendLine($"  {ol}");
                    }
                }
                else
                {
                    diagSb.AppendLine("CapturedOutputTail: <none (no meaningful stdout/stderr lines)>");
                }

                return (code, elapsed, true, null);
            }

            if (!useProton)
            {
                var primary = await RunProcessAttemptAsync("Native", BuildAttemptStartInfo(null, allowSniper: false, enableProtonLogFile: false), null).ConfigureAwait(false);
                exitCode = primary.ExitCode;
                if (!primary.Started)
                {
                    return new LaunchResult
                    {
                        Success = false,
                        ProcessAttempted = processAttempted,
                        LaunchMode = launchMode,
                        ExitCode = exitCode,
                        DiagnosticsReport = diagSb.ToString(),
                        ExtraCrashLogPaths = CollectSessionCrashLogs(game.ActiveReleaseDir, exeDir, sessionStartUtc, protonLogDir),
                        Message = primary.ErrorMessage ?? "Process failed to start."
                    };
                }
            }
            else
            {
                ProtonManagerService.ProtonLaunchCandidate primaryCand = protonCandidates[0];
                var attempt = await RunProcessAttemptAsync(
                    "Primary",
                    BuildAttemptStartInfo(primaryCand.ProtonScriptPath, allowSniper: true, enableProtonLogFile: primaryCand.IsKnownBroken),
                    primaryCand).ConfigureAwait(false);
                exitCode = attempt.ExitCode;

                bool IsSilentEarlyFailure((int ExitCode, TimeSpan Elapsed, bool Started, string? ErrorMessage) r)
                {
                    bool hasMeaningful;
                    lock (outputTail) hasMeaningful = HasMeaningfulOutputTail(outputTail);
                    return ShouldRetrySilentEarlyFailure(
                        ct.IsCancellationRequested,
                        _hostTerminationInProgress,
                        r.ExitCode,
                        r.Elapsed,
                        hasMeaningful);
                }

                // Recovery A: If primary runtime failed silently in <10s, fall back to the next Proton runtime (with PROTON_LOG=1)
                if (IsSilentEarlyFailure(attempt))
                {
                    ProtonManagerService.ProtonLaunchCandidate? altCand = protonCandidates
                        .Skip(1)
                        .FirstOrDefault(c => !c.IsKnownBroken)
                        ?? protonCandidates.Skip(1).FirstOrDefault();
                    if (altCand is not null)
                    {
                        usedFallbackRunner = true;
                        onStatus?.Invoke($"Retrying {game.GameTitle} with {altCand.Name}...");
                        AppendLogLine(logPath, $"[ProtonRecovery:A] Primary '{primaryCand.Name}' exited silently (code {attempt.ExitCode} in {attempt.Elapsed.TotalSeconds:F1}s); trying '{altCand.Name}' with PROTON_LOG=1.");
                        attempt = await RunProcessAttemptAsync(
                            "FallbackRuntime",
                            BuildAttemptStartInfo(altCand.ProtonScriptPath, allowSniper: true, enableProtonLogFile: true),
                            altCand).ConfigureAwait(false);
                        exitCode = attempt.ExitCode;
                    }
                }

                // Recovery B: Reset only the Wine prefix (pfx + version; preserves Saves/ROMs/Settings) and retry best runtime
                if (IsSilentEarlyFailure(attempt))
                {
                    ProtonManagerService.ProtonLaunchCandidate repairCand = protonCandidates.FirstOrDefault(c => !c.IsKnownBroken) ?? primaryCand;
                    if (TryResetCorruptedProtonPrefix(prefixDir!, msg => AppendLogLine(logPath, msg)))
                    {
                        usedFallbackRunner = true;
                        onStatus?.Invoke($"Repairing Wine prefix and retrying {game.GameTitle}...");
                        AppendLogLine(logPath, $"[ProtonRecovery:B] Retrying '{repairCand.Name}' after Wine prefix reset (PROTON_LOG=1).");
                        attempt = await RunProcessAttemptAsync(
                            "PrefixReset",
                            BuildAttemptStartInfo(repairCand.ProtonScriptPath, allowSniper: true, enableProtonLogFile: true),
                            repairCand).ConfigureAwait(false);
                        exitCode = attempt.ExitCode;
                    }
                }

                // Recovery C: If Sniper container launch still exited silently in <10s, retry directly via python3
                if (IsSilentEarlyFailure(attempt) && !string.IsNullOrWhiteSpace(sniperEntry))
                {
                    ProtonManagerService.ProtonLaunchCandidate directCand = lastProtonCandidate ?? primaryCand;
                    usedFallbackRunner = true;
                    onStatus?.Invoke($"Retrying {game.GameTitle} directly via Proton (bypassing Sniper)...");
                    AppendLogLine(logPath, $"[ProtonRecovery:C] SteamLinuxRuntime_sniper exited silently; retrying '{directCand.Name}' directly via python3 (PROTON_LOG=1).");
                    attempt = await RunProcessAttemptAsync(
                        "DirectPython",
                        BuildAttemptStartInfo(directCand.ProtonScriptPath, allowSniper: false, enableProtonLogFile: true),
                        directCand).ConfigureAwait(false);
                    exitCode = attempt.ExitCode;
                }

                if (!attempt.Started && exitCode != 0)
                {
                    return new LaunchResult
                    {
                        Success = false,
                        ProcessAttempted = processAttempted,
                        LaunchMode = launchMode,
                        ExitCode = exitCode,
                        DiagnosticsReport = diagSb.ToString(),
                        ExtraCrashLogPaths = CollectSessionCrashLogs(game.ActiveReleaseDir, exeDir, sessionStartUtc, protonLogDir),
                        Message = attempt.ErrorMessage ?? "Process failed to start."
                    };
                }
            }

            totalSessionElapsed = DateTime.UtcNow - sessionStartUtc;
            AppendLogLine(logPath, $"=== Session End {DateTime.UtcNow:O} | ExitCode={exitCode}{(usedFallbackRunner ? $" | FinalRunner={lastProtonCandidate?.Name}" : "")} ===");
        }
        catch (Exception ex)
        {
            AppendLogLine(logPath, $"[FATAL] Launch exception: {ex.Message}");
            diagSb.AppendLine($"FatalException: {ex}");
            return new LaunchResult
            {
                Success = false,
                ProcessAttempted = processAttempted,
                LaunchMode = launchMode,
                ExitCode = exitCode,
                DiagnosticsReport = diagSb.ToString(),
                ExtraCrashLogPaths = CollectSessionCrashLogs(game.ActiveReleaseDir, exeDir, sessionStartUtc, protonLogDir),
                Message = $"Launch failed ({launchMode}): {ex.Message}"
            };
        }
        finally
        {
            lock (_activeChildLock)
            {
                if (ReferenceEquals(_activeSessionStorage, _storage)
                    && string.Equals(_activeSessionGameId, game.GameId, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(_activeSessionLogPath, logPath, StringComparison.Ordinal))
                {
                    _activeSessionStorage = null;
                    _activeSessionGameId = null;
                    _activeSessionPlatform = null;
                    _activeSessionReleaseDir = null;
                    _activeSessionExeDir = null;
                    _activeSessionSettingsFile = null;
                    _activeSessionLogPath = null;
                    _activeSessionLaunchToken = null;
                    _activeSessionPrefixDir = null;
                    _activeSessionProtonScript = null;
                    _activeSessionUseProton = false;
                    _activeSessionEnableBugReporting = false;
                }
            }

            if (ShouldResumeGamepadAfterLaunch(_hostTerminationInProgress, _hostTerminationReason))
            {
                await Task.Delay(400, CancellationToken.None).ConfigureAwait(false);
                _gamepad.Resume();
            }

            if (useProton)
            {
                RestoreDisabledWindowsDxvk(exeDir);
            }

            // Always rescue modified settings.json back to sacred storage (even on Linux/SteamOS symlinks)
            SyncModifiedSettingsBack(game.ActiveReleaseDir, exeDir, settingsFile, _storage, game.GameId, game.Platform);

            // Sync back memcard/reports if Windows copied instead of symlinked
            if (copiedSaves)
            {
                SyncUserdataBack(game.ActiveReleaseDir, exeDir, memcardDir, inGameReportsDir, settingsFile, enableBugReporting);
            }

            // Stamp any newly created or modified saves with origin "Golem"
            _storage.ScanAndMarkLocalPlaySaves(game.GameId);
            if (enableBugReporting)
            {
                BugBundlePacker.ClearActiveLaunchSession(_storage);
            }
        }

        _storage.RecordLaunchOutcome(game.GameId, launchMode, exitCode);

        var newReports = new List<string>();
        if (enableBugReporting && Directory.Exists(inGameReportsDir))
        {
            foreach (string file in Directory.EnumerateFiles(inGameReportsDir, "*.zip"))
            {
                string name = Path.GetFileName(file);
                if (!beforeReports.Contains(name))
                {
                    newReports.Add(file);
                }
            }
        }

        List<string> crashLogs = exitCode == 0
            ? []
            : CollectSessionCrashLogs(game.ActiveReleaseDir, exeDir, sessionStartUtc, protonLogDir);

        bool hasHardCrash = exitCode != 0 && BugBundlePacker.HasHardCrashArtifact(crashLogs);
        bool hasFatalLog = exitCode != 0 && BugBundlePacker.HasFatalLogSignature(
            BugBundlePacker.ReadLogTailForSession(_storage, game.GameId, sessionStartOffset: sessionLogStartOffset, sessionStartedUtc: sessionStartUtc));
        bool treatedAsCleanExit = IsNormalUserTerminationExit(
            exitCode,
            totalSessionElapsed,
            _hostTerminationInProgress,
            hasHardCrash,
            hasFatalLog,
            watchdogCleanedUp: watchdogCleanedUp);

        if (!treatedAsCleanExit && crashLogs.Count > 0)
        {
            diagSb.AppendLine();
            diagSb.AppendLine($"SessionCrashLogsFound ({crashLogs.Count}): {string.Join(", ", crashLogs.Select(Path.GetFileName))}");
        }

        if (!treatedAsCleanExit && !HasMeaningfulOutputTail(outputTail))
        {
            List<string> probeLogs = crashLogs;
            foreach (string extraFile in probeLogs)
            {
                try
                {
                    if (!File.Exists(extraFile)) continue;
                    string[] tailLines = File.ReadLines(extraFile)
                        .Where(l => !string.IsNullOrWhiteSpace(l))
                        .TakeLast(40)
                        .ToArray();
                    if (tailLines.Length == 0) continue;
                    string fileLabel = Path.GetFileName(extraFile);
                    AppendLogLine(logPath, $"--- Tail of {fileLabel} ---");
                    foreach (string tl in tailLines)
                    {
                        AppendLogLine(logPath, $"[{fileLabel}] {tl}");
                    }
                    outputTail.Add($"[{fileLabel}] {string.Join(" | ", tailLines.TakeLast(8))}");
                }
                catch
                {
                }
            }
        }

        string tailDetail = outputTail.Count > 0 ? $"\n\nLast output:\n{string.Join("\n", outputTail)}" : "";
        string brokenProtonHint = (!treatedAsCleanExit && useProton && lastProtonCandidate?.IsKnownBroken == true)
            ? "\n\nNote: The installed GE-Proton release is known to be broken upstream. Open Settings -> Proton Compatibility -> Check for Proton Update (or run Steam Proton)."
            : "";
        bool wasUserCancel = treatedAsCleanExit
            && string.Equals(_hostTerminationReason, "user_cancel", StringComparison.OrdinalIgnoreCase);
        return new LaunchResult
        {
            Success = treatedAsCleanExit,
            ProcessAttempted = processAttempted,
            LaunchMode = launchMode,
            ExitCode = exitCode,
            NewInGameReports = newReports,
            ExtraCrashLogPaths = treatedAsCleanExit ? [] : crashLogs,
            DiagnosticsReport = treatedAsCleanExit ? "" : diagSb.ToString(),
            Message = wasUserCancel
                ? $"Closed {game.GameTitle}."
                : exitCode == 0
                    ? $"Exited cleanly ({launchMode})."
                    : treatedAsCleanExit
                        ? $"Session closed ({launchMode}, code {exitCode})."
                        : $"{game.GameTitle} exited with code {exitCode} ({launchMode}).{tailDetail}{brokenProtonHint}"
        };
    }

    private static bool BindSacredUserdataFolders(
        string releaseDir,
        string exeDir,
        string sacredMemcardDir,
        string sacredReportsDir,
        string sacredSettingsFile,
        bool developerMode)
    {
        bool usedCopyFallback = false;
        // Bind in both release root and exeDir/userdata so ports resolving either ../userdata or ./userdata share the sacred folders
        var userdataDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.Combine(releaseDir, "userdata"),
            Path.Combine(exeDir, "userdata")
        };

        if (!File.Exists(sacredSettingsFile))
        {
            string? seed = userdataDirs
                .Select(ud => Path.Combine(ud, "settings.json"))
                .Where(File.Exists)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(seed))
            {
                string? sacredParent = Path.GetDirectoryName(sacredSettingsFile);
                if (!string.IsNullOrWhiteSpace(sacredParent)) Directory.CreateDirectory(sacredParent);
                File.Copy(seed, sacredSettingsFile, overwrite: true);
                try { File.SetLastWriteTimeUtc(sacredSettingsFile, File.GetLastWriteTimeUtc(seed)); } catch { }
            }
        }

        foreach (string ud in userdataDirs)
        {
            Directory.CreateDirectory(ud);
            if (!TryCreateDirSymlink(Path.Combine(ud, "memcard"), sacredMemcardDir))
            {
                CopyDirectoryContents(sacredMemcardDir, Path.Combine(ud, "memcard"));
                usedCopyFallback = true;
            }

            if (developerMode)
            {
                if (!TryCreateDirSymlink(Path.Combine(ud, "reports"), sacredReportsDir))
                {
                    Directory.CreateDirectory(Path.Combine(ud, "reports"));
                    usedCopyFallback = true;
                }
            }

            if (File.Exists(sacredSettingsFile))
            {
                string localSettings = Path.Combine(ud, "settings.json");
                File.Copy(sacredSettingsFile, localSettings, overwrite: true);
                try { File.SetLastWriteTimeUtc(localSettings, File.GetLastWriteTimeUtc(sacredSettingsFile)); } catch { }
            }
        }

        return usedCopyFallback;
    }

    public static bool SyncModifiedSettingsBack(
        string releaseDir,
        string exeDir,
        string sacredSettingsFile,
        HandheldStorageManager? storage = null,
        string? gameId = null,
        string? platform = null)
    {
        try
        {
            var candidatePaths = new[] { Path.Combine(exeDir, "userdata", "settings.json"), Path.Combine(releaseDir, "userdata", "settings.json") }
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var existingCandidates = candidatePaths.Where(File.Exists).ToList();
            if (existingCandidates.Count == 0)
            {
                return false;
            }

            string? chosen = null;
            if (!File.Exists(sacredSettingsFile))
            {
                chosen = existingCandidates
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .FirstOrDefault();
            }
            else
            {
                byte[] sacredBytes = File.ReadAllBytes(sacredSettingsFile);
                var modified = new List<(string Path, DateTime WriteUtc)>();
                foreach (string cand in existingCandidates)
                {
                    try
                    {
                        byte[] candBytes = File.ReadAllBytes(cand);
                        if (!candBytes.AsSpan().SequenceEqual(sacredBytes))
                        {
                            modified.Add((cand, File.GetLastWriteTimeUtc(cand)));
                        }
                    }
                    catch
                    {
                    }
                }
                chosen = modified
                    .OrderByDescending(m => m.WriteUtc)
                    .Select(m => m.Path)
                    .FirstOrDefault();
            }

            if (string.IsNullOrWhiteSpace(chosen))
            {
                return false;
            }

            DateTime chosenWriteUtc = File.GetLastWriteTimeUtc(chosen);
            string? sacredParent = Path.GetDirectoryName(sacredSettingsFile);
            if (!string.IsNullOrWhiteSpace(sacredParent)) Directory.CreateDirectory(sacredParent);
            File.Copy(chosen, sacredSettingsFile, overwrite: true);
            try { File.SetLastWriteTimeUtc(sacredSettingsFile, chosenWriteUtc); } catch { }

            foreach (string cand in candidatePaths)
            {
                if (string.Equals(cand, chosen, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    string? candParent = Path.GetDirectoryName(cand);
                    if (!string.IsNullOrWhiteSpace(candParent)) Directory.CreateDirectory(candParent);
                    File.Copy(chosen, cand, overwrite: true);
                    try { File.SetLastWriteTimeUtc(cand, chosenWriteUtc); } catch { }
                }
                catch
                {
                }
            }

            if (storage is not null && !string.IsNullOrWhiteSpace(gameId) && !string.IsNullOrWhiteSpace(platform))
            {
                try
                {
                    string rawJson = File.ReadAllText(sacredSettingsFile);
                    if (JsonNode.Parse(rawJson) is JsonObject rootObj
                        && rootObj["controls"] is JsonObject ctrlObj
                        && ctrlObj["action_bindings"] is JsonArray abArr
                        && abArr.Count > 0)
                    {
                        GameControlsConfig updatedControls = PortControlsTranslator.LoadFromSettingsJson(sacredSettingsFile, gameId, platform);
                        if (updatedControls.Bindings.Count > 0)
                        {
                            storage.SaveControls(updatedControls);
                        }
                    }
                }
                catch
                {
                }
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void SyncUserdataBack(
        string releaseDir,
        string exeDir,
        string sacredMemcardDir,
        string sacredReportsDir,
        string sacredSettingsFile,
        bool enableBugReporting)
    {
        _ = sacredSettingsFile;
        string[] userdataDirs = [Path.Combine(exeDir, "userdata"), Path.Combine(releaseDir, "userdata")];
        foreach (string ud in userdataDirs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string localMem = Path.Combine(ud, "memcard");
            if (Directory.Exists(localMem) && !IsSymlink(localMem))
            {
                CopyDirectoryIfNewer(localMem, sacredMemcardDir);
            }

            if (enableBugReporting)
            {
                string localRep = Path.Combine(ud, "reports");
                if (Directory.Exists(localRep) && !IsSymlink(localRep))
                {
                    CopyDirectoryIfNewer(localRep, sacredReportsDir);
                }
            }
        }
    }

    internal static bool TryCreateDirSymlink(string linkPath, string targetPath)
    {
        if (!OperatingSystem.IsLinux()) return false;
        try
        {
            if (Directory.Exists(linkPath))
            {
                var info = new DirectoryInfo(linkPath);
                if (info.LinkTarget is not null)
                {
                    if (string.Equals(info.LinkTarget, targetPath, StringComparison.Ordinal)) return true;
                    Directory.Delete(linkPath);
                }
                else
                {
                    CopyMissingFilesOnly(linkPath, targetPath);
                    Directory.Delete(linkPath, recursive: true);
                }
            }
            Directory.CreateSymbolicLink(linkPath, targetPath);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsSymlink(string path)
    {
        try
        {
            return new DirectoryInfo(path).LinkTarget is not null;
        }
        catch
        {
            return false;
        }
    }

    private static void CopyDirectoryContents(string srcDir, string dstDir)
    {
        Directory.CreateDirectory(dstDir);
        if (!Directory.Exists(srcDir)) return;
        foreach (string file in Directory.EnumerateFiles(srcDir, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(srcDir, file);
            string dest = Path.Combine(dstDir, rel);
            string? parent = Path.GetDirectoryName(dest);
            if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
            File.Copy(file, dest, overwrite: true);
            File.SetLastWriteTimeUtc(dest, File.GetLastWriteTimeUtc(file));
        }
    }

    private static void CopyDirectoryIfNewer(string srcDir, string dstDir)
    {
        Directory.CreateDirectory(dstDir);
        if (!Directory.Exists(srcDir)) return;
        foreach (string file in Directory.EnumerateFiles(srcDir, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(srcDir, file);
            string dest = Path.Combine(dstDir, rel);
            string? parent = Path.GetDirectoryName(dest);
            if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
            if (!File.Exists(dest) || File.GetLastWriteTimeUtc(file) > File.GetLastWriteTimeUtc(dest))
            {
                File.Copy(file, dest, overwrite: true);
                File.SetLastWriteTimeUtc(dest, File.GetLastWriteTimeUtc(file));
            }
        }
    }

    internal static void CopyMissingFilesOnly(string srcDir, string dstDir)
    {
        Directory.CreateDirectory(dstDir);
        if (!Directory.Exists(srcDir)) return;
        foreach (string file in Directory.EnumerateFiles(srcDir, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(srcDir, file);
            string dest = Path.Combine(dstDir, rel);
            string? parent = Path.GetDirectoryName(dest);
            if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
            if (!File.Exists(dest))
            {
                File.Copy(file, dest, overwrite: false);
                File.SetLastWriteTimeUtc(dest, File.GetLastWriteTimeUtc(file));
            }
        }
    }

    private static void UpdateSettingsRomPath(string settingsPath, string romPath)
    {
        try
        {
            JsonObject root;
            if (File.Exists(settingsPath))
            {
                root = JsonNode.Parse(File.ReadAllText(settingsPath)) as JsonObject ?? new JsonObject();
            }
            else
            {
                root = new JsonObject();
            }

            root["rom_path"] = romPath;

            Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
            using var ms = new MemoryStream();
            using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
            {
                root.WriteTo(writer);
            }
            File.WriteAllBytes(settingsPath, ms.ToArray());
        }
        catch
        {
        }
    }

    internal static string FilterLdPreloadForProton(string? ldPreload)
    {
        if (string.IsNullOrWhiteSpace(ldPreload)) return "";
        var kept = ldPreload
            .Split([':', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Where(entry => !entry.Contains("gameoverlayrenderer.so", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.Ordinal);
        return string.Join(":", kept);
    }

    internal static void ConfigureProtonEnvironment(
        IDictionary<string, string?> env,
        string exeDir,
        string releaseDir,
        string protonScriptPath,
        string? sniperEntryPath,
        string prefixDir,
        string steamClientRoot,
        string compatAppId,
        string? existingSteamAppId,
        string? existingSteamGameId,
        string? romPath,
        string storageRoot,
        string memcardDir,
        string protonLogDir,
        bool developerMode,
        bool enableProtonLogFile = false)
    {
        env["STEAM_COMPAT_CLIENT_INSTALL_PATH"] = steamClientRoot;
        env["STEAM_COMPAT_DATA_PATH"] = prefixDir;
        env["STEAM_COMPAT_APP_ID"] = compatAppId;
        env["STEAM_COMPAT_INSTALL_PATH"] = exeDir;

        string? protonDir = Path.GetDirectoryName(protonScriptPath);
        string? sniperDir = !string.IsNullOrWhiteSpace(sniperEntryPath) ? Path.GetDirectoryName(sniperEntryPath) : null;
        var toolPaths = new List<string>();
        if (!string.IsNullOrWhiteSpace(protonDir)) toolPaths.Add(protonDir);
        if (!string.IsNullOrWhiteSpace(sniperDir) && !toolPaths.Contains(sniperDir, StringComparer.Ordinal))
        {
            toolPaths.Add(sniperDir);
        }
        if (toolPaths.Count > 0)
        {
            env["STEAM_COMPAT_TOOL_PATHS"] = string.Join(":", toolPaths);
        }

        string? romDir = !string.IsNullOrWhiteSpace(romPath) ? Path.GetDirectoryName(romPath) : null;
        string[] candidateMounts = [storageRoot, releaseDir, exeDir, romDir ?? "", memcardDir];
        var mountPaths = new List<string>();
        foreach (string m in candidateMounts)
        {
            if (string.IsNullOrWhiteSpace(m) || !Directory.Exists(m)) continue;
            if (!mountPaths.Contains(m, StringComparer.Ordinal))
            {
                mountPaths.Add(m);
            }
        }
        if (mountPaths.Count > 0)
        {
            env["STEAM_COMPAT_MOUNTS"] = string.Join(":", mountPaths);
        }

        if (string.IsNullOrWhiteSpace(existingSteamAppId))
        {
            env["SteamAppId"] = compatAppId;
        }
        if (string.IsNullOrWhiteSpace(existingSteamGameId))
        {
            env["SteamGameId"] = compatAppId;
        }

        // Stream Proton/Wine/game stderr & stdout directly to pipes so port.log + crash capture never go blind;
        // fallback recovery attempts enable PROTON_LOG=1 into protonLogDir for deep diagnostics.
        env["PROTON_LOG"] = enableProtonLogFile ? "1" : "0";
        if (!string.IsNullOrWhiteSpace(protonLogDir))
        {
            env["PROTON_LOG_DIR"] = protonLogDir;
        }
        env["WINEDEBUG"] = developerMode ? "err+all,fixme-all" : "err+all";

        // Strip Golem UI scaling & all inherited container/runtime vars that break nested Sniper/Proton spawns.
        env.Remove("AVALONIA_GLOBAL_SCALE_FACTOR");
        env.Remove("AVALONIA_SCREEN_SCALE_FACTORS");
        env.Remove("PYTHONHOME");
        env.Remove("PYTHONPATH");
        env.Remove("STEAM_RUNTIME");
        env.Remove("STEAM_RUNTIME_LIBRARY_PATH");
        env.Remove("LD_LIBRARY_PATH");
        foreach (string k in env.Keys
                     .Where(k => k.StartsWith("PRESSURE_VESSEL_", StringComparison.Ordinal)
                                 || k.StartsWith("SRT_", StringComparison.Ordinal))
                     .ToList())
        {
            env.Remove(k);
        }

        string? inheritedLdPreload = env.TryGetValue("LD_PRELOAD", out string? envLd)
            ? envLd
            : Environment.GetEnvironmentVariable("LD_PRELOAD");
        string filteredLdPreload = FilterLdPreloadForProton(inheritedLdPreload);
        if (string.IsNullOrEmpty(filteredLdPreload))
        {
            env.Remove("LD_PRELOAD");
        }
        else
        {
            env["LD_PRELOAD"] = filteredLdPreload;
        }

        // Automatically enable native-first Wine DLL overrides for bundled Windows wrapper/shim DLLs
        // (e.g., dgVoodoo2 DDraw.dll/D3DImm.dll, D3DRM.DLL, dinput8.dll, etc.)
        string? mergedOverrides = BuildProtonDllOverrides(exeDir, env.TryGetValue("WINEDLLOVERRIDES", out string? existingOverrides) ? existingOverrides : null);
        if (!string.IsNullOrWhiteSpace(mergedOverrides))
        {
            env["WINEDLLOVERRIDES"] = mergedOverrides;
        }
    }

    private static readonly string[] KnownWrapperDllBaseNames =
    [
        "ddraw", "d3dimm", "d3drm", "d3d8", "dinput", "dinput8",
        "dsound", "winmm", "eax", "version", "xinput1_3", "xinput1_4", "binkw32"
    ];

    internal static string? BuildProtonDllOverrides(string exeDir, string? existingOverrides)
    {
        if (string.IsNullOrWhiteSpace(exeDir) || !Directory.Exists(exeDir))
        {
            return existingOverrides;
        }

        var found = new List<string>();
        try
        {
            var present = Directory.EnumerateFiles(exeDir, "*.dll", SearchOption.TopDirectoryOnly)
                .Select(f => Path.GetFileNameWithoutExtension(f).ToLowerInvariant())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (string dllName in KnownWrapperDllBaseNames)
            {
                if (present.Contains(dllName))
                {
                    found.Add(dllName);
                }
            }
        }
        catch { }

        if (found.Count == 0)
        {
            return existingOverrides;
        }

        var parts = new List<string>();
        var existingSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(existingOverrides))
        {
            foreach (string p in existingOverrides.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                parts.Add(p);
                int eq = p.IndexOf('=');
                if (eq > 0)
                {
                    foreach (string name in p[..eq].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        existingSet.Add(name);
                    }
                }
            }
        }

        var toAdd = found.Where(n => !existingSet.Contains(n)).ToList();
        if (toAdd.Count > 0)
        {
            parts.Add($"{string.Join(",", toAdd)}=n,b");
        }

        return parts.Count > 0 ? string.Join(";", parts) : null;
    }

    private static string? TryResolveOrAutoApplyPcPatcher(
        string patcherExe,
        string exeDir,
        string? romPath,
        bool useProton,
        string? protonScript,
        Action<string>? onStatus)
    {
        static string? FindSiblingGameExe(string dir, string excludeExe)
        {
            try
            {
                return Directory.EnumerateFiles(dir, "*.exe", SearchOption.TopDirectoryOnly)
                    .Where(f => !string.Equals(f, excludeExe, StringComparison.OrdinalIgnoreCase)
                             && !Path.GetFileNameWithoutExtension(f).Contains("patcher", StringComparison.OrdinalIgnoreCase)
                             && !Path.GetFileNameWithoutExtension(f).Contains("unins", StringComparison.OrdinalIgnoreCase)
                             && !Path.GetFileNameWithoutExtension(f).Contains("setup", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(f => { try { return new FileInfo(f).Length; } catch { return 0L; } })
                    .FirstOrDefault();
            }
            catch { return null; }
        }

        string? existing = FindSiblingGameExe(exeDir, patcherExe);
        if (!string.IsNullOrWhiteSpace(existing))
        {
            return existing;
        }

        if (string.IsNullOrWhiteSpace(romPath) || !File.Exists(romPath))
        {
            return null;
        }

        onStatus?.Invoke("Applying bundled PC game patch automatically...");
        try
        {
            string buildDir = exeDir;
            string cliArgs = $"--cli --iso \"{romPath}\" --build \"{buildDir}\"";
            var psi = new ProcessStartInfo
            {
                WorkingDirectory = exeDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            if (useProton && !string.IsNullOrWhiteSpace(protonScript))
            {
                psi.FileName = "python3";
                psi.ArgumentList.Add(protonScript);
                psi.ArgumentList.Add("waitforexitandrun");
                psi.ArgumentList.Add(patcherExe);
                psi.ArgumentList.Add("--cli");
                psi.ArgumentList.Add("--iso");
                psi.ArgumentList.Add(ToProtonPath(romPath));
                psi.ArgumentList.Add("--build");
                psi.ArgumentList.Add(ToProtonPath(buildDir));
            }
            else
            {
                psi.FileName = patcherExe;
                psi.Arguments = cliArgs;
            }
            using Process? p = Process.Start(psi);
            if (p is not null)
            {
                p.WaitForExit(180_000);
            }
        }
        catch { }

        return FindSiblingGameExe(exeDir, patcherExe);
    }

    private static void TryEnsureUnixExecutable(string? path)
    {
        if (!OperatingSystem.IsLinux() || string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        try
        {
            UnixFileMode mode = File.GetUnixFileMode(path);
            UnixFileMode target = mode | UnixFileMode.UserExecute;
            if (mode != target)
            {
                File.SetUnixFileMode(path, target);
            }
        }
        catch
        {
        }
    }

    private static bool TryResetCorruptedProtonPrefix(string prefixDir, Action<string> log)
    {
        bool removedAny = false;
        try
        {
            string pfxPath = Path.Combine(prefixDir, "pfx");
            if (Directory.Exists(pfxPath))
            {
                Directory.Delete(pfxPath, recursive: true);
                removedAny = true;
            }
        }
        catch (Exception ex)
        {
            log($"[ProtonRecovery] Warning deleting pfx: {ex.Message}");
        }

        foreach (string marker in new[] { "version", "tracked_files", "config_info" })
        {
            try
            {
                string markerPath = Path.Combine(prefixDir, marker);
                if (File.Exists(markerPath))
                {
                    File.Delete(markerPath);
                    removedAny = true;
                }
            }
            catch
            {
            }
        }

        if (removedAny)
        {
            log($"[ProtonRecovery] Cleared corrupted Wine prefix metadata under '{prefixDir}' (Saves/ROMs/Settings preserved).");
        }
        return removedAny;
    }

    private static bool HasMeaningfulOutputTail(IReadOnlyList<string> lines)
    {
        foreach (string l in lines)
        {
            if (string.IsNullOrWhiteSpace(l)) continue;
            if (l.Contains("gameoverlayrenderer.so", StringComparison.OrdinalIgnoreCase)) continue;
            if (l.Contains("ld.so: object", StringComparison.OrdinalIgnoreCase)) continue;
            return true;
        }
        return false;
    }

    internal static List<string> CollectSessionCrashLogs(string releaseDir, string exeDir, DateTime sessionStartUtc, string? extraSearchDir = null)
    {
        var results = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        DateTime cutoffUtc = sessionStartUtc.AddSeconds(-5);

        void TryAddIfRecent(string? path, bool alwaysIfExists = false)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                string full = Path.GetFullPath(path);
                if (!File.Exists(full)) return;
                if (!alwaysIfExists && File.GetLastWriteTimeUtc(full) < cutoffUtc) return;
                string resolved = new FileInfo(full).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? full;
                if (seen.Add(resolved)) results.Add(full);
            }
            catch
            {
            }
        }

        string? parentDir = Directory.GetParent(exeDir)?.FullName;
        string[] baseDirs = new[] { exeDir, parentDir, Path.Combine(releaseDir, "win-x64") }
            .Where(d => !string.IsNullOrWhiteSpace(d) && Directory.Exists(d))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray()!;

        foreach (string dir in baseDirs)
        {
            TryAddIfRecent(Path.Combine(dir, "error.log"));
            TryAddIfRecent(Path.Combine(dir, "userdata", "error.log"));
            TryAddIfRecent(Path.Combine(dir, "log.txt"));

            string logsSub = Path.Combine(dir, "User Data", "Logs");
            if (Directory.Exists(logsSub))
            {
                try
                {
                    foreach (string logFile in Directory.EnumerateFiles(logsSub, "*.log", SearchOption.TopDirectoryOnly))
                    {
                        TryAddIfRecent(logFile);
                    }
                }
                catch
                {
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(extraSearchDir) && Directory.Exists(extraSearchDir))
        {
            try
            {
                foreach (string logFile in Directory.EnumerateFiles(extraSearchDir, "steam-*.log", SearchOption.TopDirectoryOnly))
                {
                    TryAddIfRecent(logFile);
                }
            }
            catch
            {
            }
        }

        if (OperatingSystem.IsLinux())
        {
            try
            {
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrWhiteSpace(home) && Directory.Exists(home))
                {
                    string? latestSteamLog = Directory.EnumerateFiles(home, "steam-*.log", SearchOption.TopDirectoryOnly)
                        .Where(p => File.GetLastWriteTimeUtc(p) >= cutoffUtc)
                        .OrderByDescending(File.GetLastWriteTimeUtc)
                        .FirstOrDefault();
                    TryAddIfRecent(latestSteamLog);
                }
            }
            catch
            {
            }
        }

        return results;
    }

    private static void AppendLogLine(string logPath, string line)
    {
        try
        {
            string? parent = Path.GetDirectoryName(logPath);
            if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
            File.AppendAllText(logPath, line + Environment.NewLine, Encoding.UTF8);
        }
        catch
        {
        }
    }

    private const string DisabledWinDxvkSuffix = ".win_dxvk_disabled";
    private static readonly string[] BundledDxvkDllNames = ["d3d9.dll", "d3d10core.dll", "d3d11.dll", "dxgi.dll"];

    internal static void DisableBundledWindowsDxvkForProton(string exeDir, Action<string>? log = null)
    {
        if (string.IsNullOrWhiteSpace(exeDir) || !Directory.Exists(exeDir)) return;
        foreach (string dllName in BundledDxvkDllNames)
        {
            string dllPath = Path.Combine(exeDir, dllName);
            string disabledPath = dllPath + DisabledWinDxvkSuffix;
            if (!File.Exists(dllPath) || File.Exists(disabledPath)) continue;
            try
            {
                if (!ContainsAsciiMarker(dllPath, "DXVK"u8) && !ContainsAsciiMarker(dllPath, "dxvk.conf"u8))
                {
                    continue;
                }
                File.Move(dllPath, disabledPath);
                log?.Invoke($"[Proton] Temporarily disabled bundled Windows DXVK '{dllName}' so Proton uses its native DXVK.");
            }
            catch (Exception ex)
            {
                log?.Invoke($"[Proton] Warning: failed to disable bundled Windows DXVK '{dllName}': {ex.Message}");
            }
        }
    }

    internal static void RestoreDisabledWindowsDxvk(string exeDir)
    {
        if (string.IsNullOrWhiteSpace(exeDir) || !Directory.Exists(exeDir)) return;
        foreach (string dllName in BundledDxvkDllNames)
        {
            string dllPath = Path.Combine(exeDir, dllName);
            string disabledPath = dllPath + DisabledWinDxvkSuffix;
            if (!File.Exists(disabledPath) || File.Exists(dllPath)) continue;
            try
            {
                File.Move(disabledPath, dllPath);
            }
            catch
            {
            }
        }
    }

    private static bool ContainsAsciiMarker(string filePath, ReadOnlySpan<byte> marker)
    {
        if (marker.Length == 0) return false;
        byte[] buffer = new byte[1024 * 1024];
        int overlap = marker.Length - 1;
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        int carry = 0;
        while (true)
        {
            int read = fs.Read(buffer, carry, buffer.Length - carry);
            int total = carry + read;
            if (total < marker.Length) return false;
            if (buffer.AsSpan(0, total).IndexOf(marker) >= 0) return true;
            if (read == 0) return false;
            Buffer.BlockCopy(buffer, total - overlap, buffer, 0, overlap);
            carry = overlap;
        }
    }

    internal static bool IsHandheldGamescopeSession()
    {
        return !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GAMESCOPE_WAYLAND_DISPLAY"))
            || string.Equals(Environment.GetEnvironmentVariable("SteamDeck"), "1", StringComparison.Ordinal);
    }

    internal static (int Width, int Height) NormalizeHandheldDisplayResolution(
        int width,
        int height,
        bool isHandheldGamescope)
    {
        if (isHandheldGamescope && width > 0 && height > 0 && width < height)
        {
            return (height, width);
        }
        return (width, height);
    }

    internal static (int Width, int Height)? DetectLinuxDisplayResolution()
    {
        if (!OperatingSystem.IsLinux()) return null;

        bool handheldGamescope = IsHandheldGamescopeSession();

        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "xrandr",
                    Arguments = "--current",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            if (proc.Start())
            {
                string output = proc.StandardOutput.ReadToEnd();
                if (proc.WaitForExit(2000) && !string.IsNullOrWhiteSpace(output))
                {
                    Match activeMode = Regex.Match(output, @"\b(\d{3,5})x(\d{3,5})\b[^\r\n]*\*");
                    if (activeMode.Success
                        && int.TryParse(activeMode.Groups[1].Value, out int aw)
                        && int.TryParse(activeMode.Groups[2].Value, out int ah)
                        && aw is >= 640 and <= 7680
                        && ah is >= 480 and <= 4320)
                    {
                        return NormalizeHandheldDisplayResolution(aw, ah, handheldGamescope);
                    }

                    Match curScreen = Regex.Match(output, @"current\s+(\d{3,5})\s*x\s*(\d{3,5})", RegexOptions.IgnoreCase);
                    if (curScreen.Success
                        && int.TryParse(curScreen.Groups[1].Value, out int cw)
                        && int.TryParse(curScreen.Groups[2].Value, out int ch)
                        && cw is >= 640 and <= 7680
                        && ch is >= 480 and <= 4320)
                    {
                        return NormalizeHandheldDisplayResolution(cw, ch, handheldGamescope);
                    }
                }
            }
        }
        catch
        {
        }

        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "xdpyinfo",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            if (proc.Start())
            {
                string output = proc.StandardOutput.ReadToEnd();
                if (proc.WaitForExit(2000) && !string.IsNullOrWhiteSpace(output))
                {
                    Match dim = Regex.Match(output, @"dimensions:\s*(\d{3,5})x(\d{3,5})\s+pixels", RegexOptions.IgnoreCase);
                    if (dim.Success
                        && int.TryParse(dim.Groups[1].Value, out int xw)
                        && int.TryParse(dim.Groups[2].Value, out int xh)
                        && xw is >= 640 and <= 7680
                        && xh is >= 480 and <= 4320)
                    {
                        return NormalizeHandheldDisplayResolution(xw, xh, handheldGamescope);
                    }
                }
            }
        }
        catch
        {
        }

        try
        {
            if (Directory.Exists("/sys/class/drm"))
            {
                (int Width, int Height)? fallbackMode = null;
                foreach (string modesFile in Directory.EnumerateFiles("/sys/class/drm", "modes", SearchOption.AllDirectories))
                {
                    string? connectorDir = Path.GetDirectoryName(modesFile);
                    bool isConnected = false;
                    if (!string.IsNullOrWhiteSpace(connectorDir))
                    {
                        string statusFile = Path.Combine(connectorDir, "status");
                        if (File.Exists(statusFile))
                        {
                            string statusText = File.ReadAllText(statusFile).Trim();
                            if (!string.Equals(statusText, "connected", StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }
                            isConnected = true;
                        }
                    }

                    foreach (string line in File.ReadLines(modesFile))
                    {
                        Match m = Regex.Match(line.Trim(), @"^(\d{3,5})x(\d{3,5})$");
                        if (m.Success
                            && int.TryParse(m.Groups[1].Value, out int mw)
                            && int.TryParse(m.Groups[2].Value, out int mh)
                            && mw is >= 640 and <= 7680
                            && mh is >= 480 and <= 4320)
                        {
                            (int Width, int Height) normalized = NormalizeHandheldDisplayResolution(mw, mh, handheldGamescope);
                            if (isConnected)
                            {
                                return normalized;
                            }
                            fallbackMode ??= normalized;
                            break;
                        }
                    }
                }

                if (fallbackMode is not null)
                {
                    return fallbackMode;
                }
            }
        }
        catch
        {
        }

        return null;
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    internal static (int Width, int Height)? DetectCurrentDisplayResolution()
    {
        if (OperatingSystem.IsLinux())
        {
            return DetectLinuxDisplayResolution();
        }
        if (OperatingSystem.IsWindows())
        {
            try
            {
                int w = GetSystemMetrics(0);
                int h = GetSystemMetrics(1);
                if (w is >= 640 and <= 7680 && h is >= 480 and <= 4320)
                {
                    return (w, h);
                }
            }
            catch
            {
            }
        }
        return null;
    }
}
