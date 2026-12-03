using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DecompObserver.Models;
using DecompObserver.Platforms;

namespace DecompObserver.Services;

public sealed class WorkspaceRegistryService
{
    public const string ConfigFileName = "golem_workspace.json";
    public const string ContextFileName = "golem_context.json";
    public const string ManifestFileName = "golem.project.json";
    public const string DefaultSourceOrganizationNote =
        "Pre-sort lifted C99 files into human-readable subsystem folders and descriptive filenames under src/game/<subsystem>/<topic>.c (e.g. boot/, core/, render/, camera/, field/, player/, combat/, ai/, menu/, equip/, audio/, util/) with matching headers under include/<subsystem>/. NEVER name files by hex address band or lifting wave (*_band_XX_wY.c, *_w1.c) and NEVER leak wave/batch IDs (*_w10_*) into helper, struct, or global names. Put shared structs in include/types/ instead of duplicating per file, start each .c file with a 1-2 line plain-English comment, and never include foreign game template files (e.g. include/kf4/, kf4_*) or splat shims.";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static readonly HashSet<string> SkipScanDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", ".idea", "node_modules", "bin", "obj", "out", "build", "toolchain", "__pycache__", "Golem"
    };

    private static readonly HashSet<string> N64RomExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".z64", ".v64", ".n64"
    };

    private static readonly HashSet<string> DiscExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".iso", ".chd", ".bin", ".cue", ".img", ".mdf", ".mds"
    };

    private static readonly HashSet<string> StrictRomScanExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".z64", ".v64", ".n64", ".iso", ".chd", ".cue", ".bin", ".img", ".mdf"
    };

    private static readonly HashSet<string> SkipRomScanDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", ".idea", "node_modules", "bin", "obj", "out", "build", "toolchain",
        "__pycache__", "Golem", "decomp", "decompiled", "recomp", "port", "native_port",
        "semantic", "pc port", "releases", "userdata"
    };

    private static readonly Regex CueFileDirectiveRegex = new(
        @"^\s*FILE\s+(?:""([^""]+)""|(\S+))",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public string GolemRoot { get; }
    public string RomsRoot => Path.Combine(GolemRoot, "roms");
    public string SemanticRoot => Path.Combine(GolemRoot, "semantic");
    public string PcPortRoot => Path.Combine(GolemRoot, "pc port");
    public string ReferenceLibraryRoot => Path.Combine(GolemRoot, "reference_library");
    public string VaultRoot => Path.Combine(GolemRoot, "vault");
    public string ForAgentsPath => Path.Combine(GolemRoot, "FOR_AGENTS.md");
    public string ConfigFilePath => Path.Combine(GolemRoot, ConfigFileName);
    public string ContextFilePath => Path.Combine(GolemRoot, ContextFileName);

    public string GetRomsConsoleDir(string platformId)
    {
        string norm = NormalizePlatformId(platformId) ?? PlatformIds.Ps2;
        if (norm is not (PlatformIds.N64 or PlatformIds.Ps1 or PlatformIds.Ps2))
        {
            norm = PlatformIds.Ps2;
        }
        return Path.Combine(RomsRoot, norm);
    }

    public void EnsureWorkingEnvironmentDirs()
    {
        Directory.CreateDirectory(Path.Combine(RomsRoot, PlatformIds.N64));
        Directory.CreateDirectory(Path.Combine(RomsRoot, PlatformIds.Ps1));
        Directory.CreateDirectory(Path.Combine(RomsRoot, PlatformIds.Ps2));
        Directory.CreateDirectory(SemanticRoot);
        Directory.CreateDirectory(PcPortRoot);
        Directory.CreateDirectory(ReferenceLibraryRoot);
    }

    public WorkspaceRegistryService(string? golemRootOverride = null)
    {
        GolemRoot = string.IsNullOrWhiteSpace(golemRootOverride)
            ? ToolchainManagerService.ResolveGolemRoot()
            : Path.GetFullPath(golemRootOverride);
    }

    public GolemWorkspaceConfig LoadConfig()
    {
        if (!File.Exists(ConfigFilePath))
        {
            return new GolemWorkspaceConfig();
        }
        try
        {
            return JsonSerializer.Deserialize<GolemWorkspaceConfig>(File.ReadAllText(ConfigFilePath))
                ?? new GolemWorkspaceConfig();
        }
        catch
        {
            return new GolemWorkspaceConfig();
        }
    }

    public void SaveConfig(GolemWorkspaceConfig config)
    {
        Directory.CreateDirectory(GolemRoot);
        config.UpdatedAtUtc = DateTime.UtcNow.ToString("O");
        string tmp = ConfigFilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(config, JsonOptions) + "\n");
        File.Move(tmp, ConfigFilePath, overwrite: true);
    }

    public string GetLlmNotes() => LoadConfig().LlmNotes ?? "";

    public void SetLlmNotes(string? notes)
    {
        GolemWorkspaceConfig config = LoadConfig();
        config.LlmNotes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        SaveConfig(config);
    }

    public static string? FindManifestPath(string projectRoot)
    {
        if (string.IsNullOrWhiteSpace(projectRoot) || !Directory.Exists(projectRoot))
        {
            return null;
        }

        string direct = Path.Combine(projectRoot, ManifestFileName);
        if (File.Exists(direct)) return direct;

        string hidden = Path.Combine(projectRoot, ".golem", "project.json");
        if (File.Exists(hidden)) return hidden;

        return null;
    }

    public static GolemProjectManifest? TryReadManifest(string projectRoot, out string? manifestPath)
    {
        manifestPath = FindManifestPath(projectRoot);
        if (manifestPath is null) return null;

        try
        {
            return JsonSerializer.Deserialize<GolemProjectManifest>(File.ReadAllText(manifestPath));
        }
        catch
        {
            return null;
        }
    }

    public static string WriteManifest(string projectRoot, GolemProjectManifest manifest)
    {
        string fullRoot = Path.GetFullPath(projectRoot);
        Directory.CreateDirectory(fullRoot);

        var normalized = new GolemProjectManifest
        {
            SchemaVersion = manifest.SchemaVersion <= 0 ? 1 : manifest.SchemaVersion,
            Title = manifest.Title.Trim(),
            Platform = NormalizePlatformId(manifest.Platform) ?? PlatformIds.Ps2,
            Mode = string.IsNullOrWhiteSpace(manifest.Mode) ? "semantic" : manifest.Mode.Trim().ToLowerInvariant(),
            Slots = new ProjectSlotMap
            {
                RetailMedia = ToManifestSlotPath(fullRoot, manifest.Slots.RetailMedia),
                Recomp = ToManifestSlotPath(fullRoot, manifest.Slots.Recomp),
                Decomp = ToManifestSlotPath(fullRoot, manifest.Slots.Decomp),
                Port = ToManifestSlotPath(fullRoot, manifest.Slots.Port),
                Progress = ToManifestSlotPath(fullRoot, manifest.Slots.Progress)
            }
        };

        string path = Path.Combine(fullRoot, ManifestFileName);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(normalized, JsonOptions) + "\n");
        File.Move(tmp, path, overwrite: true);
        return path;
    }

    public static string? ResolveSlotPath(string projectRoot, string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath)) return null;
        string trimmed = rawPath.Trim().Trim('"');
        if (Path.IsPathRooted(trimmed))
        {
            return Path.GetFullPath(trimmed);
        }
        return Path.GetFullPath(Path.Combine(projectRoot, trimmed));
    }

    public static string? ToManifestSlotPath(string projectRoot, string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath)) return null;
        string resolved = ResolveSlotPath(projectRoot, rawPath)!;
        string rootNorm = NormalizePathKey(projectRoot) + Path.DirectorySeparatorChar;
        string valNorm = NormalizePathKey(resolved);

        if (string.Equals(valNorm, NormalizePathKey(projectRoot), StringComparison.OrdinalIgnoreCase))
        {
            return ".";
        }
        if (valNorm.StartsWith(rootNorm, StringComparison.OrdinalIgnoreCase))
        {
            string rel = Path.GetRelativePath(projectRoot, resolved).Replace('\\', '/');
            return rel.StartsWith("./", StringComparison.Ordinal) || rel == "." ? rel : "./" + rel;
        }
        return resolved;
    }

    public static FolderInspectionResult InspectFolder(string folderPath)
    {
        string fullRoot = Path.GetFullPath(folderPath.Trim().Trim('"'));
        if (!Directory.Exists(fullRoot))
        {
            throw new DirectoryNotFoundException($"Folder does not exist: {fullRoot}");
        }

        string dirName = Path.GetFileName(fullRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(dirName)) dirName = fullRoot;

        GolemProjectManifest? existing = TryReadManifest(fullRoot, out string? manifestPath);
        if (existing is not null)
        {
            string plat = NormalizePlatformId(existing.Platform) ?? PlatformIds.Ps2;
            var slots = new ProjectSlotMap
            {
                RetailMedia = ResolveSlotPath(fullRoot, existing.Slots.RetailMedia),
                Recomp = ResolveSlotPath(fullRoot, existing.Slots.Recomp),
                Decomp = ResolveSlotPath(fullRoot, existing.Slots.Decomp),
                Port = ResolveSlotPath(fullRoot, existing.Slots.Port),
                Progress = ResolveSlotPath(fullRoot, existing.Slots.Progress)
            };
            SlotStatusSummary status = EvaluateSlotStatus(fullRoot, slots, manifestPath);
            return new FolderInspectionResult
            {
                RootPath = fullRoot,
                SuggestedTitle = string.IsNullOrWhiteSpace(existing.Title) ? dirName : existing.Title,
                DetectedPlatform = plat,
                PlatformConfidence = "manifest",
                SuggestedMode = string.IsNullOrWhiteSpace(existing.Mode) ? DefaultModeForPlatform(plat) : existing.Mode,
                ExistingManifestPath = manifestPath,
                DetectedSlots = slots,
                SlotStatus = status,
                Notes = [$"Loaded existing {Path.GetFileName(manifestPath)}"]
            };
        }

        var notes = new List<string>();
        var files = EnumerateBoundedFiles(fullRoot, maxDepth: 3);
        var dirs = EnumerateBoundedDirs(fullRoot, maxDepth: 2);

        bool hasN64Rom = files.Any(f => N64RomExts.Contains(Path.GetExtension(f)));
        bool hasRomInspect = File.Exists(Path.Combine(fullRoot, "docs", "rom_inspect.json"))
            || File.Exists(Path.Combine(fullRoot, "decomp", "docs", "rom_inspect.json"));
        bool hasRt64 = Directory.Exists(Path.Combine(fullRoot, "rt64"))
            || Directory.Exists(Path.Combine(fullRoot, "recomp", "rt64"));
        bool hasN64Recomp = files.Any(f => Path.GetFileName(f).Contains("n64recomp", StringComparison.OrdinalIgnoreCase));

        bool hasPs2Pcr = files.Any(f => f.EndsWith(Path.Combine("port", "gs", "pc", "pcr.cpp"), StringComparison.OrdinalIgnoreCase)
            || Path.GetFileName(f).Equals("pcr.cpp", StringComparison.OrdinalIgnoreCase));
        bool hasIcoPal = File.Exists(Path.Combine(fullRoot, "docs", "pal", "progress.json"))
            || File.Exists(Path.Combine(fullRoot, "decomp", "docs", "pal", "progress.json"));
        bool hasPs2ElfId = files.Any(f =>
        {
            string n = Path.GetFileName(f);
            return (n.StartsWith("SLUS_", StringComparison.OrdinalIgnoreCase)
                || n.StartsWith("SLES_", StringComparison.OrdinalIgnoreCase)
                || n.StartsWith("SLPS_", StringComparison.OrdinalIgnoreCase)
                || n.StartsWith("SCUS_", StringComparison.OrdinalIgnoreCase)
                || n.StartsWith("SCES_", StringComparison.OrdinalIgnoreCase)
                || n.StartsWith("SLPM_", StringComparison.OrdinalIgnoreCase))
                && !Directory.Exists(Path.Combine(fullRoot, "blackbox"));
        });
        bool hasOverlayCpp = files.Any(f => Path.GetFileName(f).Equals("overlay.cpp", StringComparison.OrdinalIgnoreCase));

        bool hasBlackboxPs1 = Directory.Exists(Path.Combine(fullRoot, "blackbox"));
        bool hasNativePort = Directory.Exists(Path.Combine(fullRoot, "native_port"));
        bool hasPs1Exe = hasBlackboxPs1 && Directory.EnumerateFiles(Path.Combine(fullRoot, "blackbox"))
            .Select(Path.GetFileName)
            .Any(n => n is not null && (n.StartsWith("SLUS", StringComparison.OrdinalIgnoreCase)
                || n.StartsWith("SLES", StringComparison.OrdinalIgnoreCase)
                || n.StartsWith("SLPS", StringComparison.OrdinalIgnoreCase)));

        bool hasPcTelemetry = File.Exists(Path.Combine(fullRoot, "decompiled", "ghidra_dump", "macro", "observer_telemetry.json"))
            || File.Exists(Path.Combine(fullRoot, "decompiled", "rosetta_pe_telemetry.json"))
            || File.Exists(Path.Combine(fullRoot, "decompiled", "readability_and_tu_report.json"))
            || Directory.Exists(Path.Combine(fullRoot, "decompiled", "ghidra_dump"));
        bool hasWinExe = Directory.EnumerateFiles(fullRoot).Any(f =>
        {
            string ext = Path.GetExtension(f);
            return ext.Equals(".exe", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".dll", StringComparison.OrdinalIgnoreCase);
        });

        string? detectedPlatform = null;
        string confidence = "unknown";

        if (hasN64Rom || hasRomInspect || hasRt64 || hasN64Recomp)
        {
            detectedPlatform = PlatformIds.N64;
            confidence = "high";
            notes.Add("Detected N64 markers (ROM / rom_inspect / RT64)");
        }
        else if (hasBlackboxPs1 || hasNativePort || hasPs1Exe)
        {
            detectedPlatform = PlatformIds.Ps1;
            confidence = "high";
            notes.Add("Detected PS1 markers (blackbox / native_port)");
        }
        else if (hasPs2Pcr || hasIcoPal || hasPs2ElfId || hasOverlayCpp)
        {
            detectedPlatform = PlatformIds.Ps2;
            confidence = "high";
            notes.Add("Detected PS2 markers (port/overlay / ELF ID / PAL progress)");
        }
        else if (hasPcTelemetry || (hasWinExe && !files.Any(f => DiscExts.Contains(Path.GetExtension(f)))))
        {
            detectedPlatform = PlatformIds.Pc;
            confidence = hasPcTelemetry ? "high" : "medium";
            notes.Add(hasPcTelemetry ? "Detected PC decompilation telemetry" : "Detected Win32 executable");
        }
        else
        {
            // Check splat yaml or ancestor folder names as medium hints
            string? splatPlatform = TryDetectPlatformFromSplat(files);
            if (splatPlatform is not null)
            {
                detectedPlatform = splatPlatform;
                confidence = "high";
                notes.Add($"Detected {splatPlatform.ToUpperInvariant()} from splat YAML");
            }
            else if (TryDetectPlatformFromAncestors(fullRoot) is string ancestorPlat)
            {
                detectedPlatform = ancestorPlat;
                confidence = "medium";
                notes.Add($"Inferred {ancestorPlat.ToUpperInvariant()} from parent folder path");
            }
            else if (files.Any(f => DiscExts.Contains(Path.GetExtension(f))))
            {
                detectedPlatform = PlatformIds.Ps2;
                confidence = "medium";
                notes.Add("Found disc image (.iso/.chd/.bin) — defaulted to PS2");
            }
        }

        string finalPlatform = detectedPlatform ?? PlatformIds.Ps2;

        // Detect slots
        string? recompSlot = FindFirstExistingDir(
            Path.Combine(fullRoot, "recomp"));

        string? decompSlot = FindDecompSlot(fullRoot, dirs);
        string? portSlot = FindPortSlot(fullRoot, dirs);
        string? mediaSlot = FindMediaSlot(fullRoot, files);
        string? progressSlot = FindProgressSlot(fullRoot, decompSlot);

        var detectedSlots = new ProjectSlotMap
        {
            RetailMedia = mediaSlot,
            Recomp = recompSlot,
            Decomp = decompSlot,
            Port = portSlot,
            Progress = progressSlot
        };

        bool isMatching = hasIcoPal
            || (recompSlot is null && (files.Any(f => f.Contains("matchings", StringComparison.OrdinalIgnoreCase))
                || files.Any(f => f.Contains("nonmatchings", StringComparison.OrdinalIgnoreCase))));
        string mode = finalPlatform == PlatformIds.Pc
            ? "mod"
            : (isMatching ? "matching" : "semantic");

        return new FolderInspectionResult
        {
            RootPath = fullRoot,
            SuggestedTitle = dirName,
            DetectedPlatform = finalPlatform,
            PlatformConfidence = confidence,
            SuggestedMode = mode,
            ExistingManifestPath = null,
            DetectedSlots = detectedSlots,
            SlotStatus = EvaluateSlotStatus(fullRoot, detectedSlots, null),
            Notes = notes
        };
    }

    public ConnectedProjectEntry ConnectProject(ConnectedProjectEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.RootPath))
        {
            throw new ArgumentException("Project root path is required.", nameof(entry));
        }

        string fullRoot = Path.GetFullPath(entry.RootPath.Trim().Trim('"'));
        if (!Directory.Exists(fullRoot))
        {
            throw new DirectoryNotFoundException($"Project folder does not exist: {fullRoot}");
        }

        string normPlat = NormalizePlatformId(entry.Platform) ?? PlatformIds.Ps2;
        string title = string.IsNullOrWhiteSpace(entry.Title)
            ? Path.GetFileName(fullRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            : entry.Title.Trim();
        string mode = string.IsNullOrWhiteSpace(entry.Mode) ? DefaultModeForPlatform(normPlat) : entry.Mode.Trim().ToLowerInvariant();

        var normalized = new ConnectedProjectEntry
        {
            Id = string.IsNullOrWhiteSpace(entry.Id) ? BuildProjectId(normPlat, fullRoot) : entry.Id,
            Title = title,
            Platform = normPlat,
            RootPath = fullRoot,
            Mode = mode,
            WriteLocalManifest = entry.WriteLocalManifest,
            Slots = new ProjectSlotMap
            {
                RetailMedia = ResolveSlotPath(fullRoot, entry.Slots.RetailMedia),
                Recomp = ResolveSlotPath(fullRoot, entry.Slots.Recomp),
                Decomp = ResolveSlotPath(fullRoot, entry.Slots.Decomp),
                Port = ResolveSlotPath(fullRoot, entry.Slots.Port),
                Progress = ResolveSlotPath(fullRoot, entry.Slots.Progress)
            },
            AddedAtUtc = string.IsNullOrWhiteSpace(entry.AddedAtUtc) ? DateTime.UtcNow.ToString("O") : entry.AddedAtUtc
        };

        if (normalized.WriteLocalManifest)
        {
            WriteManifest(fullRoot, new GolemProjectManifest
            {
                SchemaVersion = 1,
                Title = normalized.Title,
                Platform = normalized.Platform,
                Mode = normalized.Mode,
                Slots = normalized.Slots
            });
        }

        GolemWorkspaceConfig cfg = LoadConfig();
        string key = NormalizePathKey(fullRoot);
        cfg.ConnectedProjects.RemoveAll(p => string.Equals(NormalizePathKey(p.RootPath), key, StringComparison.OrdinalIgnoreCase));
        cfg.ConnectedProjects.Add(normalized);
        SaveConfig(cfg);
        return normalized;
    }

    public bool DisconnectProject(string rootPath)
    {
        if (string.IsNullOrWhiteSpace(rootPath)) return false;
        string key = NormalizePathKey(rootPath);
        GolemWorkspaceConfig cfg = LoadConfig();
        int removed = cfg.ConnectedProjects.RemoveAll(p => string.Equals(NormalizePathKey(p.RootPath), key, StringComparison.OrdinalIgnoreCase));
        if (removed > 0)
        {
            SaveConfig(cfg);
            return true;
        }
        return false;
    }

    public WatchedRootEntry AddWatchedRoot(string rootPath, string? label = null)
    {
        string fullRoot = Path.GetFullPath(rootPath.Trim().Trim('"'));
        if (!Directory.Exists(fullRoot))
        {
            throw new DirectoryNotFoundException($"Watched folder does not exist: {fullRoot}");
        }

        GolemWorkspaceConfig cfg = LoadConfig();
        string key = NormalizePathKey(fullRoot);
        WatchedRootEntry? existing = cfg.WatchedRoots.FirstOrDefault(w =>
            string.Equals(NormalizePathKey(w.Path), key, StringComparison.OrdinalIgnoreCase));

        if (existing is not null)
        {
            existing.Enabled = true;
            if (!string.IsNullOrWhiteSpace(label)) existing.Label = label.Trim();
            SaveConfig(cfg);
            return existing;
        }

        string defaultLabel = Path.GetFileName(fullRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var created = new WatchedRootEntry
        {
            Path = fullRoot,
            Label = string.IsNullOrWhiteSpace(label) ? (string.IsNullOrWhiteSpace(defaultLabel) ? fullRoot : defaultLabel) : label.Trim(),
            Enabled = true,
            AddedAtUtc = DateTime.UtcNow.ToString("O")
        };
        cfg.WatchedRoots.Add(created);
        if (string.IsNullOrWhiteSpace(cfg.DefaultWorkspaceRoot))
        {
            cfg.DefaultWorkspaceRoot = fullRoot;
        }
        SaveConfig(cfg);
        return created;
    }

    public bool RemoveWatchedRoot(string rootPath)
    {
        string key = NormalizePathKey(rootPath);
        GolemWorkspaceConfig cfg = LoadConfig();
        int removed = cfg.WatchedRoots.RemoveAll(w => string.Equals(NormalizePathKey(w.Path), key, StringComparison.OrdinalIgnoreCase));
        if (removed > 0)
        {
            SaveConfig(cfg);
            return true;
        }
        return false;
    }

    public void ToggleWatchedRoot(string rootPath, bool enabled)
    {
        string key = NormalizePathKey(rootPath);
        GolemWorkspaceConfig cfg = LoadConfig();
        WatchedRootEntry? match = cfg.WatchedRoots.FirstOrDefault(w => string.Equals(NormalizePathKey(w.Path), key, StringComparison.OrdinalIgnoreCase));
        if (match is not null)
        {
            match.Enabled = enabled;
            SaveConfig(cfg);
        }
    }

    public void SetDefaultWorkspaceRoot(string? path)
    {
        GolemWorkspaceConfig cfg = LoadConfig();
        cfg.DefaultWorkspaceRoot = string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path.Trim().Trim('"'));
        SaveConfig(cfg);
    }

    public void SetAutoDiscoverHubRoot(bool enabled)
    {
        GolemWorkspaceConfig cfg = LoadConfig();
        cfg.AutoDiscoverHubRoot = enabled;
        SaveConfig(cfg);
    }

    public ConnectedProjectEntry ScaffoldNewProject(
        string title,
        string platformId,
        string parentWorkspaceRoot,
        string? retailMediaSourcePath = null)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            throw new ArgumentException("Project title is required.", nameof(title));
        }
        if (string.IsNullOrWhiteSpace(parentWorkspaceRoot))
        {
            throw new ArgumentException("Parent workspace folder is required.", nameof(parentWorkspaceRoot));
        }

        string normPlat = NormalizePlatformId(platformId) ?? PlatformIds.Ps2;
        string cleanTitle = title.Trim();
        string safeFolderTitle = SanitizeFolderName(cleanTitle);
        string parentFull = Path.GetFullPath(parentWorkspaceRoot.Trim().Trim('"'));

        string platFolder = normPlat switch
        {
            PlatformIds.N64 => "Nintendo 64",
            PlatformIds.Pc => "PC Games",
            PlatformIds.Ps1 => "PlayStation 1",
            _ => "PlayStation 2"
        };

        string projectRoot = Path.Combine(parentFull, platFolder, safeFolderTitle);
        Directory.CreateDirectory(projectRoot);
        Directory.CreateDirectory(Path.Combine(projectRoot, "releases"));

        var slots = new ProjectSlotMap();
        if (!string.IsNullOrWhiteSpace(retailMediaSourcePath))
        {
            string mediaFull = Path.GetFullPath(retailMediaSourcePath.Trim().Trim('"'));
            if (File.Exists(mediaFull) || Directory.Exists(mediaFull))
            {
                slots.RetailMedia = mediaFull;
            }
        }

        if (normPlat == PlatformIds.Pc)
        {
            string decompDir = Path.Combine(projectRoot, "decompiled");
            Directory.CreateDirectory(Path.Combine(decompDir, "ghidra_dump", "macro"));
            slots.Decomp = decompDir;
        }
        else if (normPlat == PlatformIds.Ps1)
        {
            string blackboxDir = Path.Combine(projectRoot, "blackbox");
            string decompDir = Path.Combine(projectRoot, "decomp");
            string portDir = Path.Combine(projectRoot, "native_port");
            Directory.CreateDirectory(blackboxDir);
            Directory.CreateDirectory(Path.Combine(decompDir, "docs", "progress"));
            Directory.CreateDirectory(Path.Combine(decompDir, "src"));
            Directory.CreateDirectory(Path.Combine(decompDir, "include"));
            Directory.CreateDirectory(portDir);
            slots.RetailMedia ??= blackboxDir;
            slots.Decomp = decompDir;
            slots.Port = portDir;
        }
        else
        {
            string decompDir = Path.Combine(projectRoot, "decomp");
            string recompDir = Path.Combine(projectRoot, "recomp");
            Directory.CreateDirectory(Path.Combine(decompDir, "docs", "progress"));
            Directory.CreateDirectory(Path.Combine(decompDir, "src"));
            Directory.CreateDirectory(Path.Combine(decompDir, "include"));
            Directory.CreateDirectory(Path.Combine(decompDir, "config"));
            Directory.CreateDirectory(Path.Combine(recompDir, "src"));
            slots.Decomp = decompDir;
            slots.Recomp = recompDir;
            if (normPlat == PlatformIds.Ps2)
            {
                string portDir = Path.Combine(projectRoot, "port");
                Directory.CreateDirectory(portDir);
                slots.Port = portDir;
            }
        }

        GolemWorkspaceConfig cfg = LoadConfig();
        if (string.IsNullOrWhiteSpace(cfg.DefaultWorkspaceRoot))
        {
            cfg.DefaultWorkspaceRoot = parentFull;
            SaveConfig(cfg);
        }

        return ConnectProject(new ConnectedProjectEntry
        {
            Title = cleanTitle,
            Platform = normPlat,
            RootPath = projectRoot,
            Mode = DefaultModeForPlatform(normPlat),
            WriteLocalManifest = true,
            Slots = slots
        });
    }

    public static RomFolderScanResult ScanRomsFolder(string folderPath, GolemWorkspaceConfig? existingConfig = null)
    {
        string fullRoot = Path.GetFullPath(folderPath.Trim().Trim('"'));
        if (!Directory.Exists(fullRoot))
        {
            throw new DirectoryNotFoundException($"ROMs folder does not exist: {fullRoot}");
        }

        var existingPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (existingConfig is not null)
        {
            foreach (ConnectedRomEntry cr in existingConfig.ConnectedRoms)
            {
                if (!string.IsNullOrWhiteSpace(cr.OriginalSourcePath)) existingPaths.Add(NormalizePathKey(cr.OriginalSourcePath));
                if (!string.IsNullOrWhiteSpace(cr.RomFilePath)) existingPaths.Add(NormalizePathKey(cr.RomFilePath));
            }
        }

        var allDirs = new List<string> { fullRoot };
        var dirQueue = new Queue<(string Dir, int Depth)>();
        dirQueue.Enqueue((fullRoot, 0));
        while (dirQueue.Count > 0)
        {
            (string dir, int depth) = dirQueue.Dequeue();
            if (depth >= 4) continue;
            try
            {
                foreach (string sub in Directory.GetDirectories(dir))
                {
                    string name = Path.GetFileName(sub);
                    if (SkipRomScanDirs.Contains(name) || name.StartsWith(".", StringComparison.Ordinal)) continue;
                    allDirs.Add(sub);
                    dirQueue.Enqueue((sub, depth + 1));
                }
            }
            catch { }
        }

        var candidates = new List<DiscoveredRomCandidate>();
        int ignoredCount = 0;

        foreach (string dir in allDirs)
        {
            string[] files;
            try { files = Directory.GetFiles(dir); }
            catch { continue; }

            var consumedByCue = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var cueFiles = files.Where(f => Path.GetExtension(f).Equals(".cue", StringComparison.OrdinalIgnoreCase))
                .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (string cuePath in cueFiles)
            {
                List<string> companions = ParseCueCompanionFiles(cuePath, dir);
                foreach (string c in companions)
                {
                    consumedByCue.Add(c);
                }

                long totalBytes = SafeFileLength(cuePath) + companions.Sum(SafeFileLength);
                string rel = Path.GetRelativePath(fullRoot, cuePath);
                string plat = DetectRomPlatform(cuePath, rel, totalBytes);
                candidates.Add(new DiscoveredRomCandidate
                {
                    RomName = Path.GetFileNameWithoutExtension(cuePath),
                    FileName = Path.GetFileName(cuePath),
                    FullPath = Path.GetFullPath(cuePath),
                    RelativeDisplayPath = rel,
                    DetectedPlatform = plat,
                    SizeBytes = totalBytes,
                    CompanionFiles = companions,
                    AlreadyConnected = existingPaths.Contains(NormalizePathKey(cuePath))
                });
            }

            foreach (string file in files.OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
            {
                if (consumedByCue.Contains(file)) continue;
                string ext = Path.GetExtension(file);
                if (ext.Equals(".cue", StringComparison.OrdinalIgnoreCase)) continue;

                if (!StrictRomScanExts.Contains(ext))
                {
                    ignoredCount++;
                    continue;
                }

                long sizeBytes = SafeFileLength(file);
                if (ext.Equals(".bin", StringComparison.OrdinalIgnoreCase) && sizeBytes < 1024L * 1024L)
                {
                    ignoredCount++;
                    continue;
                }

                string rel = Path.GetRelativePath(fullRoot, file);
                string plat = DetectRomPlatform(file, rel, sizeBytes);
                candidates.Add(new DiscoveredRomCandidate
                {
                    RomName = Path.GetFileNameWithoutExtension(file),
                    FileName = Path.GetFileName(file),
                    FullPath = Path.GetFullPath(file),
                    RelativeDisplayPath = rel,
                    DetectedPlatform = plat,
                    SizeBytes = sizeBytes,
                    CompanionFiles = [],
                    AlreadyConnected = existingPaths.Contains(NormalizePathKey(file))
                });
            }
        }

        List<DiscoveredRomCandidate> ordered = candidates
            .OrderBy(c => c.RomName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.FileName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new RomFolderScanResult
        {
            FolderPath = fullRoot,
            Candidates = ordered,
            IgnoredNonRomCount = ignoredCount,
            TotalCandidateBytes = ordered.Sum(c => c.SizeBytes)
        };
    }

    public (string SemanticDir, string PcPortDir) EnsureGameWorkingDirs(string romName, string platformId)
    {
        EnsureWorkingEnvironmentDirs();
        string normPlat = NormalizePlatformId(platformId) ?? PlatformIds.Ps2;
        string safeName = SanitizeFolderName(romName);
        if (string.IsNullOrWhiteSpace(safeName)) safeName = "Untitled_ROM";

        string semanticDir = Path.Combine(SemanticRoot, safeName);
        string pcPortDir = Path.Combine(PcPortRoot, safeName);

        // Mirror real-world decomp/ & recomp/ structure under semantic/<RomName>/
        string decompDir = Path.Combine(semanticDir, "decomp");
        Directory.CreateDirectory(Path.Combine(decompDir, "asm"));
        Directory.CreateDirectory(Path.Combine(decompDir, "baserom"));
        Directory.CreateDirectory(Path.Combine(decompDir, "bridge"));
        Directory.CreateDirectory(Path.Combine(decompDir, "build"));
        Directory.CreateDirectory(Path.Combine(decompDir, "config"));
        Directory.CreateDirectory(Path.Combine(decompDir, "dataset"));
        Directory.CreateDirectory(Path.Combine(decompDir, "docs", "progress"));
        Directory.CreateDirectory(Path.Combine(decompDir, "include"));
        Directory.CreateDirectory(Path.Combine(decompDir, "src", "game"));
        Directory.CreateDirectory(Path.Combine(decompDir, "tools"));

        if (normPlat == PlatformIds.N64)
        {
            Directory.CreateDirectory(Path.Combine(decompDir, "src", "libultra"));
        }
        else if (normPlat == PlatformIds.Ps1)
        {
            Directory.CreateDirectory(Path.Combine(decompDir, "src", "psyq"));
        }
        else if (normPlat == PlatformIds.Pc)
        {
            Directory.CreateDirectory(Path.Combine(semanticDir, "intake"));
        }
        else
        {
            Directory.CreateDirectory(Path.Combine(decompDir, "src", "sce"));
        }

        if (normPlat != PlatformIds.Pc)
        {
            string recompDir = Path.Combine(semanticDir, "recomp");
            Directory.CreateDirectory(Path.Combine(recompDir, "src"));
            Directory.CreateDirectory(Path.Combine(recompDir, "output"));
            if (normPlat == PlatformIds.Ps2)
            {
                Directory.CreateDirectory(Path.Combine(recompDir, "disc"));
            }
        }

        // Mirror real-world port repo structure under pc port/<RomName>/
        Directory.CreateDirectory(Path.Combine(pcPortDir, "cmake"));
        Directory.CreateDirectory(Path.Combine(pcPortDir, "game"));
        Directory.CreateDirectory(Path.Combine(pcPortDir, "out"));
        Directory.CreateDirectory(Path.Combine(pcPortDir, "patches"));
        Directory.CreateDirectory(Path.Combine(pcPortDir, "port"));
        Directory.CreateDirectory(Path.Combine(pcPortDir, "third_party"));
        Directory.CreateDirectory(Path.Combine(pcPortDir, "tools"));
        Directory.CreateDirectory(Path.Combine(pcPortDir, "userdata", "memcard"));
        Directory.CreateDirectory(Path.Combine(pcPortDir, "releases"));

        return (semanticDir, pcPortDir);
    }

    public void RememberRomSourceFolder(string folderPath)
    {
        string full = Path.GetFullPath(folderPath.Trim().Trim('"'));
        if (!Directory.Exists(full)) return;

        GolemWorkspaceConfig cfg = LoadConfig();
        string key = NormalizePathKey(full);
        RomSourceFolderEntry? existing = cfg.RomSourceFolders.FirstOrDefault(r =>
            string.Equals(NormalizePathKey(r.Path), key, StringComparison.OrdinalIgnoreCase));

        string now = DateTime.UtcNow.ToString("O");
        if (existing is not null)
        {
            existing.LastScannedUtc = now;
        }
        else
        {
            string lbl = Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            cfg.RomSourceFolders.Add(new RomSourceFolderEntry
            {
                Path = full,
                Label = string.IsNullOrWhiteSpace(lbl) ? full : lbl,
                AddedAtUtc = now,
                LastScannedUtc = now
            });
        }
        SaveConfig(cfg);
    }

    public bool ForgetRomSourceFolder(string folderPath)
    {
        string key = NormalizePathKey(folderPath);
        GolemWorkspaceConfig cfg = LoadConfig();
        int removed = cfg.RomSourceFolders.RemoveAll(r =>
            string.Equals(NormalizePathKey(r.Path), key, StringComparison.OrdinalIgnoreCase));
        if (removed > 0)
        {
            SaveConfig(cfg);
            return true;
        }
        return false;
    }

    public List<ConnectedRomEntry> LinkRomsInPlace(
        string sourceFolderPath,
        IReadOnlyList<DiscoveredRomCandidate> selectedCandidates)
    {
        string fullSource = Path.GetFullPath(sourceFolderPath.Trim().Trim('"'));
        RememberRomSourceFolder(fullSource);
        EnsureWorkingEnvironmentDirs();

        GolemWorkspaceConfig cfg = LoadConfig();
        var added = new List<ConnectedRomEntry>();
        string now = DateTime.UtcNow.ToString("O");

        foreach (DiscoveredRomCandidate cand in selectedCandidates)
        {
            string plat = NormalizePlatformId(cand.DetectedPlatform) ?? PlatformIds.Ps2;
            string uniqueStem = ResolveUniqueRomStem(cfg, cand);
            (string semDir, string portDir) = EnsureGameWorkingDirs(uniqueStem, plat);

            string candFull = Path.GetFullPath(cand.FullPath);
            ConnectedRomEntry? existing = cfg.ConnectedRoms.FirstOrDefault(r =>
                string.Equals(NormalizePathKey(r.OriginalSourcePath), NormalizePathKey(candFull), StringComparison.OrdinalIgnoreCase)
                || string.Equals(NormalizePathKey(r.RomFilePath), NormalizePathKey(candFull), StringComparison.OrdinalIgnoreCase));

            var entry = existing ?? new ConnectedRomEntry();
            entry.Id = string.IsNullOrWhiteSpace(entry.Id) ? BuildProjectId(plat, Path.GetFileName(candFull)) : entry.Id;
            entry.RomName = uniqueStem;
            entry.Title = uniqueStem;
            entry.Platform = plat;
            entry.RomFilePath = candFull;
            entry.OriginalSourcePath = candFull;
            entry.SourceFolderPath = fullSource;
            entry.IsCopiedToGolem = false;
            entry.CompanionFiles = cand.CompanionFiles.Select(Path.GetFullPath).ToList();
            entry.SizeBytes = cand.SizeBytes;
            entry.SemanticDir = semDir;
            entry.PcPortDir = portDir;
            entry.AddedAtUtc ??= now;

            if (existing is null) cfg.ConnectedRoms.Add(entry);
            added.Add(entry);
        }

        SaveConfig(cfg);
        return added;
    }

    public ConnectedRomEntry ConnectPcGameFolder(
        string installDir,
        string title,
        string mainExeRelativePath,
        IReadOnlyList<string> selectedRelativeBinaries)
    {
        string fullInstall = Path.GetFullPath(installDir.Trim().Trim('"'));
        if (!Directory.Exists(fullInstall))
        {
            throw new DirectoryNotFoundException($"PC game folder does not exist: {fullInstall}");
        }

        string cleanTitle = string.IsNullOrWhiteSpace(title)
            ? Path.GetFileName(fullInstall.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            : title.Trim();
        if (string.IsNullOrWhiteSpace(cleanTitle)) cleanTitle = "PC Game";

        string safeStem = SanitizeFolderName(cleanTitle);
        (string semDir, string portDir) = EnsureGameWorkingDirs(safeStem, PlatformIds.Pc);
        Directory.CreateDirectory(Path.Combine(portDir, "src"));
        Directory.CreateDirectory(Path.Combine(portDir, "deploy"));

        PcIntakeManifest intake = PcGameDeployService.SnapshotBinariesToIntake(
            fullInstall, semDir, cleanTitle, mainExeRelativePath, selectedRelativeBinaries);

        string mainExeFull = Path.GetFullPath(Path.Combine(fullInstall, intake.MainExeRelative.Replace('/', Path.DirectorySeparatorChar)));
        long totalBytes = intake.Binaries.Sum(b => b.SizeBytes);

        GolemWorkspaceConfig cfg = LoadConfig();
        ConnectedRomEntry? existing = cfg.ConnectedRoms.FirstOrDefault(r =>
            string.Equals(r.Platform, PlatformIds.Pc, StringComparison.OrdinalIgnoreCase)
            && (string.Equals(NormalizePathKey(r.SourceFolderPath), NormalizePathKey(fullInstall), StringComparison.OrdinalIgnoreCase)
                || string.Equals(r.Title, cleanTitle, StringComparison.OrdinalIgnoreCase)));

        var entry = existing ?? new ConnectedRomEntry();
        entry.Id = string.IsNullOrWhiteSpace(entry.Id) ? BuildProjectId(PlatformIds.Pc, fullInstall) : entry.Id;
        entry.RomName = safeStem;
        entry.Title = cleanTitle;
        entry.Platform = PlatformIds.Pc;
        entry.RomFilePath = mainExeFull;
        entry.OriginalSourcePath = mainExeFull;
        entry.SourceFolderPath = fullInstall;
        entry.IsCopiedToGolem = false;
        entry.CompanionFiles = intake.Binaries
            .Where(b => !string.Equals(b.RelativePath, intake.MainExeRelative, StringComparison.OrdinalIgnoreCase))
            .Select(b => Path.GetFullPath(Path.Combine(fullInstall, b.RelativePath.Replace('/', Path.DirectorySeparatorChar))))
            .ToList();
        entry.SizeBytes = totalBytes;
        entry.SemanticDir = semDir;
        entry.PcPortDir = portDir;
        entry.AddedAtUtc ??= DateTime.UtcNow.ToString("O");

        if (existing is null)
        {
            cfg.ConnectedRoms.Add(entry);
        }

        SaveConfig(cfg);
        return entry;
    }

    public async Task<List<ConnectedRomEntry>> CopyRomsIntoGolemAsync(
        string sourceFolderPath,
        IReadOnlyList<DiscoveredRomCandidate> selectedCandidates,
        IProgress<RomCopyProgress>? progress,
        CancellationToken ct)
    {
        string fullSource = Path.GetFullPath(sourceFolderPath.Trim().Trim('"'));
        RememberRomSourceFolder(fullSource);
        EnsureWorkingEnvironmentDirs();

        GolemWorkspaceConfig cfg = LoadConfig();
        var copiedEntries = new List<ConnectedRomEntry>();
        long totalBytes = Math.Max(1L, selectedCandidates.Sum(c => c.SizeBytes));
        long completedBytes = 0L;
        string now = DateTime.UtcNow.ToString("O");

        for (int i = 0; i < selectedCandidates.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            DiscoveredRomCandidate cand = selectedCandidates[i];
            string plat = NormalizePlatformId(cand.DetectedPlatform) ?? PlatformIds.Ps2;
            string uniqueStem = ResolveUniqueRomStem(cfg, cand);
            (string semDir, string portDir) = EnsureGameWorkingDirs(uniqueStem, plat);

            string destMainPath;
            var destCompanions = new List<string>();

            string consoleRomsDir = GetRomsConsoleDir(plat);
            Directory.CreateDirectory(consoleRomsDir);

            if (cand.CompanionFiles.Count > 0)
            {
                string cueDir = Path.Combine(consoleRomsDir, SanitizeFolderName(uniqueStem));
                Directory.CreateDirectory(cueDir);
                destMainPath = Path.Combine(cueDir, Path.GetFileName(cand.FullPath));
                await CopySingleFileAtomicAsync(cand.FullPath, destMainPath, (delta) =>
                {
                    double pct = 100.0 * (completedBytes + delta) / totalBytes;
                    progress?.Report(new RomCopyProgress(i + 1, selectedCandidates.Count, cand.FileName, Math.Clamp(pct, 0, 100),
                        $"Copying {cand.FileName} ({i + 1}/{selectedCandidates.Count})..."));
                }, ct).ConfigureAwait(false);
                completedBytes += SafeFileLength(cand.FullPath);

                foreach (string compSrc in cand.CompanionFiles)
                {
                    string compDst = Path.Combine(cueDir, Path.GetFileName(compSrc));
                    await CopySingleFileAtomicAsync(compSrc, compDst, (delta) =>
                    {
                        double pct = 100.0 * (completedBytes + delta) / totalBytes;
                        progress?.Report(new RomCopyProgress(i + 1, selectedCandidates.Count, Path.GetFileName(compSrc), Math.Clamp(pct, 0, 100),
                            $"Copying {Path.GetFileName(compSrc)} ({i + 1}/{selectedCandidates.Count})..."));
                    }, ct).ConfigureAwait(false);
                    completedBytes += SafeFileLength(compSrc);
                    destCompanions.Add(compDst);
                }
            }
            else
            {
                destMainPath = Path.Combine(consoleRomsDir, Path.GetFileName(cand.FullPath));
                await CopySingleFileAtomicAsync(cand.FullPath, destMainPath, (delta) =>
                {
                    double pct = 100.0 * (completedBytes + delta) / totalBytes;
                    progress?.Report(new RomCopyProgress(i + 1, selectedCandidates.Count, cand.FileName, Math.Clamp(pct, 0, 100),
                        $"Copying {cand.FileName} ({i + 1}/{selectedCandidates.Count})..."));
                }, ct).ConfigureAwait(false);
                completedBytes += SafeFileLength(cand.FullPath);
            }

            string candFull = Path.GetFullPath(cand.FullPath);
            ConnectedRomEntry? existing = cfg.ConnectedRoms.FirstOrDefault(r =>
                string.Equals(NormalizePathKey(r.OriginalSourcePath), NormalizePathKey(candFull), StringComparison.OrdinalIgnoreCase)
                || string.Equals(NormalizePathKey(r.RomFilePath), NormalizePathKey(destMainPath), StringComparison.OrdinalIgnoreCase));

            var entry = existing ?? new ConnectedRomEntry();
            entry.Id = string.IsNullOrWhiteSpace(entry.Id) ? BuildProjectId(plat, Path.GetFileName(destMainPath)) : entry.Id;
            entry.RomName = uniqueStem;
            entry.Title = uniqueStem;
            entry.Platform = plat;
            entry.RomFilePath = Path.GetFullPath(destMainPath);
            entry.OriginalSourcePath = candFull;
            entry.SourceFolderPath = fullSource;
            entry.IsCopiedToGolem = true;
            entry.CompanionFiles = destCompanions;
            entry.SizeBytes = cand.SizeBytes;
            entry.SemanticDir = semDir;
            entry.PcPortDir = portDir;
            entry.AddedAtUtc ??= now;

            if (existing is null) cfg.ConnectedRoms.Add(entry);
            copiedEntries.Add(entry);
        }

        SaveConfig(cfg);
        progress?.Report(new RomCopyProgress(selectedCandidates.Count, selectedCandidates.Count, "", 100,
            $"Copied {copiedEntries.Count} ROM(s) into Golem."));
        return copiedEntries;
    }

    public bool RemoveConnectedRom(string romIdOrPath, bool deleteCopiedRomFile = false)
    {
        if (string.IsNullOrWhiteSpace(romIdOrPath)) return false;
        GolemWorkspaceConfig cfg = LoadConfig();
        ConnectedRomEntry? match = cfg.ConnectedRoms.FirstOrDefault(r =>
            string.Equals(r.Id, romIdOrPath, StringComparison.OrdinalIgnoreCase)
            || string.Equals(NormalizePathKey(r.RomFilePath), NormalizePathKey(romIdOrPath), StringComparison.OrdinalIgnoreCase));

        if (match is null) return false;

        if (deleteCopiedRomFile && match.IsCopiedToGolem)
        {
            string romsPrefix = NormalizePathKey(RomsRoot) + Path.DirectorySeparatorChar;
            string targetNorm = NormalizePathKey(match.RomFilePath);
            if (targetNorm.StartsWith(romsPrefix, StringComparison.OrdinalIgnoreCase))
            {
                try { if (File.Exists(match.RomFilePath)) File.Delete(match.RomFilePath); } catch { }
                foreach (string comp in match.CompanionFiles)
                {
                    if (NormalizePathKey(comp).StartsWith(romsPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        try { if (File.Exists(comp)) File.Delete(comp); } catch { }
                    }
                }
            }
        }

        cfg.ConnectedRoms.Remove(match);
        SaveConfig(cfg);
        return true;
    }

    public static bool IsRomEntryPresent(ConnectedRomEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.RomFilePath) || !File.Exists(entry.RomFilePath))
        {
            return false;
        }
        foreach (string comp in entry.CompanionFiles)
        {
            if (string.IsNullOrWhiteSpace(comp) || !File.Exists(comp))
            {
                return false;
            }
        }
        return true;
    }

    public ConnectedRomEntry ReconnectRomFile(string romId, string newRomFilePath)
    {
        string full = Path.GetFullPath(newRomFilePath.Trim().Trim('"'));
        if (!File.Exists(full))
        {
            throw new FileNotFoundException("Selected ROM file does not exist.", full);
        }

        GolemWorkspaceConfig cfg = LoadConfig();
        ConnectedRomEntry entry = cfg.ConnectedRoms.FirstOrDefault(r =>
            string.Equals(r.Id, romId, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Connected ROM '{romId}' was not found.");

        entry.RomFilePath = full;
        entry.OriginalSourcePath = full;
        entry.SourceFolderPath = Path.GetDirectoryName(full) ?? entry.SourceFolderPath;
        entry.IsCopiedToGolem = NormalizePathKey(full).StartsWith(NormalizePathKey(RomsRoot) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        entry.SizeBytes = SafeFileLength(full);

        if (Path.GetExtension(full).Equals(".cue", StringComparison.OrdinalIgnoreCase))
        {
            entry.CompanionFiles = ParseCueCompanionFiles(full, Path.GetDirectoryName(full)!);
            entry.SizeBytes += entry.CompanionFiles.Sum(SafeFileLength);
        }
        else
        {
            entry.CompanionFiles = [];
        }

        SaveConfig(cfg);
        return entry;
    }

    public int ReconnectRomsFromFolder(string newFolderPath, string? targetRomId = null)
    {
        RomFolderScanResult scan = ScanRomsFolder(newFolderPath);
        RememberRomSourceFolder(scan.FolderPath);

        GolemWorkspaceConfig cfg = LoadConfig();
        int reconnected = 0;

        foreach (ConnectedRomEntry entry in cfg.ConnectedRoms)
        {
            if (!string.IsNullOrWhiteSpace(targetRomId)
                && !string.Equals(entry.Id, targetRomId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (string.IsNullOrWhiteSpace(targetRomId) && IsRomEntryPresent(entry))
            {
                continue;
            }

            string prevFileName = Path.GetFileName(entry.RomFilePath);
            DiscoveredRomCandidate? match = scan.Candidates.FirstOrDefault(c =>
                string.Equals(c.FileName, prevFileName, StringComparison.OrdinalIgnoreCase))
                ?? scan.Candidates.FirstOrDefault(c =>
                    string.Equals(c.RomName, entry.RomName, StringComparison.OrdinalIgnoreCase));

            if (match is null) continue;

            entry.RomFilePath = match.FullPath;
            entry.OriginalSourcePath = match.FullPath;
            entry.SourceFolderPath = scan.FolderPath;
            entry.IsCopiedToGolem = NormalizePathKey(match.FullPath).StartsWith(NormalizePathKey(RomsRoot) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            entry.CompanionFiles = match.CompanionFiles.ToList();
            entry.SizeBytes = match.SizeBytes;
            reconnected++;
        }

        if (reconnected > 0)
        {
            SaveConfig(cfg);
        }
        return reconnected;
    }

    public (Dictionary<string, IReadOnlyList<GameCanvasSnapshot>> ByPlatform, List<ResolvedProjectRecord> AllRecords)
        ResolveAllProjects(string hubRoot, IReadOnlyList<IPlatformProvider> providers)
    {
        var providerMap = providers.ToDictionary(p => p.Id, p => p, StringComparer.OrdinalIgnoreCase);
        var byPlatformList = providers.ToDictionary(p => p.Id, _ => new List<GameCanvasSnapshot>(), StringComparer.OrdinalIgnoreCase);
        var records = new List<ResolvedProjectRecord>();
        var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        GolemWorkspaceConfig config = LoadConfig();

        // 0. ROM-managed working environment entries (Golem/semantic/<RomName> & Golem/pc port/<RomName>)
        foreach (ConnectedRomEntry rom in config.ConnectedRoms)
        {
            string plat = NormalizePlatformId(rom.Platform) ?? PlatformIds.Ps2;
            if (!providerMap.TryGetValue(plat, out IPlatformProvider? provider)) continue;

            string semDir = !string.IsNullOrWhiteSpace(rom.SemanticDir)
                ? rom.SemanticDir
                : Path.Combine(SemanticRoot, SanitizeFolderName(rom.RomName));
            string portDir = !string.IsNullOrWhiteSpace(rom.PcPortDir)
                ? rom.PcPortDir
                : Path.Combine(PcPortRoot, SanitizeFolderName(rom.RomName));

            string semKey = NormalizePathKey(semDir);
            seenDirs.Add(semKey);

            bool romPresent = IsRomEntryPresent(rom);
            bool disconnected = !romPresent;

            var slots = new ProjectSlotMap
            {
                RetailMedia = rom.RomFilePath,
                Recomp = Path.Combine(semDir, "recomp"),
                Decomp = Path.Combine(semDir, "decomp"),
                Port = portDir,
                Progress = Path.Combine(semDir, "decomp", "docs", "progress", "summary.json")
            };

            GameCanvasSnapshot snap = Directory.Exists(semDir)
                ? provider.ScanGameDirectory(string.IsNullOrWhiteSpace(rom.Title) ? rom.RomName : rom.Title, semDir, slots)
                : new GameCanvasSnapshot
                {
                    PlatformId = plat,
                    Title = string.IsNullOrWhiteSpace(rom.Title) ? rom.RomName : rom.Title,
                    Subtitle = disconnected ? "ROM disconnected" : "Ready in semantic/",
                    StatusBadge = disconnected ? "DISCONNECTED" : "ROM READY",
                    StatusAccentHex = disconnected ? "#EF4444" : "#38BDF8"
                };

            snap.GameDir = semDir;
            snap.DecompDir = Path.Combine(semDir, "decomp");
            snap.RecompDir = Path.Combine(semDir, "recomp");
            snap.IsRomDisconnected = disconnected;
            snap.IsRomCopied = rom.IsCopiedToGolem;
            snap.RomFilePath = rom.RomFilePath;
            snap.RomSourceFolder = rom.SourceFolderPath;
            snap.PcInstallDir = plat == PlatformIds.Pc ? rom.SourceFolderPath : null;
            snap.SemanticDir = semDir;
            snap.PcPortDir = portDir;
            snap.ProjectSource = disconnected
                ? "Disconnected"
                : plat == PlatformIds.Pc
                    ? "Linked PC Game"
                    : (rom.IsCopiedToGolem ? "Copied ROM" : "Linked ROM");

            var slotStatus = new SlotStatusSummary
            {
                HasRetailMedia = romPresent || (plat == PlatformIds.Pc && File.Exists(Path.Combine(semDir, "intake", PcGameDeployService.IntakeManifestFileName))),
                HasRecomp = DirectoryHasAnyFile(slots.Recomp),
                HasDecomp = DirectoryHasAnyFile(Path.Combine(semDir, "decomp", "src"))
                    || DirectoryHasAnyFile(Path.Combine(semDir, "decompiled"))
                    || File.Exists(slots.Progress),
                HasPort = (plat == PlatformIds.Pc && (PcGameDeployService.ResolveDeployStageFiles(portDir).Files.Count > 0 || DirectoryHasAnyFile(Path.Combine(portDir, "src"))))
                    || DirectoryHasAnyFile(Path.Combine(portDir, "port"))
                    || DirectoryHasAnyFile(Path.Combine(portDir, "game"))
                    || DirectoryHasAnyFile(Path.Combine(portDir, "out")),
                HasProgress = File.Exists(slots.Progress),
                HasManifest = false
            };

            byPlatformList[provider.Id].Add(snap);
            records.Add(new ResolvedProjectRecord
            {
                Id = rom.Id,
                Title = snap.Title,
                Platform = plat,
                RootPath = semDir,
                Mode = "semantic",
                Source = snap.ProjectSource,
                IsRomManaged = true,
                IsRomCopied = rom.IsCopiedToGolem,
                IsRomDisconnected = disconnected,
                RomFilePath = rom.RomFilePath,
                RomSourceFolder = rom.SourceFolderPath,
                PcInstallDir = plat == PlatformIds.Pc ? rom.SourceFolderPath : null,
                SemanticDir = semDir,
                PcPortDir = portDir,
                WriteLocalManifest = false,
                Slots = slots,
                SlotStatus = slotStatus,
                Snapshot = snap
            });
        }

        void AddResolvedRecord(
            string title,
            string platformId,
            string rootPath,
            string mode,
            string source,
            bool writeLocalManifest,
            ProjectSlotMap slots,
            string? manifestPath)
        {
            if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath)) return;
            string key = NormalizePathKey(rootPath);
            if (!seenDirs.Add(key)) return;

            if (!providerMap.TryGetValue(platformId, out IPlatformProvider? provider))
            {
                return;
            }

            var resolvedSlots = new ProjectSlotMap
            {
                RetailMedia = ResolveSlotPath(rootPath, slots.RetailMedia),
                Recomp = ResolveSlotPath(rootPath, slots.Recomp),
                Decomp = ResolveSlotPath(rootPath, slots.Decomp),
                Port = ResolveSlotPath(rootPath, slots.Port),
                Progress = ResolveSlotPath(rootPath, slots.Progress)
            };

            GameCanvasSnapshot snap = provider.ScanGameDirectory(title, rootPath, resolvedSlots);
            snap.GameDir ??= rootPath;
            snap.ManifestPath = manifestPath;
            snap.ProjectSource = source;

            SlotStatusSummary status = EvaluateSlotStatus(rootPath, resolvedSlots, manifestPath);
            byPlatformList[provider.Id].Add(snap);
            records.Add(new ResolvedProjectRecord
            {
                Id = BuildProjectId(platformId, rootPath),
                Title = snap.Title,
                Platform = platformId,
                RootPath = rootPath,
                Mode = mode,
                Source = source,
                ManifestPath = manifestPath,
                WriteLocalManifest = writeLocalManifest,
                Slots = resolvedSlots,
                SlotStatus = status,
                Snapshot = snap
            });
        }

        // 1. Explicit connected projects (merging live golem.project.json if present)
        foreach (ConnectedProjectEntry conn in config.ConnectedProjects)
        {
            if (string.IsNullOrWhiteSpace(conn.RootPath) || !Directory.Exists(conn.RootPath)) continue;
            string fullRoot = Path.GetFullPath(conn.RootPath);

            GolemProjectManifest? liveManifest = TryReadManifest(fullRoot, out string? manifestPath);
            string title = !string.IsNullOrWhiteSpace(liveManifest?.Title) ? liveManifest.Title : conn.Title;
            string platform = NormalizePlatformId(liveManifest?.Platform)
                ?? NormalizePlatformId(conn.Platform)
                ?? PlatformIds.Ps2;
            string mode = !string.IsNullOrWhiteSpace(liveManifest?.Mode) ? liveManifest.Mode : conn.Mode;

            ProjectSlotMap mergedSlots = new()
            {
                RetailMedia = liveManifest?.Slots.RetailMedia ?? conn.Slots.RetailMedia,
                Recomp = liveManifest?.Slots.Recomp ?? conn.Slots.Recomp,
                Decomp = liveManifest?.Slots.Decomp ?? conn.Slots.Decomp,
                Port = liveManifest?.Slots.Port ?? conn.Slots.Port,
                Progress = liveManifest?.Slots.Progress ?? conn.Slots.Progress
            };

            AddResolvedRecord(
                title,
                platform,
                fullRoot,
                mode,
                "Connected",
                conn.WriteLocalManifest,
                mergedSlots,
                manifestPath);
        }

        // 2. Enabled Watched Roots
        foreach (WatchedRootEntry watched in config.WatchedRoots.Where(w => w.Enabled))
        {
            if (string.IsNullOrWhiteSpace(watched.Path) || !Directory.Exists(watched.Path)) continue;
            string watchedFull = Path.GetFullPath(watched.Path);

            // Tier 1: Manifest-anchored projects anywhere up to depth 3
            foreach (string projDir in FindManifestDirs(watchedFull, maxDepth: 3))
            {
                GolemProjectManifest? manifest = TryReadManifest(projDir, out string? manifestPath);
                if (manifest is null) continue;
                string plat = NormalizePlatformId(manifest.Platform) ?? PlatformIds.Ps2;
                string title = string.IsNullOrWhiteSpace(manifest.Title) ? Path.GetFileName(projDir) : manifest.Title;
                string mode = string.IsNullOrWhiteSpace(manifest.Mode) ? DefaultModeForPlatform(plat) : manifest.Mode;
                AddResolvedRecord(title, plat, projDir, mode, "Manifest", true, manifest.Slots, manifestPath);
            }

            // Tier 2: Platform convention folders inside watched root
            ScanConventionSubfoldersInWatchedRoot(watchedFull, AddResolvedRecord, seenDirs);

            // Tier 3: Direct child folders with clear auto-detected project markers
            try
            {
                foreach (string child in Directory.GetDirectories(watchedFull).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
                {
                    string childName = Path.GetFileName(child);
                    if (SkipScanDirs.Contains(childName) || IsPlatformFolderName(childName)) continue;
                    if (seenDirs.Contains(NormalizePathKey(child))) continue;

                    FolderInspectionResult inspected = InspectFolder(child);
                    if (!string.Equals(inspected.PlatformConfidence, "unknown", StringComparison.OrdinalIgnoreCase))
                    {
                        AddResolvedRecord(
                            inspected.SuggestedTitle,
                            inspected.DetectedPlatform,
                            child,
                            inspected.SuggestedMode,
                            "Watched",
                            false,
                            inspected.DetectedSlots,
                            inspected.ExistingManifestPath);
                    }
                }
            }
            catch { }
        }

        // 3. Legacy Hub Root Auto-Discovery
        if (config.AutoDiscoverHubRoot && !string.IsNullOrWhiteSpace(hubRoot) && PlatformRegistry.IsDecompHubRoot(hubRoot))
        {
            foreach (IPlatformProvider provider in providers)
            {
                foreach (GameCanvasSnapshot snap in provider.ScanGames(hubRoot))
                {
                    string gameDir = snap.GameDir ?? "";
                    string key = string.IsNullOrWhiteSpace(gameDir)
                        ? $"virtual|{provider.Id}|{snap.Title}"
                        : NormalizePathKey(gameDir);

                    if (!seenDirs.Add(key)) continue;

                    string? manifestPath = null;
                    GolemProjectManifest? manifest = !string.IsNullOrWhiteSpace(gameDir)
                        ? TryReadManifest(gameDir, out manifestPath)
                        : null;

                    FolderInspectionResult? quick = !string.IsNullOrWhiteSpace(gameDir) && Directory.Exists(gameDir)
                        ? InspectFolder(gameDir)
                        : null;

                    snap.ManifestPath ??= manifestPath;
                    snap.ProjectSource ??= manifest is not null ? "Manifest" : "Hub";

                    byPlatformList[provider.Id].Add(snap);
                    records.Add(new ResolvedProjectRecord
                    {
                        Id = BuildProjectId(provider.Id, string.IsNullOrWhiteSpace(gameDir) ? snap.Title : gameDir),
                        Title = snap.Title,
                        Platform = provider.Id,
                        RootPath = gameDir,
                        Mode = manifest?.Mode ?? quick?.SuggestedMode ?? DefaultModeForPlatform(provider.Id),
                        Source = manifest is not null ? "Manifest" : "Hub",
                        ManifestPath = manifestPath,
                        WriteLocalManifest = manifest is not null,
                        Slots = manifest?.Slots ?? quick?.DetectedSlots ?? new ProjectSlotMap(),
                        SlotStatus = quick?.SlotStatus ?? new SlotStatusSummary(),
                        Snapshot = snap
                    });
                }
            }
        }

        var finalByPlat = new Dictionary<string, IReadOnlyList<GameCanvasSnapshot>>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in byPlatformList)
        {
            finalByPlat[kv.Key] = kv.Value.OrderBy(g => g.Title, StringComparer.OrdinalIgnoreCase).ToList();
        }

        List<ResolvedProjectRecord> orderedRecords = records
            .OrderBy(r => r.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return (finalByPlat, orderedRecords);
    }

    private static readonly HashSet<string> ReferenceSourceExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".c", ".cpp", ".cc", ".h", ".hpp", ".s", ".asm", ".py", ".rs"
    };

    private static readonly HashSet<string> ReferenceSkipDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "node_modules", "build", "out", "bin", "obj", "__pycache__", ".vs", ".idea"
    };

    /// <summary>
    /// Links an external vanilla decomp or PC port folder into the Reference Library as read-only.
    /// </summary>
    public ReferenceLibraryLinkEntry AddReferenceFolder(string folderPath, string? label = null)
    {
        string full = NormalizePathKey(folderPath);
        if (!Directory.Exists(full))
        {
            throw new DirectoryNotFoundException($"Reference folder not found: {full}");
        }

        GolemWorkspaceConfig config = LoadConfig();
        ReferenceLibraryLinkEntry? existing = config.ReferenceFolders
            .FirstOrDefault(r => string.Equals(NormalizePathKey(r.Path), full, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            return existing;
        }

        string resolvedLabel = string.IsNullOrWhiteSpace(label)
            ? Path.GetFileName(full)
            : label.Trim();
        var entry = new ReferenceLibraryLinkEntry
        {
            Path = full,
            Label = string.IsNullOrWhiteSpace(resolvedLabel) ? full : resolvedLabel,
            AddedAtUtc = DateTime.UtcNow.ToString("O")
        };
        config.ReferenceFolders.Add(entry);
        SaveConfig(config);
        return entry;
    }

    /// <summary>
    /// Unlinks an externally linked Reference Library folder without modifying files on disk.
    /// </summary>
    public bool RemoveReferenceFolder(string folderPath)
    {
        string key = NormalizePathKey(folderPath);
        GolemWorkspaceConfig config = LoadConfig();
        int removed = config.ReferenceFolders.RemoveAll(r =>
            string.Equals(NormalizePathKey(r.Path), key, StringComparison.OrdinalIgnoreCase));
        if (removed > 0)
        {
            SaveConfig(config);
            return true;
        }
        return false;
    }

    /// <summary>
    /// Scans `reference_library/` and externally linked reference folders for read-only vanilla references.
    /// </summary>
    public List<ReferenceLibraryEntry> ScanReferenceLibrary()
    {
        var entries = new List<ReferenceLibraryEntry>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (Directory.Exists(ReferenceLibraryRoot))
        {
            try
            {
                foreach (string dir in Directory.GetDirectories(ReferenceLibraryRoot).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
                {
                    string name = Path.GetFileName(dir);
                    if (name.StartsWith(".", StringComparison.Ordinal)) continue;

                    string? containerHint = name.ToLowerInvariant() switch
                    {
                        "decomps" or "decomp" => "decomp",
                        "pc_ports" or "pc ports" or "pcports" or "ports" => "pc_port",
                        _ => null
                    };

                    if (containerHint is not null)
                    {
                        foreach (string sub in Directory.GetDirectories(dir).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
                        {
                            if (Path.GetFileName(sub).StartsWith(".", StringComparison.Ordinal)) continue;
                            string subKey = NormalizePathKey(sub);
                            if (seenPaths.Add(subKey))
                            {
                                entries.Add(InspectReferenceFolder(sub, null, containerHint, null, isLinkedExternal: false));
                            }
                        }
                        continue;
                    }

                    string key = NormalizePathKey(dir);
                    if (seenPaths.Add(key))
                    {
                        entries.Add(InspectReferenceFolder(dir, null, null, null, isLinkedExternal: false));
                    }
                }
            }
            catch { }
        }

        GolemWorkspaceConfig config = LoadConfig();
        foreach (ReferenceLibraryLinkEntry link in config.ReferenceFolders)
        {
            if (string.IsNullOrWhiteSpace(link.Path)) continue;
            string key = NormalizePathKey(link.Path);
            if (!seenPaths.Add(key)) continue;

            entries.Add(InspectReferenceFolder(
                key,
                string.IsNullOrWhiteSpace(link.Label) ? null : link.Label,
                string.IsNullOrWhiteSpace(link.Category) ? null : link.Category,
                string.IsNullOrWhiteSpace(link.Platform) ? null : link.Platform,
                isLinkedExternal: true));
        }

        return entries.OrderBy(e => e.Title, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static readonly Regex RepoSlugParenSuffixRegex = new(
        @"\s*\([a-z0-9._-]+-(?:decomp|recomp|port|pc-port|pcport)\)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string CleanReferenceDisplayTitle(string rawFolderName)
    {
        string trimmed = (rawFolderName ?? "").Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) return trimmed;
        string cleaned = RepoSlugParenSuffixRegex.Replace(trimmed, "").Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? trimmed : cleaned;
    }

    public static ReferenceLibraryEntry InspectReferenceFolder(
        string folderPath,
        string? labelOverride = null,
        string? categoryHint = null,
        string? platformOverride = null,
        bool isLinkedExternal = false)
    {
        string rawFolderName = Path.GetFileName(folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(rawFolderName)) rawFolderName = folderPath;

        string title = !string.IsNullOrWhiteSpace(labelOverride)
            ? labelOverride.Trim()
            : CleanReferenceDisplayTitle(rawFolderName);
        if (string.IsNullOrWhiteSpace(title)) title = rawFolderName;

        if (!Directory.Exists(folderPath))
        {
            return new ReferenceLibraryEntry
            {
                Title = title,
                RawFolderName = rawFolderName,
                Platform = NormalizeReferencePlatform(platformOverride) ?? "multi",
                Category = NormalizeReferenceCategory(categoryHint) ?? "decomp",
                MaterialType = "Folder not found",
                Path = folderPath,
                Summary = "Linked folder not found on disk",
                IsLinkedExternal = isLinkedExternal,
                IsMissing = true,
                ReadOnlyVanilla = true
            };
        }

        string? upstreamUrl = TryReadGitOriginUrl(folderPath);
        (string readmeSummary, string readmeWindow) = TryReadReadmeSummaryAndWindow(folderPath);
        (int srcCount, long sizeBytes) = MeasureReferenceFolder(folderPath);

        string category = NormalizeReferenceCategory(categoryHint) ?? DetectReferenceCategory(folderPath, rawFolderName, title, upstreamUrl, readmeSummary);
        string platform = NormalizeReferencePlatform(platformOverride) ?? DetectReferencePlatform(folderPath, title, upstreamUrl, readmeSummary);
        string materialType = DetectReferenceMaterialType(folderPath, category, readmeWindow);

        string summary = !string.IsNullOrWhiteSpace(readmeSummary)
            ? readmeSummary
            : (FormatUpstreamDisplay(upstreamUrl) ?? $"Vanilla {category.Replace('_', ' ')} reference ({srcCount:N0} source files)");

        return new ReferenceLibraryEntry
        {
            Title = title,
            RawFolderName = rawFolderName,
            Platform = platform,
            Category = category,
            MaterialType = materialType,
            Path = folderPath,
            UpstreamUrl = upstreamUrl,
            Summary = summary,
            SourceFileCount = srcCount,
            SizeBytes = sizeBytes,
            IsLinkedExternal = isLinkedExternal,
            IsMissing = false,
            ReadOnlyVanilla = true
        };
    }

    private static string DetectReferenceMaterialType(string root, string category, string readmeWindow)
    {
        string lowerReadme = (readmeWindow ?? "").ToLowerInvariant();
        bool isSemantic = File.Exists(Path.Combine(root, "semantic_overrides.json"))
            || (Directory.Exists(Path.Combine(root, "decomp")) && Directory.Exists(Path.Combine(root, "recomp")))
            || lowerReadme.Contains("semantic decompilation", StringComparison.Ordinal);

        string summaryJson = Path.Combine(root, "docs", "progress", "summary.json");
        bool summaryHasMatching = false;
        if (File.Exists(summaryJson))
        {
            try
            {
                string head = ReadFileHead(summaryJson, 4096);
                if (head.Contains("\"mode\": \"semantic\"", StringComparison.OrdinalIgnoreCase)
                    || head.Contains("\"mode\":\"semantic\"", StringComparison.OrdinalIgnoreCase))
                {
                    isSemantic = true;
                }
                else if (head.Contains("\"matched_code\"", StringComparison.OrdinalIgnoreCase)
                         || head.Contains("\"matched_functions\"", StringComparison.OrdinalIgnoreCase))
                {
                    summaryHasMatching = true;
                }
            }
            catch { }
        }

        bool isByteMatching = !isSemantic && (
            lowerReadme.Contains("matching decompilation", StringComparison.Ordinal)
            || lowerReadme.Contains("byte for byte", StringComparison.Ordinal)
            || lowerReadme.Contains("byte-for-byte", StringComparison.Ordinal)
            || lowerReadme.Contains("identical to the disc", StringComparison.Ordinal)
            || lowerReadme.Contains("sha-1 matches", StringComparison.Ordinal)
            || lowerReadme.Contains("sha1 matches", StringComparison.Ordinal)
            || lowerReadme.Contains("100% matching", StringComparison.Ordinal)
            || Directory.Exists(Path.Combine(root, "src", "nonmatching"))
            || Directory.Exists(Path.Combine(root, "nonmatching"))
            || File.Exists(Path.Combine(root, "objdiff.json"))
            || File.Exists(Path.Combine(root, "tools", "match.py"))
            || File.Exists(Path.Combine(root, "tools", "objcmp.py"))
            || File.Exists(Path.Combine(root, "config", "sha1sums.txt"))
            || File.Exists(Path.Combine(root, "docs", "pal", "progress.json"))
            || summaryHasMatching);

        return category switch
        {
            "pc_port" => "Native PC port",
            "mixed" => isByteMatching ? "Byte-matching decompilation & PC port"
                     : isSemantic ? "Semantic decompilation & PC port"
                     : "Decompilation & PC port",
            "decomp" => isByteMatching ? "Byte-matching decompilation"
                     : isSemantic ? "Semantic decompilation"
                     : "Decompilation",
            _ => "Reference codebase"
        };
    }

    private static string ReadFileHead(string path, int maxChars)
    {
        using var sr = new StreamReader(path);
        char[] buf = new char[maxChars];
        int read = sr.ReadBlock(buf, 0, maxChars);
        return read > 0 ? new string(buf, 0, read) : "";
    }

    private static string? TryReadGitOriginUrl(string root)
    {
        string gitCfg = Path.Combine(root, ".git", "config");
        if (!File.Exists(gitCfg)) return null;
        try
        {
            bool inOrigin = false;
            foreach (string raw in File.ReadLines(gitCfg))
            {
                string line = raw.Trim();
                if (line.StartsWith("[", StringComparison.Ordinal))
                {
                    inOrigin = line.Equals("[remote \"origin\"]", StringComparison.OrdinalIgnoreCase);
                    continue;
                }
                if (inOrigin && line.StartsWith("url", StringComparison.OrdinalIgnoreCase))
                {
                    int eq = line.IndexOf('=');
                    if (eq > 0)
                    {
                        return line[(eq + 1)..].Trim();
                    }
                }
            }
        }
        catch { }
        return null;
    }

    private static (string Summary, string Window) TryReadReadmeSummaryAndWindow(string root)
    {
        foreach (string name in new[] { "README.md", "readme.md", "README.txt", "README" })
        {
            string path = Path.Combine(root, name);
            if (!File.Exists(path)) continue;
            try
            {
                var windowSb = new StringBuilder();
                string summary = "";
                foreach (string raw in File.ReadLines(path).Take(120))
                {
                    if (windowSb.Length < 8192)
                    {
                        windowSb.AppendLine(raw);
                    }
                    if (!string.IsNullOrWhiteSpace(summary)) continue;

                    string t = raw.Trim();
                    if (string.IsNullOrWhiteSpace(t)) continue;
                    if (t.StartsWith("#", StringComparison.Ordinal)
                        || t.StartsWith("![", StringComparison.Ordinal)
                        || t.StartsWith("[![", StringComparison.Ordinal)
                        || t.StartsWith("<", StringComparison.Ordinal)
                        || t.StartsWith("---", StringComparison.Ordinal)
                        || t.StartsWith("```", StringComparison.Ordinal)
                        || t.StartsWith(">", StringComparison.Ordinal))
                    {
                        continue;
                    }
                    string clean = Regex.Replace(t, @"\[([^\]]+)\]\([^)]+\)", "$1");
                    clean = clean.Replace("`", "").Replace("**", "").Trim();
                    if (clean.Length > 140) clean = clean[..137].TrimEnd() + "...";
                    if (!string.IsNullOrWhiteSpace(clean)) summary = clean;
                }
                return (summary, windowSb.ToString());
            }
            catch { }
        }
        return ("", "");
    }

    private static (int SourceFiles, long SizeBytes) MeasureReferenceFolder(string root)
    {
        int srcFiles = 0;
        long totalBytes = 0;
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            string dir = stack.Pop();
            try
            {
                foreach (string f in Directory.EnumerateFiles(dir))
                {
                    try
                    {
                        totalBytes += new FileInfo(f).Length;
                        if (ReferenceSourceExts.Contains(Path.GetExtension(f)))
                        {
                            srcFiles++;
                        }
                    }
                    catch { }
                }
                foreach (string sub in Directory.EnumerateDirectories(dir))
                {
                    string name = Path.GetFileName(sub);
                    if (!ReferenceSkipDirs.Contains(name))
                    {
                        stack.Push(sub);
                    }
                }
            }
            catch { }
        }
        return (srcFiles, totalBytes);
    }

    private static string? NormalizeReferenceCategory(string? raw)
        => (raw ?? "").Trim().ToLowerInvariant() switch
        {
            "decomp" or "decomps" => "decomp",
            "pc_port" or "pcport" or "pc_ports" or "port" or "ports" or "mixed" => "pc_port",
            "reference" or "other" => "reference",
            _ => null
        };

    private static string? NormalizeReferencePlatform(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (raw.Trim().Equals("multi", StringComparison.OrdinalIgnoreCase)) return "multi";
        return NormalizePlatformId(raw);
    }

    private static string DetectReferenceCategory(string root, string rawFolderName, string title, string? upstreamUrl, string readmeSummary)
    {
        bool hasPortDirs = Directory.Exists(Path.Combine(root, "pc_port"))
            || Directory.Exists(Path.Combine(root, "pcport"))
            || Directory.Exists(Path.Combine(root, "port"))
            || Directory.Exists(Path.Combine(root, "native_port"))
            || Directory.Exists(Path.Combine(root, "patches"))
            || Directory.Exists(Path.Combine(root, "third_party", "rt64"))
            || (File.Exists(Path.Combine(root, "CMakeLists.txt")) && (
                Directory.Exists(Path.Combine(root, "renderer"))
                || Directory.Exists(Path.Combine(root, "hal"))
                || Directory.Exists(Path.Combine(root, "third_party"))
                || Directory.Exists(Path.Combine(root, "port"))
                || Directory.Exists(Path.Combine(root, "pc_port"))));

        if (hasPortDirs) return "pc_port";

        string nameAndUrl = $"{rawFolderName} {title} {upstreamUrl}".ToLowerInvariant();
        if (nameAndUrl.Contains("pc-port", StringComparison.Ordinal)
            || nameAndUrl.Contains("pc_port", StringComparison.Ordinal)
            || nameAndUrl.Contains("pcport", StringComparison.Ordinal)
            || nameAndUrl.Contains("pc port", StringComparison.Ordinal)
            || nameAndUrl.Contains("-port)", StringComparison.Ordinal)
            || nameAndUrl.Contains("_port)", StringComparison.Ordinal)
            || nameAndUrl.Contains("recomp", StringComparison.Ordinal)
            || title.Trim().EndsWith(" pc", StringComparison.OrdinalIgnoreCase))
        {
            return "pc_port";
        }

        string lowerSummary = (readmeSummary ?? "").ToLowerInvariant();
        bool negatedPort = lowerSummary.Contains("not a pc port", StringComparison.Ordinal)
            || lowerSummary.Contains("not a native port", StringComparison.Ordinal);
        if (!negatedPort && (lowerSummary.Contains("native pc port", StringComparison.Ordinal)
            || lowerSummary.Contains("pc port", StringComparison.Ordinal)
            || lowerSummary.Contains("native port", StringComparison.Ordinal)))
        {
            return "pc_port";
        }

        return "decomp";
    }

    private static string DetectReferencePlatform(string root, string title, string? upstreamUrl, string readmeSummary)
    {
        string? splatPlat = TryDetectPlatformFromSplat(Directory.EnumerateFiles(root, "*.y*ml", SearchOption.TopDirectoryOnly).ToList());
        if (splatPlat is not null) return splatPlat;
        string configDir = Path.Combine(root, "config");
        if (Directory.Exists(configDir))
        {
            splatPlat = TryDetectPlatformFromSplat(Directory.EnumerateFiles(configDir, "*.y*ml", SearchOption.TopDirectoryOnly).ToList());
            if (splatPlat is not null) return splatPlat;
        }

        string combined = $"{title} {upstreamUrl} {readmeSummary}".ToLowerInvariant();
        if (Directory.Exists(Path.Combine(root, "ico2"))
            || Directory.Exists(Path.Combine(root, "sce"))
            || combined.Contains("ps2")
            || combined.Contains("playstation 2")
            || combined.Contains("kfiv")
            || combined.Contains("king's field")
            || combined.Contains("ico"))
        {
            return PlatformIds.Ps2;
        }
        if (Directory.Exists(Path.Combine(root, "src", "libultra"))
            || combined.Contains("n64")
            || combined.Contains("nintendo 64")
            || combined.Contains("libultra")
            || combined.Contains("f3dex")
            || combined.Contains("rt64")
            || combined.Contains("splat64"))
        {
            return PlatformIds.N64;
        }
        if (Directory.Exists(Path.Combine(root, "src", "psyq"))
            || combined.Contains("ps1")
            || combined.Contains("psx")
            || combined.Contains("psyq")
            || combined.Contains("playstation 1"))
        {
            return PlatformIds.Ps1;
        }
        if (combined.Contains("win32")
            || combined.Contains("d3d9")
            || combined.Contains("minhook")
            || combined.Contains("dxvk"))
        {
            return PlatformIds.Pc;
        }
        return "multi";
    }

    private static string? FormatUpstreamDisplay(string? upstreamUrl)
    {
        if (string.IsNullOrWhiteSpace(upstreamUrl)) return null;
        string s = upstreamUrl.Trim();
        if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) s = s[8..];
        else if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) s = s[7..];
        if (s.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        return s;
    }

    public GolemAiContextSnapshot BuildAiContext(
        string hubRoot,
        ToolchainManagerService toolchain,
        IReadOnlyList<ResolvedProjectRecord> projects,
        string activePlatform,
        string? activeGame,
        string activeView)
    {
        GolemWorkspaceConfig config = LoadConfig();

        var toolEntries = toolchain.Tools.Select(t =>
        {
            ToolchainScanResult scan = toolchain.InspectTool(t, hubRoot);
            return new AiToolchainEntry
            {
                Id = t.Id,
                Scope = t.Scope,
                Name = t.Name,
                Required = !t.IsOptional,
                Status = scan.Status.ToString(),
                Path = scan.ResolvedPath,
                Version = scan.VersionLabel
            };
        }).ToList();

        var projectEntries = projects.Select(p =>
        {
            MetricCard? decompCard = p.Snapshot.HeroCards.FirstOrDefault(c => c.Title.Contains("Decomp", StringComparison.OrdinalIgnoreCase));
            string decompVal = decompCard?.Value ?? p.Snapshot.PrimaryPctLabel;
            string portVal = p.Snapshot.PortReport is not null
                ? $"{p.Snapshot.PortReport.PortPercent:0.0}% ({p.Snapshot.PortReport.WiredCount}/{p.Snapshot.PortReport.TotalCount})"
                : "0.0%";

            var slotsDict = new Dictionary<string, AiSlotState>
            {
                ["retail_media"] = new() { Path = p.Slots.RetailMedia, Exists = p.SlotStatus.HasRetailMedia },
                ["recomp"] = new() { Path = p.Slots.Recomp, Exists = p.SlotStatus.HasRecomp },
                ["decomp"] = new() { Path = p.Slots.Decomp, Exists = p.SlotStatus.HasDecomp },
                ["port"] = new() { Path = p.Slots.Port, Exists = p.SlotStatus.HasPort },
                ["progress"] = new() { Path = p.Slots.Progress, Exists = p.SlotStatus.HasProgress }
            };

            string? effectivePortDir = !string.IsNullOrWhiteSpace(p.PcPortDir) ? p.PcPortDir : p.Slots.Port;
            List<PortBugReportItem> allReports = PortBugReportService.ScanAndUnpackReports(effectivePortDir, p.Title);
            List<PortBugReportItem> openReports = allReports
                .Where(r => r.Status is "open" or "pinned")
                .Take(25)
                .ToList();

            AiPcDeployState? pcDeploy = null;
            if (string.Equals(p.Platform, PlatformIds.Pc, StringComparison.OrdinalIgnoreCase))
            {
                PcDeployStatus ds = PcGameDeployService.GetDeployStatus(p.PcInstallDir, effectivePortDir);
                pcDeploy = new AiPcDeployState
                {
                    IsDeployed = ds.IsDeployed,
                    DeployedFiles = ds.DeployedFileCount,
                    BackedUpFiles = ds.BackedUpFileCount,
                    StageFiles = ds.StageFileCount,
                    StageDir = ds.StageDir
                };
            }

            return new AiProjectEntry
            {
                Title = p.Title,
                Platform = p.Platform,
                Mode = p.Mode,
                Source = p.Source,
                IsRomCopied = p.IsRomCopied,
                IsRomDisconnected = p.IsRomDisconnected,
                RomPath = p.RomFilePath,
                PcInstallDir = p.PcInstallDir,
                IntakeDir = string.Equals(p.Platform, PlatformIds.Pc, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(p.SemanticDir)
                    ? Path.Combine(p.SemanticDir, "intake")
                    : null,
                PcDeploy = pcDeploy,
                SemanticDir = p.SemanticDir,
                PcPortDir = p.PcPortDir,
                RootPath = p.RootPath,
                ManifestPath = p.ManifestPath,
                DecompPct = decompVal,
                PortPct = portVal,
                OpenBugReportCount = openReports.Count,
                BugReports = openReports.Select(r => new AiBugReportEntry
                {
                    Id = r.Id,
                    Status = r.Status,
                    Timestamp = r.Timestamp,
                    VBlank = r.VBlank,
                    NotePreview = r.NotePreview,
                    UnpackedDir = r.UnpackedDir,
                    ZipSizeBytes = r.ZipSizeBytes,
                    Files = r.Files
                }).ToList(),
                Slots = slotsDict,
                Steps = p.Snapshot.PipelineSteps.Select(s => new AiStepEntry
                {
                    Step = s.StepNumber,
                    Label = s.Label,
                    Value = s.Value,
                    Percent = s.Percent
                }).ToList()
            };
        }).ToList();

        var refEntries = ScanReferenceLibrary().Select(r => new AiReferenceLibraryEntry
        {
            Title = r.Title,
            Platform = r.Platform,
            Category = r.Category,
            Path = r.Path,
            UpstreamUrl = r.UpstreamUrl,
            SourceFiles = r.SourceFileCount,
            SizeBytes = r.SizeBytes,
            Summary = r.Summary,
            ReadOnlyVanilla = r.ReadOnlyVanilla
        }).ToList();

        return new GolemAiContextSnapshot
        {
            SchemaVersion = 1,
            GeneratedAtUtc = DateTime.UtcNow.ToString("O"),
            GolemRoot = GolemRoot,
            ToolchainRoot = toolchain.ToolchainRoot,
            RomsRoot = RomsRoot,
            SemanticRoot = SemanticRoot,
            PcPortRoot = PcPortRoot,
            ReferenceLibraryRoot = ReferenceLibraryRoot,
            VaultRoot = VaultRoot,
            ForAgentsPath = ForAgentsPath,
            HubRoot = hubRoot,
            DefaultWorkspaceRoot = config.DefaultWorkspaceRoot,
            RomSourceFolders = config.RomSourceFolders.Select(r => new AiRomSourceFolderEntry
            {
                Path = r.Path,
                Label = r.Label,
                LastScannedUtc = r.LastScannedUtc
            }).ToList(),
            WatchedRoots = config.WatchedRoots.Select(w => new AiWatchedRootEntry
            {
                Path = w.Path,
                Label = w.Label,
                Enabled = w.Enabled
            }).ToList(),
            ActiveSelection = new AiActiveSelection
            {
                Platform = activePlatform,
                Game = activeGame,
                View = activeView
            },
            Toolchain = toolEntries,
            Projects = projectEntries,
            ReferenceLibrary = refEntries,
            AgentNotes = new AiAgentNotes
            {
                SourceOrganization = DefaultSourceOrganizationNote,
                UserNotes = config.LlmNotes?.Trim() ?? ""
            }
        };
    }

    public string WriteAiContextSnapshot(
        string hubRoot,
        ToolchainManagerService toolchain,
        IReadOnlyList<ResolvedProjectRecord> projects,
        string activePlatform,
        string? activeGame,
        string activeView)
    {
        GolemAiContextSnapshot ctx = BuildAiContext(hubRoot, toolchain, projects, activePlatform, activeGame, activeView);
        Directory.CreateDirectory(GolemRoot);
        string tmp = ContextFilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(ctx, JsonOptions) + "\n");
        File.Move(tmp, ContextFilePath, overwrite: true);
        return ContextFilePath;
    }

    public string BuildAiHandoffPrompt(string hubRoot)
    {
        string exePath = Path.Combine(GolemRoot, "Golem.exe");
        string userNotes = LoadConfig().LlmNotes?.Trim() ?? "";
        string prompt = $$$"""
            # Golem Agent & Working Environment Handshake

            1. Read `{{{ForAgentsPath}}}` first — it is a lean Table of Contents linking to focused topic docs under `{{{Path.Combine(GolemRoot, "agent_docs")}}}` (load only the guide you need so you keep working memory light).
            2. Read `{{{ContextFilePath}}}` (or run `"{{{exePath}}}" --status-json`) for live paths:
               - `roms_root`: `{{{RomsRoot}}}` (`n64/`, `ps1/`, `ps2/`)
               - `semantic_root`: `{{{SemanticRoot}}}`
               - `pc_port_root`: `{{{PcPortRoot}}}`
               - `reference_library_root`: `{{{ReferenceLibraryRoot}}}` (strictly READ-ONLY vanilla upstream decomps & PC ports for AI lookup)
               - `vault_root`: `{{{VaultRoot}}}` (gitignored user-local harvest DBs — never commit or share online)
               - `toolchain[]`: exact paths and readiness of every tool
               - `projects[]`: every connected ROM/game with `rom_path`, `pc_install_dir`, `intake_dir`, `pc_deploy`, `semantic_dir`, `pc_port_dir`, `is_disconnected`, and live pipeline progress
               - `reference_library[]`: vanilla upstream reference decomps and PC ports (`read_only_vanilla: true`) you can consult for SDK/struct/renderer patterns
               - `projects[].bug_reports[]`: auto-unpacked F12 in-game bug reports (`note.txt`, `screenshot.jpg` or `.png`, `state.json`, `settings.json`, `audio_last20s.wav`) — whenever the user asks to "check the bug report", read the unpacked files directly from `unpacked_dir`
               - `agent_notes`: standing source-organization rules and any custom user instructions

            ## Rules
            - NEVER write to, rename, or delete anything inside a user's external ROMs folder (`rom_source_folders`), mutate retail ROMs in `roms/`, or modify vanilla files inside `reference_library/` / `reference_library[]`.
            - **Linked PC Games (`platform: "pc"`):** Treat `pc_install_dir` as read-only. Analyze ONLY the frozen `.exe`/`.dll` snapshot inside `semantic/<Game>/intake/`, keep all clean C/C++ decomp & mod code strictly isolated inside `semantic/<Game>/` and `pc port/<Game>/`, and build outputs into `pc port/<Game>/out/` (or `deploy/`). Never manually edit `pc_install_dir` — Golem handles **Deploy to Game**, **Restore Vanilla**, and **Export Clean Release (.zip)** deterministically.
            - NEVER commit, publish, or copy copyrighted files from `vault/` into clean-room repos or exports.
            - Do all lifting, recompilation, C99 authoring, and progress updates inside `semantic/<RomName>/`.
            - Pre-sort lifted C99 into human-readable subsystem folders/files under `src/game/<subsystem>/<topic>.c` (e.g. `boot/`, `render/`, `field/`, `combat/`, `menu/`, `audio/`). NEVER create address-band or wave-numbered files (`*_band_XX_wY.c`) or wave-prefixed symbols (`*_w10_*`).
            - Put shared structs in `include/types/` instead of duplicating per file, start each `.c` file with a 1–2 line plain-English comment, and never leave foreign template folders (`include/kf4/`, `kf4_*`) or splat shims in clean exports.
            - Finish Clean C (Stage 3), Oracle Verify (Stage 4), and Decomp Ready (Stage 5: zero hex globals `g*_80xxxxxx`, zero `func_80xxxxxx` calls/comments, zero raw `*S32ToPtr`/`*ByteAdd` helpers, modular `<1800`-line files per topic, and sanitized GitHub export) before starting a native PC port in `pc port/<RomName>/` — full decompilation produces noticeably better port performance and cleaner integration.
            """;

        if (!string.IsNullOrEmpty(userNotes))
        {
            prompt += $"\n## User Notes for LLM\n{userNotes}\n";
        }
        return prompt;
    }

    public static void RunSelfTest()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"golem_ws_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            string golemDir = Path.Combine(tempRoot, "golem_app");
            string workspaceDir = Path.Combine(tempRoot, "MyWorkspace");
            Directory.CreateDirectory(golemDir);
            Directory.CreateDirectory(workspaceDir);

            var ws = new WorkspaceRegistryService(golemDir);
            var tc = new ToolchainManagerService(golemDir);
            var providers = PlatformRegistry.CreateDefaultProviders();

            PortBugReportService.RunSelfTest();

            // 1. Auto-detect custom N64 layout (no manifest yet)
            string customN64 = Path.Combine(tempRoot, "CustomN64Game");
            Directory.CreateDirectory(Path.Combine(customN64, "recomp", "src"));
            Directory.CreateDirectory(Path.Combine(customN64, "decomp", "docs", "progress"));
            File.WriteAllBytes(Path.Combine(customN64, "game.z64"), [0x80, 0x37, 0x12, 0x40]);
            File.WriteAllText(Path.Combine(customN64, "recomp", "src", "main.c"), "int main(void) { return 0; }\n");

            FolderInspectionResult n64Insp = InspectFolder(customN64);
            if (n64Insp.DetectedPlatform != PlatformIds.N64
                || !n64Insp.SlotStatus.HasRetailMedia
                || !n64Insp.SlotStatus.HasRecomp
                || !n64Insp.SlotStatus.HasDecomp)
            {
                throw new InvalidOperationException("InspectFolder failed to detect custom N64 slots.");
            }

            // 2. Connect with WriteLocalManifest = false (must NOT touch user folder)
            ws.ConnectProject(new ConnectedProjectEntry
            {
                Title = "Custom N64",
                Platform = PlatformIds.N64,
                RootPath = customN64,
                Mode = "semantic",
                WriteLocalManifest = false,
                Slots = n64Insp.DetectedSlots
            });
            if (File.Exists(Path.Combine(customN64, ManifestFileName)))
            {
                throw new InvalidOperationException("WriteLocalManifest=false unexpectedly wrote golem.project.json.");
            }

            // 3. Connect a PS2 project WITH WriteLocalManifest = true
            string customPs2 = Path.Combine(tempRoot, "CustomPs2Game");
            Directory.CreateDirectory(Path.Combine(customPs2, "port", "overlay"));
            File.WriteAllText(Path.Combine(customPs2, "port", "overlay", "overlay.cpp"), "// Sharpen\n");
            FolderInspectionResult ps2Insp = InspectFolder(customPs2);
            if (ps2Insp.DetectedPlatform != PlatformIds.Ps2)
            {
                throw new InvalidOperationException($"Expected PS2 detection, got {ps2Insp.DetectedPlatform}.");
            }
            ws.ConnectProject(new ConnectedProjectEntry
            {
                Title = "Custom PS2",
                Platform = PlatformIds.Ps2,
                RootPath = customPs2,
                Mode = "semantic",
                WriteLocalManifest = true,
                Slots = ps2Insp.DetectedSlots
            });
            if (!File.Exists(Path.Combine(customPs2, ManifestFileName)))
            {
                throw new InvalidOperationException("WriteLocalManifest=true did not write golem.project.json.");
            }

            // 4. Scaffold new PS1 project + add watched root with a flat PC project
            ConnectedProjectEntry scaffolded = ws.ScaffoldNewProject("Fresh PS1 Test", PlatformIds.Ps1, workspaceDir);
            if (!Directory.Exists(Path.Combine(scaffolded.RootPath, "blackbox"))
                || !File.Exists(Path.Combine(scaffolded.RootPath, ManifestFileName)))
            {
                throw new InvalidOperationException("ScaffoldNewProject did not create expected PS1 directories & manifest.");
            }

            string watchedPc = Path.Combine(workspaceDir, "PC Games", "FlatPcProj");
            Directory.CreateDirectory(Path.Combine(watchedPc, "decompiled", "ghidra_dump", "macro"));
            File.WriteAllText(Path.Combine(watchedPc, "decompiled", "ghidra_dump", "macro", "observer_telemetry.json"),
                "{\"binary_name\":\"flat.exe\",\"total_binary_functions\":10,\"engine_functions\":5,\"verified_functions\":2}");
            ws.AddWatchedRoot(workspaceDir, "MyWorkspace");

            // 5. Resolve all without duplicates + write AI context
            var (byPlat, allRecords) = ws.ResolveAllProjects(tempRoot, providers);
            if (allRecords.Count != 4
                || allRecords.Select(r => NormalizePathKey(r.RootPath)).Distinct(StringComparer.OrdinalIgnoreCase).Count() != 4)
            {
                throw new InvalidOperationException($"Expected 4 unique resolved projects, got {allRecords.Count}.");
            }

            string ctxPath = ws.WriteAiContextSnapshot(tempRoot, tc, allRecords, PlatformIds.Ps2, "Custom PS2", "workspace");
            if (!File.Exists(ctxPath))
            {
                throw new InvalidOperationException("WriteAiContextSnapshot did not create golem_context.json.");
            }
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(ctxPath));
            if (!doc.RootElement.TryGetProperty("projects", out JsonElement projEl) || projEl.GetArrayLength() != 4
                || !doc.RootElement.TryGetProperty("toolchain", out JsonElement tcEl) || tcEl.GetArrayLength() == 0)
            {
                throw new InvalidOperationException("golem_context.json missing expected projects or toolchain arrays.");
            }

            // 6. ROM-first scan, non-ROM filtering, copy, link-in-place, disconnect & reconnect
            string golemRomEnv = Path.Combine(tempRoot, "golem_rom_env");
            string romSrcDir = Path.Combine(tempRoot, "UserRoms");
            string romMovedDir = Path.Combine(tempRoot, "UserRomsMoved");
            Directory.CreateDirectory(golemRomEnv);
            Directory.CreateDirectory(romSrcDir);
            Directory.CreateDirectory(romMovedDir);

            // Create valid ROMs + non-ROM noise
            string n64Rom = Path.Combine(romSrcDir, "TestGame64 (U).z64");
            string ps2Iso = Path.Combine(romSrcDir, "TestPs2.iso");
            string ps1Cue = Path.Combine(romSrcDir, "TestPs1.cue");
            string ps1Bin = Path.Combine(romSrcDir, "TestPs1 (Track 1).bin");
            File.WriteAllBytes(n64Rom, new byte[4096]);
            File.WriteAllBytes(ps2Iso, new byte[4096]);
            File.WriteAllBytes(ps1Bin, new byte[4096]);
            File.WriteAllText(ps1Cue, "FILE \"TestPs1 (Track 1).bin\" BINARY\n  TRACK 01 MODE2/2352\n    INDEX 01 00:00:00\n");

            // Noise files that MUST be ignored
            File.WriteAllText(Path.Combine(romSrcDir, "readme.txt"), "ignore");
            File.WriteAllBytes(Path.Combine(romSrcDir, "cover.png"), [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(romSrcDir, "save.sav"), [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(romSrcDir, "archive.zip"), [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(romSrcDir, "tiny_bios.bin"), new byte[256]);
            int beforeExtFiles = Directory.GetFiles(romSrcDir).Length;

            var romWs = new WorkspaceRegistryService(golemRomEnv);
            RomFolderScanResult scan = ScanRomsFolder(romSrcDir);
            if (scan.Candidates.Count != 3 || scan.IgnoredNonRomCount < 5)
            {
                throw new InvalidOperationException($"Expected 3 ROM candidates and >=5 ignored files, got {scan.Candidates.Count} / {scan.IgnoredNonRomCount}.");
            }

            // Copy first ROM (N64) into Golem/roms/n64
            DiscoveredRomCandidate n64Cand = scan.Candidates.First(c => c.DetectedPlatform == PlatformIds.N64);
            romWs.CopyRomsIntoGolemAsync(romSrcDir, [n64Cand], null, CancellationToken.None).GetAwaiter().GetResult();
            string copiedN64Path = Path.Combine(romWs.GetRomsConsoleDir(PlatformIds.N64), Path.GetFileName(n64Rom));
            if (!File.Exists(copiedN64Path)
                || !Directory.Exists(Path.Combine(romWs.SemanticRoot, n64Cand.RomName, "decomp", "src", "libultra"))
                || !Directory.Exists(Path.Combine(romWs.PcPortRoot, n64Cand.RomName, "cmake")))
            {
                throw new InvalidOperationException("CopyRomsIntoGolemAsync did not create console-split roms/n64 + semantic/pc port layout.");
            }

            // Link PS2 ISO in place, then move it to simulate disconnect -> reconnect
            DiscoveredRomCandidate ps2Cand = scan.Candidates.First(c => c.FileName == "TestPs2.iso");
            romWs.LinkRomsInPlace(romSrcDir, [ps2Cand]);
            if (Directory.GetFiles(romSrcDir).Length != beforeExtFiles)
            {
                throw new InvalidOperationException("External ROMs folder file count changed unexpectedly.");
            }

            var (_, beforeMoveRecs) = romWs.ResolveAllProjects(golemRomEnv, providers);
            if (beforeMoveRecs.Any(r => r.IsRomDisconnected))
            {
                throw new InvalidOperationException("Linked/copied ROMs should not be disconnected before moving.");
            }

            string movedIsoPath = Path.Combine(romMovedDir, "TestPs2.iso");
            File.Move(ps2Iso, movedIsoPath);
            var (_, afterMoveRecs) = romWs.ResolveAllProjects(golemRomEnv, providers);
            ResolvedProjectRecord? ps2Rec = afterMoveRecs.FirstOrDefault(r => r.Title == "TestPs2");
            if (ps2Rec is null || !ps2Rec.IsRomDisconnected)
            {
                throw new InvalidOperationException("Moved linked ROM was not detected as disconnected.");
            }

            int reconnected = romWs.ReconnectRomsFromFolder(romMovedDir);
            var (_, afterReconnectRecs) = romWs.ResolveAllProjects(golemRomEnv, providers);
            if (reconnected != 1 || afterReconnectRecs.Any(r => r.IsRomDisconnected))
            {
                throw new InvalidOperationException("ReconnectRomsFromFolder failed to restore disconnected ROM.");
            }

            // 7. Reference Library discovery (local vanilla decomp + externally linked PC port)
            string localRef = Path.Combine(ws.ReferenceLibraryRoot, "SampleVanillaDecomp");
            Directory.CreateDirectory(Path.Combine(localRef, ".git"));
            Directory.CreateDirectory(Path.Combine(localRef, "src"));
            File.WriteAllText(Path.Combine(localRef, "symbol_addrs.txt"), "main = 0x80000400;\n");
            File.WriteAllText(Path.Combine(localRef, "src", "main.c"), "int main(void) { return 0; }\n");
            File.WriteAllText(Path.Combine(localRef, ".git", "config"), "[remote \"origin\"]\n\turl = https://github.com/example/sample-n64-decomp.git\n");

            string extPortRef = Path.Combine(tempRoot, "ExternalPortRef");
            Directory.CreateDirectory(Path.Combine(extPortRef, "port"));
            File.WriteAllText(Path.Combine(extPortRef, "CMakeLists.txt"), "project(sample_port)\n");
            File.WriteAllText(Path.Combine(extPortRef, "port", "main.cpp"), "int main() { return 0; }\n");
            ws.AddReferenceFolder(extPortRef, "Sample PC Port");

            List<ReferenceLibraryEntry> refList = ws.ScanReferenceLibrary();
            ReferenceLibraryEntry? localHit = refList.FirstOrDefault(r => r.Title == "SampleVanillaDecomp");
            ReferenceLibraryEntry? extHit = refList.FirstOrDefault(r => r.Title == "Sample PC Port");
            if (localHit is null
                || !localHit.ReadOnlyVanilla
                || localHit.Category != "decomp"
                || !string.Equals(localHit.UpstreamUrl, "https://github.com/example/sample-n64-decomp.git", StringComparison.Ordinal)
                || extHit is null
                || !extHit.IsLinkedExternal
                || extHit.Category != "pc_port")
            {
                throw new InvalidOperationException("ScanReferenceLibrary failed to discover expected local/linked reference entries.");
            }
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private static List<string> ParseCueCompanionFiles(string cuePath, string dir)
    {
        var list = new List<string>();
        try
        {
            foreach (string line in File.ReadLines(cuePath))
            {
                Match m = CueFileDirectiveRegex.Match(line);
                if (!m.Success) continue;
                string rel = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                if (string.IsNullOrWhiteSpace(rel)) continue;
                string cand = Path.Combine(dir, Path.GetFileName(rel));
                if (File.Exists(cand) && !list.Contains(cand, StringComparer.OrdinalIgnoreCase))
                {
                    list.Add(Path.GetFullPath(cand));
                }
            }
        }
        catch { }
        return list;
    }

    private static string DetectRomPlatform(string fullPath, string relPath, long sizeBytes)
    {
        string ext = Path.GetExtension(fullPath).ToLowerInvariant();
        if (ext is ".z64" or ".v64" or ".n64") return PlatformIds.N64;

        string upperRel = relPath.ToUpperInvariant();
        if (upperRel.Contains("PS1") || upperRel.Contains("PSX") || upperRel.Contains("PLAYSTATION 1")) return PlatformIds.Ps1;
        if (upperRel.Contains("PS2") || upperRel.Contains("PLAYSTATION 2")) return PlatformIds.Ps2;
        if (upperRel.Contains("N64") || upperRel.Contains("NINTENDO 64") || upperRel.Contains("NINTEDO 64")) return PlatformIds.N64;

        if (ext == ".cue")
        {
            return sizeBytes > 750L * 1024L * 1024L ? PlatformIds.Ps2 : PlatformIds.Ps1;
        }

        if (ext == ".iso")
        {
            try
            {
                using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                int toRead = (int)Math.Min(512 * 1024, fs.Length);
                if (toRead > 0)
                {
                    byte[] buf = new byte[toRead];
                    int read = fs.Read(buf, 0, toRead);
                    string ascii = Encoding.ASCII.GetString(buf, 0, read);
                    if (ascii.Contains("BOOT2", StringComparison.OrdinalIgnoreCase)) return PlatformIds.Ps2;
                    if (ascii.Contains("PLAYSTATION", StringComparison.OrdinalIgnoreCase) && sizeBytes <= 730L * 1024L * 1024L)
                    {
                        return PlatformIds.Ps1;
                    }
                }
            }
            catch { }
        }

        return PlatformIds.Ps2;
    }

    private static string ResolveUniqueRomStem(GolemWorkspaceConfig cfg, DiscoveredRomCandidate cand)
    {
        string baseStem = string.IsNullOrWhiteSpace(cand.RomName)
            ? Path.GetFileNameWithoutExtension(cand.FileName)
            : cand.RomName;
        string candNorm = NormalizePathKey(cand.FullPath);

        bool conflict = cfg.ConnectedRoms.Any(r =>
            string.Equals(r.RomName, baseStem, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(NormalizePathKey(r.OriginalSourcePath), candNorm, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(NormalizePathKey(r.RomFilePath), candNorm, StringComparison.OrdinalIgnoreCase));

        if (!conflict) return baseStem;

        string extTag = Path.GetExtension(cand.FileName).TrimStart('.').ToLowerInvariant();
        string disambiguated = string.IsNullOrWhiteSpace(extTag) ? $"{baseStem} (2)" : $"{baseStem} ({extTag})";
        int n = 2;
        while (cfg.ConnectedRoms.Any(r => string.Equals(r.RomName, disambiguated, StringComparison.OrdinalIgnoreCase)))
        {
            disambiguated = $"{baseStem} ({extTag}-{n++})";
        }
        return disambiguated;
    }

    private static async Task CopySingleFileAtomicAsync(
        string srcPath,
        string dstPath,
        Action<long> onBytesCopied,
        CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dstPath)!);
        string tmpPath = dstPath + ".golem_tmp";
        long copiedForFile = 0;
        byte[] buffer = new byte[1024 * 1024];

        try
        {
            await using (var src = new FileStream(srcPath, FileMode.Open, FileAccess.Read, FileShare.Read, buffer.Length, useAsync: true))
            await using (var dst = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, buffer.Length, useAsync: true))
            {
                int read;
                while ((read = await src.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    copiedForFile += read;
                    onBytesCopied(copiedForFile);
                }
            }
            File.Move(tmpPath, dstPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            throw;
        }
    }

    private static bool DirectoryHasAnyFile(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return false;
        try { return Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Any(); }
        catch { return false; }
    }

    private static long SafeFileLength(string path)
    {
        try { return new FileInfo(path).Length; }
        catch { return 0L; }
    }

    private static void ScanConventionSubfoldersInWatchedRoot(
        string watchedRoot,
        Action<string, string, string, string, string, bool, ProjectSlotMap, string?> addResolved,
        HashSet<string> seenDirs)
    {
        var candidates = new (string PlatformId, string[] Subfolders)[]
        {
            (PlatformIds.N64, ["Nintendo 64", "Nintedo 64", "N64"]),
            (PlatformIds.Ps2, ["PlayStation 2", "PS2"]),
            (PlatformIds.Ps1, ["PlayStation 1", "PS1"]),
            (PlatformIds.Pc, ["PC Games", "PC"])
        };

        foreach ((string platId, string[] names) in candidates)
        {
            foreach (string folderName in names)
            {
                string platDir = Path.Combine(watchedRoot, folderName);
                if (!Directory.Exists(platDir)) continue;

                var gameParents = new List<string>();
                if (platId == PlatformIds.Pc && Directory.Exists(Path.Combine(platDir, "training_data", "games")))
                {
                    gameParents.Add(Path.Combine(platDir, "training_data", "games"));
                }
                if (Directory.Exists(Path.Combine(platDir, "games")))
                {
                    gameParents.Add(Path.Combine(platDir, "games"));
                }
                gameParents.Add(platDir);

                foreach (string parent in gameParents)
                {
                    try
                    {
                        foreach (string dir in Directory.GetDirectories(parent).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
                        {
                            string name = Path.GetFileName(dir);
                            if (name is "docs" or "utilities" or "iso" or "games" or "training_data" or "pipeline" or "codex")
                            {
                                continue;
                            }
                            if (seenDirs.Contains(NormalizePathKey(dir))) continue;

                            FolderInspectionResult insp = InspectFolder(dir);
                            string effectivePlat = insp.ExistingManifestPath is not null ? insp.DetectedPlatform : platId;
                            addResolved(
                                insp.SuggestedTitle,
                                effectivePlat,
                                dir,
                                insp.SuggestedMode,
                                insp.ExistingManifestPath is not null ? "Manifest" : "Watched",
                                insp.ExistingManifestPath is not null,
                                insp.DetectedSlots,
                                insp.ExistingManifestPath);
                        }
                    }
                    catch { }
                }
            }
        }
    }

    private static IEnumerable<string> FindManifestDirs(string root, int maxDepth)
    {
        var results = new List<string>();
        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((root, 0));

        while (queue.Count > 0)
        {
            (string dir, int depth) = queue.Dequeue();
            if (FindManifestPath(dir) is not null)
            {
                results.Add(dir);
                continue;
            }
            if (depth >= maxDepth) continue;

            try
            {
                foreach (string sub in Directory.GetDirectories(dir))
                {
                    string name = Path.GetFileName(sub);
                    if (SkipScanDirs.Contains(name) || name.StartsWith(".", StringComparison.Ordinal)) continue;
                    queue.Enqueue((sub, depth + 1));
                }
            }
            catch { }
        }

        return results;
    }

    private static SlotStatusSummary EvaluateSlotStatus(string rootPath, ProjectSlotMap slots, string? manifestPath)
    {
        bool ExistsPath(string? p)
        {
            string? resolved = ResolveSlotPath(rootPath, p);
            if (string.IsNullOrWhiteSpace(resolved)) return false;
            if (File.Exists(resolved)) return true;
            if (Directory.Exists(resolved))
            {
                try { return Directory.EnumerateFileSystemEntries(resolved).Any(); }
                catch { return true; }
            }
            return false;
        }

        return new SlotStatusSummary
        {
            HasRetailMedia = ExistsPath(slots.RetailMedia),
            HasRecomp = ExistsPath(slots.Recomp),
            HasDecomp = ExistsPath(slots.Decomp),
            HasPort = ExistsPath(slots.Port),
            HasProgress = ExistsPath(slots.Progress),
            HasManifest = !string.IsNullOrWhiteSpace(manifestPath) && File.Exists(manifestPath)
        };
    }

    private static string? FindDecompSlot(string root, List<string> dirs)
    {
        string[] direct = ["decomp", "decompiled"];
        foreach (string name in direct)
        {
            string cand = Path.Combine(root, name);
            if (Directory.Exists(cand)) return cand;
        }

        string? suffixed = dirs.FirstOrDefault(d =>
            Path.GetFileName(d).EndsWith("-decomp", StringComparison.OrdinalIgnoreCase)
            || Path.GetFileName(d).EndsWith("_decomp", StringComparison.OrdinalIgnoreCase));
        if (suffixed is not null) return suffixed;

        if (Directory.Exists(Path.Combine(root, "src"))
            && (Directory.Exists(Path.Combine(root, "docs", "progress"))
                || File.Exists(Path.Combine(root, "splat.yaml"))
                || File.Exists(Path.Combine(root, "symbol_addrs.txt"))))
        {
            return root;
        }
        return null;
    }

    private static string? FindPortSlot(string root, List<string> dirs)
    {
        string[] direct = ["native_port", "port", "rt64"];
        foreach (string name in direct)
        {
            string cand = Path.Combine(root, name);
            if (Directory.Exists(cand)) return cand;
        }

        string? suffixed = dirs.FirstOrDefault(d =>
            Path.GetFileName(d).EndsWith("-port", StringComparison.OrdinalIgnoreCase)
            || Path.GetFileName(d).EndsWith("_port", StringComparison.OrdinalIgnoreCase));
        if (suffixed is not null) return suffixed;

        if (File.Exists(Path.Combine(root, "CMakeLists.txt"))
            && Directory.Exists(Path.Combine(root, "recomp", "rt64")))
        {
            return Path.Combine(root, "recomp", "rt64");
        }
        return null;
    }

    private static string? FindMediaSlot(string root, List<string> files)
    {
        string? romFile = files.FirstOrDefault(f => N64RomExts.Contains(Path.GetExtension(f)));
        if (romFile is not null) return romFile;

        string? discFile = files.FirstOrDefault(f => DiscExts.Contains(Path.GetExtension(f)));
        if (discFile is not null) return discFile;

        string[] mediaDirs = ["blackbox", Path.Combine("recomp", "disc"), "iso", "rom"];
        foreach (string rel in mediaDirs)
        {
            string cand = Path.Combine(root, rel);
            if (Directory.Exists(cand)) return cand;
        }

        string? exeFile = Directory.EnumerateFiles(root).FirstOrDefault(f =>
            Path.GetExtension(f).Equals(".exe", StringComparison.OrdinalIgnoreCase));
        return exeFile;
    }

    private static string? FindProgressSlot(string root, string? decompSlot)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(decompSlot))
        {
            candidates.Add(Path.Combine(decompSlot, "docs", "progress", "summary.json"));
            candidates.Add(Path.Combine(decompSlot, "docs", "pal", "progress.json"));
            candidates.Add(Path.Combine(decompSlot, "ghidra_dump", "macro", "observer_telemetry.json"));
            candidates.Add(Path.Combine(decompSlot, "rosetta_pe_telemetry.json"));
            candidates.Add(Path.Combine(decompSlot, "readability_and_tu_report.json"));
        }
        candidates.Add(Path.Combine(root, "docs", "progress", "summary.json"));
        candidates.Add(Path.Combine(root, "docs", "pal", "progress.json"));
        candidates.Add(Path.Combine(root, "decompiled", "ghidra_dump", "macro", "observer_telemetry.json"));
        candidates.Add(Path.Combine(root, "decompiled", "rosetta_pe_telemetry.json"));
        candidates.Add(Path.Combine(root, "decompiled", "readability_and_tu_report.json"));

        return candidates.FirstOrDefault(File.Exists);
    }

    private static string? FindFirstExistingDir(params string[] paths)
        => paths.FirstOrDefault(Directory.Exists);

    private static List<string> EnumerateBoundedFiles(string root, int maxDepth)
    {
        var results = new List<string>();
        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((root, 0));

        while (queue.Count > 0)
        {
            (string dir, int depth) = queue.Dequeue();
            try
            {
                results.AddRange(Directory.GetFiles(dir));
                if (depth >= maxDepth) continue;
                foreach (string sub in Directory.GetDirectories(dir))
                {
                    string name = Path.GetFileName(sub);
                    if (SkipScanDirs.Contains(name)) continue;
                    queue.Enqueue((sub, depth + 1));
                }
            }
            catch { }
        }
        return results;
    }

    private static List<string> EnumerateBoundedDirs(string root, int maxDepth)
    {
        var results = new List<string>();
        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((root, 0));

        while (queue.Count > 0)
        {
            (string dir, int depth) = queue.Dequeue();
            if (depth >= maxDepth) continue;
            try
            {
                foreach (string sub in Directory.GetDirectories(dir))
                {
                    string name = Path.GetFileName(sub);
                    if (SkipScanDirs.Contains(name)) continue;
                    results.Add(sub);
                    queue.Enqueue((sub, depth + 1));
                }
            }
            catch { }
        }
        return results;
    }

    private static string? TryDetectPlatformFromSplat(List<string> files)
    {
        foreach (string f in files)
        {
            string name = Path.GetFileName(f);
            if (!name.Contains("splat", StringComparison.OrdinalIgnoreCase)
                || (!name.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase)
                    && !name.EndsWith(".yml", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }
            try
            {
                string txt = File.ReadAllText(f);
                if (txt.Contains("platform: n64", StringComparison.OrdinalIgnoreCase)) return PlatformIds.N64;
                if (txt.Contains("platform: ps2", StringComparison.OrdinalIgnoreCase)) return PlatformIds.Ps2;
                if (txt.Contains("platform: ps1", StringComparison.OrdinalIgnoreCase)
                    || txt.Contains("platform: psx", StringComparison.OrdinalIgnoreCase)) return PlatformIds.Ps1;
            }
            catch { }
        }
        return null;
    }

    private static string? TryDetectPlatformFromAncestors(string fullRoot)
    {
        var dir = Directory.GetParent(fullRoot);
        for (int i = 0; i < 4 && dir is not null; i++, dir = dir.Parent)
        {
            string n = dir.Name;
            if (n.Equals("Nintendo 64", StringComparison.OrdinalIgnoreCase)
                || n.Equals("Nintedo 64", StringComparison.OrdinalIgnoreCase)
                || n.Equals("N64", StringComparison.OrdinalIgnoreCase)) return PlatformIds.N64;
            if (n.Equals("PlayStation 2", StringComparison.OrdinalIgnoreCase)
                || n.Equals("PS2", StringComparison.OrdinalIgnoreCase)) return PlatformIds.Ps2;
            if (n.Equals("PlayStation 1", StringComparison.OrdinalIgnoreCase)
                || n.Equals("PS1", StringComparison.OrdinalIgnoreCase)
                || n.Equals("PSX", StringComparison.OrdinalIgnoreCase)) return PlatformIds.Ps1;
            if (n.Equals("PC Games", StringComparison.OrdinalIgnoreCase)
                || n.Equals("PC", StringComparison.OrdinalIgnoreCase)) return PlatformIds.Pc;
        }
        return null;
    }

    private static bool IsPlatformFolderName(string name)
        => name.Equals("Nintendo 64", StringComparison.OrdinalIgnoreCase)
           || name.Equals("Nintedo 64", StringComparison.OrdinalIgnoreCase)
           || name.Equals("N64", StringComparison.OrdinalIgnoreCase)
           || name.Equals("PlayStation 2", StringComparison.OrdinalIgnoreCase)
           || name.Equals("PS2", StringComparison.OrdinalIgnoreCase)
           || name.Equals("PlayStation 1", StringComparison.OrdinalIgnoreCase)
           || name.Equals("PS1", StringComparison.OrdinalIgnoreCase)
           || name.Equals("PC Games", StringComparison.OrdinalIgnoreCase)
           || name.Equals("PC", StringComparison.OrdinalIgnoreCase);

    public static string? NormalizePlatformId(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string t = raw.Trim().ToLowerInvariant();
        if (t is "n64" or "nintendo 64" or "nintedo 64" or "vr4300") return PlatformIds.N64;
        if (t is "ps2" or "playstation 2" or "ee" or "r5900") return PlatformIds.Ps2;
        if (t is "pc" or "win32" or "x86" or "pc games") return PlatformIds.Pc;
        if (t is "ps1" or "psx" or "playstation 1" or "r3000a") return PlatformIds.Ps1;
        return null;
    }

    public static string DefaultModeForPlatform(string platformId)
        => string.Equals(platformId, PlatformIds.Pc, StringComparison.OrdinalIgnoreCase) ? "mod" : "semantic";

    public static string NormalizePathKey(string path)
        => Path.GetFullPath(path.Trim()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static string BuildProjectId(string platformId, string pathOrTitle)
    {
        string raw = $"{platformId}_{Path.GetFileName(pathOrTitle.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))}";
        var chars = raw.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray();
        return new string(chars).Trim('_');
    }

    private static string SanitizeFolderName(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(c, '_');
        }
        return name.Trim();
    }
}
