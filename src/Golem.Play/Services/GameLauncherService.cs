using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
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
    public List<string> NewInGameReports { get; set; } = [];
    public List<string> ExtraCrashLogPaths { get; set; } = [];
}

public sealed class GameLauncherService
{
    private readonly HandheldStorageManager _storage;
    private readonly GamepadInputService _gamepad;

    public GameLauncherService(HandheldStorageManager storage, GamepadInputService gamepad)
    {
        _storage = storage;
        _gamepad = gamepad;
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

        string? protonScript = null;
        string? protonLogDir = null;
        if (useProton)
        {
            protonScript = ProtonManagerService.ResolveProtonForLaunch(_storage);
            if (string.IsNullOrWhiteSpace(protonScript))
            {
                return new LaunchResult
                {
                    Success = false,
                    NeedsProtonDownload = true,
                    Message = $"Proton runtime ('{_storage.Settings.SelectedProtonVersion}') is required to launch {game.GameTitle} on Linux/SteamOS."
                };
            }
        }

        string memcardDir = _storage.GetGameMemcardDir(game.GameId);
        string inGameReportsDir = _storage.GetGameInGameReportsDir(game.GameId);
        string settingsFile = _storage.GetGameSettingsFile(game.GameId);

        string effectiveRomPath = useProton && !string.IsNullOrWhiteSpace(romPath) ? ToProtonPath(romPath) : (romPath ?? "");
        string effectiveMemcardDir = useProton ? ToProtonPath(memcardDir) : memcardDir;

        // Apply per-game Golem Play controls + rom_path into settings.json before launch
        GameControlsConfig controlsCfg = _storage.LoadOrCreateControls(game.GameId, game.Platform);
        PortControlsTranslator.ApplyControlsToSettingsJson(settingsFile, controlsCfg);
        if (!string.IsNullOrWhiteSpace(effectiveRomPath))
        {
            UpdateSettingsRomPath(settingsFile, effectiveRomPath);
        }

        // Ports resolve userdata/ relative to the directory containing the executable (or its parent).
        string targetExe = useLinuxNative ? linuxExe! : winExe!;
        string exeDir = Path.GetDirectoryName(targetExe) ?? game.ActiveReleaseDir;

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

        var psi = new ProcessStartInfo
        {
            WorkingDirectory = exeDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = false
        };

        if (useProton)
        {
            string prefixDir = _storage.GetProtonPrefixDir(game.GameId);
            Directory.CreateDirectory(prefixDir);

            string? sniperEntry = ProtonManagerService.DiscoverSteamLinuxRuntimeSniper();
            if (!string.IsNullOrWhiteSpace(sniperEntry))
            {
                psi.FileName = sniperEntry;
                psi.ArgumentList.Add("--verb=waitforexitandrun");
                psi.ArgumentList.Add("--");
                psi.ArgumentList.Add(protonScript!);
                psi.ArgumentList.Add("waitforexitandrun");
                psi.ArgumentList.Add(winExe!);
            }
            else
            {
                psi.FileName = "python3";
                psi.ArgumentList.Add(protonScript!);
                psi.ArgumentList.Add("waitforexitandrun");
                psi.ArgumentList.Add(winExe!);
            }
            foreach (string a in args) psi.ArgumentList.Add(a);

            static bool IsNonZeroId(string? v) =>
                !string.IsNullOrWhiteSpace(v) && !string.Equals(v.Trim(), "0", StringComparison.Ordinal);

            string? existingCompatAppId = Environment.GetEnvironmentVariable("STEAM_COMPAT_APP_ID");
            string? existingSteamAppId = Environment.GetEnvironmentVariable("SteamAppId");
            string? existingSteamGameId = Environment.GetEnvironmentVariable("SteamGameId");
            string compatResolved = IsNonZeroId(existingCompatAppId) ? existingCompatAppId!.Trim()
                : (IsNonZeroId(existingSteamAppId) ? existingSteamAppId!.Trim()
                : (IsNonZeroId(existingSteamGameId) ? existingSteamGameId!.Trim() : "0"));

            protonLogDir = Path.Combine(prefixDir, "golem_proton_logs");
            try { Directory.CreateDirectory(protonLogDir); } catch { }

            ConfigureProtonEnvironment(
                psi.Environment,
                exeDir,
                game.ActiveReleaseDir,
                protonScript!,
                sniperEntry,
                prefixDir,
                ProtonManagerService.DiscoverSteamClientRoot(),
                compatResolved,
                existingSteamAppId,
                existingSteamGameId,
                romPath,
                _storage.RootDir,
                memcardDir,
                protonLogDir,
                developerMode);

            if (!psi.Environment.ContainsKey("DXVK_CONFIG_FILE"))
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
                    psi.Environment["DXVK_CONFIG_FILE"] = dxvkConf;
                }
            }
        }
        else
        {
            psi.FileName = targetExe;
            foreach (string a in args) psi.ArgumentList.Add(a);
        }

        psi.Environment["SDL_GAMECONTROLLER_ALLOW_STEAM_VIRTUAL_GAMEPAD"] = "1";
        psi.Environment["SDL_GAMECONTROLLER_USE_BUTTON_LABELS"] = "0";
        psi.Environment["GOLEM_NO_CRASH_DIALOG"] = "1";
        psi.Environment["GOLEM_BUG_REPORT_ENABLED"] = enableBugReporting ? "1" : "0";

        string logPath = _storage.GetGameLogPath(game.GameId);
        AppendLogLine(logPath, $"=== Session Start {DateTime.UtcNow:O} | {game.GameTitle} {game.ActiveVersion} | {launchMode} | Exe={targetExe} ===");
        AppendLogLine(logPath, $"[Launch] WorkDir={exeDir} | ExeExists={File.Exists(targetExe)} | ProtonScript={protonScript ?? "<none>"} | Runner={psi.FileName}");
        if (useProton)
        {
            DisableBundledWindowsDxvkForProton(exeDir, line => AppendLogLine(logPath, line));
            if (psi.Environment.TryGetValue("DXVK_CONFIG_FILE", out string? cfgPath))
            {
                AppendLogLine(logPath, $"[Proton] DXVK_CONFIG_FILE={cfgPath}");
            }
            psi.Environment.TryGetValue("STEAM_COMPAT_INSTALL_PATH", out string? pInstall);
            psi.Environment.TryGetValue("STEAM_COMPAT_TOOL_PATHS", out string? pTools);
            psi.Environment.TryGetValue("STEAM_COMPAT_DATA_PATH", out string? pData);
            psi.Environment.TryGetValue("STEAM_COMPAT_MOUNTS", out string? pMounts);
            AppendLogLine(logPath, $"[ProtonEnv] INSTALL={pInstall ?? "<unset>"} | TOOLS={pTools ?? "<unset>"} | DATA={pData ?? "<unset>"} | MOUNTS={pMounts ?? "<unset>"}");
            AppendLogLine(logPath, $"[ProtonArgs] {string.Join(" ", psi.ArgumentList.Select(a => a.Contains(' ') ? $"\"{a}\"" : a))}");
        }
        string? envSteamAppId = Environment.GetEnvironmentVariable("SteamAppId");
        string? envSteamGameId = Environment.GetEnvironmentVariable("SteamGameId");
        string? envCompatAppId = psi.Environment.TryGetValue("STEAM_COMPAT_APP_ID", out var cid)
            ? cid
            : Environment.GetEnvironmentVariable("STEAM_COMPAT_APP_ID");
        string? sdlGcConfig = Environment.GetEnvironmentVariable("SDL_GAMECONTROLLERCONFIG");
        AppendLogLine(
            logPath,
            $"[Env] SteamAppId={envSteamAppId ?? "<unset>"} | SteamGameId={envSteamGameId ?? "<unset>"} | STEAM_COMPAT_APP_ID={envCompatAppId ?? "<unset>"} | SDL_GAMECONTROLLERCONFIG={(string.IsNullOrEmpty(sdlGcConfig) ? "missing" : $"present(len={sdlGcConfig.Length})")}");

        _gamepad.Pause();
        int exitCode = -1;
        DateTime sessionStartUtc = DateTime.UtcNow;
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
                StartedUtc = sessionStartUtc.ToString("O")
            });
        }
        var outputTail = new List<string>(16);
        try
        {
            using var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            var logGate = new object();
            proc.OutputDataReceived += (_, e) =>
            {
                if (string.IsNullOrEmpty(e.Data)) return;
                lock (logGate)
                {
                    AppendLogLine(logPath, e.Data);
                    if (outputTail.Count >= 12) outputTail.RemoveAt(0);
                    outputTail.Add(e.Data);
                }
            };
            proc.ErrorDataReceived += (_, e) =>
            {
                if (string.IsNullOrEmpty(e.Data)) return;
                lock (logGate)
                {
                    AppendLogLine(logPath, $"[stderr] {e.Data}");
                    if (outputTail.Count >= 12) outputTail.RemoveAt(0);
                    outputTail.Add(e.Data);
                }
            };

            if (!proc.Start())
            {
                return new LaunchResult
                {
                    Success = false,
                    ProcessAttempted = processAttempted,
                    LaunchMode = launchMode,
                    ExitCode = exitCode,
                    ExtraCrashLogPaths = CollectSessionCrashLogs(game.ActiveReleaseDir, exeDir, sessionStartUtc, protonLogDir),
                    Message = "Process failed to start."
                };
            }

            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            exitCode = proc.ExitCode;

            AppendLogLine(logPath, $"=== Session End {DateTime.UtcNow:O} | ExitCode={exitCode} ===");
        }
        catch (Exception ex)
        {
            AppendLogLine(logPath, $"[FATAL] Launch exception: {ex.Message}");
            return new LaunchResult
            {
                Success = false,
                ProcessAttempted = processAttempted,
                LaunchMode = launchMode,
                ExitCode = exitCode,
                ExtraCrashLogPaths = CollectSessionCrashLogs(game.ActiveReleaseDir, exeDir, sessionStartUtc, protonLogDir),
                Message = $"Launch failed ({launchMode}): {ex.Message}"
            };
        }
        finally
        {
            await Task.Delay(400, CancellationToken.None).ConfigureAwait(false);
            _gamepad.Resume();

            if (useProton)
            {
                RestoreDisabledWindowsDxvk(exeDir);
            }

            // Sync back if Windows copied instead of symlinked
            if (copiedSaves)
            {
                SyncUserdataBack(game.ActiveReleaseDir, exeDir, memcardDir, inGameReportsDir, settingsFile, enableBugReporting);
            }

            // Stamp any newly created or modified saves with origin "Golem Play"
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

        List<string> crashLogs = (!enableBugReporting || exitCode == 0)
            ? []
            : CollectSessionCrashLogs(game.ActiveReleaseDir, exeDir, sessionStartUtc, protonLogDir);

        if (exitCode != 0 && !HasMeaningfulOutputTail(outputTail))
        {
            List<string> probeLogs = crashLogs.Count > 0
                ? crashLogs
                : CollectSessionCrashLogs(game.ActiveReleaseDir, exeDir, sessionStartUtc, protonLogDir);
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
        return new LaunchResult
        {
            Success = exitCode == 0,
            ProcessAttempted = processAttempted,
            LaunchMode = launchMode,
            ExitCode = exitCode,
            NewInGameReports = newReports,
            ExtraCrashLogPaths = crashLogs,
            Message = exitCode == 0
                ? $"Exited cleanly ({launchMode})."
                : $"{game.GameTitle} exited with code {exitCode} ({launchMode}).{tailDetail}"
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
            }
        }

        return usedCopyFallback;
    }

    private static void SyncUserdataBack(
        string releaseDir,
        string exeDir,
        string sacredMemcardDir,
        string sacredReportsDir,
        string sacredSettingsFile,
        bool enableBugReporting)
    {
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

            string localSettings = Path.Combine(ud, "settings.json");
            if (File.Exists(localSettings))
            {
                File.Copy(localSettings, sacredSettingsFile, overwrite: true);
            }
        }
    }

    private static bool TryCreateDirSymlink(string linkPath, string targetPath)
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
                    CopyDirectoryIfNewer(linkPath, targetPath);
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
        bool developerMode)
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

        // Stream Proton/Wine/game stderr & stdout directly to pipes so port.log + crash capture never go blind.
        env["PROTON_LOG"] = "0";
        if (!string.IsNullOrWhiteSpace(protonLogDir))
        {
            env["PROTON_LOG_DIR"] = protonLogDir;
        }
        env["WINEDEBUG"] = developerMode ? "err+all,fixme-all" : "err+all";

        // Strip Golem Play UI scaling & inherited parent container vars that break nested Sniper/Proton spawns.
        env.Remove("AVALONIA_GLOBAL_SCALE_FACTOR");
        env.Remove("AVALONIA_SCREEN_SCALE_FACTORS");
        env.Remove("PRESSURE_VESSEL_APP_ID");
        env.Remove("SRT_LAUNCHER_SERVICE_ALR_FD");
        env.Remove("PRESSURE_VESSEL_RUNTIME");
        env.Remove("PRESSURE_VESSEL_RUNTIME_BASE");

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
                if (seen.Add(full)) results.Add(full);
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
            TryAddIfRecent(Path.Combine(dir, "FarCry_d3d9.log"));

            string logsSub = Path.Combine(dir, "User Data", "Logs");
            if (Directory.Exists(logsSub))
            {
                try
                {
                    foreach (string logFile in Directory.EnumerateFiles(logsSub, "*.log", SearchOption.TopDirectoryOnly))
                    {
                        bool isVehCrash = Path.GetFileName(logFile).Equals("crash_veh.log", StringComparison.OrdinalIgnoreCase);
                        TryAddIfRecent(logFile, alwaysIfExists: isVehCrash);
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
}
