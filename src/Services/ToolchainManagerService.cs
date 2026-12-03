using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using DecompObserver.Models;

namespace DecompObserver.Services;

public sealed class ToolchainManagerService
{
    public const string ManifestFileName = "golem_tool_manifest.json";
    public const string LatestCacheFileName = "latest_versions.json";
    public const string ExternalLinksFileName = "golem_toolchain_links.json";

    private static readonly Regex GitShortShaInParenRegex = new(@"\(([0-9a-fA-F]{7,40})\)", RegexOptions.Compiled);
    private static readonly Regex BareGitShaRegex = new(@"^[0-9a-fA-F]{7,40}$", RegexOptions.Compiled);

    public bool HasCachedUpdateAvailable(ToolchainToolDef tool, ToolchainScanResult scan)
    {
        if (scan.Status != ToolchainStatus.Installed) return false;
        ToolchainLatestInfo? cached = TryGetCachedLatestInfo(tool.Id);
        if (cached is null || string.IsNullOrWhiteSpace(cached.LatestVersion)) return false;
        return !IsVersionUpToDate(scan.VersionLabel, cached.LatestVersion);
    }

    public static bool IsVersionUpToDate(string? installedVersion, string? latestVersion)
    {
        string inst = (installedVersion ?? "").Trim();
        string lat = (latestVersion ?? "").Trim();
        if (string.IsNullOrEmpty(inst) || string.IsNullOrEmpty(lat)) return false;
        if (string.Equals(inst, lat, StringComparison.OrdinalIgnoreCase)) return true;

        string? instSha = ExtractCommitHash(inst);
        string? latSha = ExtractCommitHash(lat);
        if (instSha is not null && latSha is not null)
        {
            return instSha.StartsWith(latSha, StringComparison.OrdinalIgnoreCase)
                || latSha.StartsWith(instSha, StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    private static string? ExtractCommitHash(string versionText)
    {
        Match m = GitShortShaInParenRegex.Match(versionText);
        if (m.Success) return m.Groups[1].Value;
        return BareGitShaRegex.IsMatch(versionText) ? versionText : null;
    }

    private static string? TryReadGitShortCommit(string repoDir)
    {
        try
        {
            string gitPath = Path.Combine(repoDir, ".git");
            string? gitDir = null;
            if (Directory.Exists(gitPath))
            {
                gitDir = gitPath;
            }
            else if (File.Exists(gitPath))
            {
                string line = File.ReadLines(gitPath).FirstOrDefault()?.Trim() ?? "";
                if (line.StartsWith("gitdir:", StringComparison.OrdinalIgnoreCase))
                {
                    string raw = line["gitdir:".Length..].Trim();
                    gitDir = Path.IsPathRooted(raw) ? raw : Path.GetFullPath(Path.Combine(repoDir, raw));
                }
            }
            if (string.IsNullOrEmpty(gitDir)) return null;

            string headPath = Path.Combine(gitDir, "HEAD");
            if (!File.Exists(headPath)) return null;
            string head = File.ReadAllText(headPath).Trim();
            string sha = "";
            if (head.StartsWith("ref:", StringComparison.OrdinalIgnoreCase))
            {
                string refRel = head["ref:".Length..].Trim().Replace('/', Path.DirectorySeparatorChar);
                string refFile = Path.Combine(gitDir, refRel);
                if (File.Exists(refFile))
                {
                    sha = File.ReadAllText(refFile).Trim();
                }
                else
                {
                    string packedRefs = Path.Combine(gitDir, "packed-refs");
                    string refUnix = head["ref:".Length..].Trim();
                    if (File.Exists(packedRefs))
                    {
                        foreach (string ln in File.ReadLines(packedRefs))
                        {
                            if (ln.StartsWith("#") || ln.StartsWith("^")) continue;
                            string[] parts = ln.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                            if (parts.Length >= 2 && string.Equals(parts[1], refUnix, StringComparison.Ordinal))
                            {
                                sha = parts[0].Trim();
                                break;
                            }
                        }
                    }
                }
            }
            else
            {
                sha = head;
            }

            if (sha.Length >= 7 && BareGitShaRegex.IsMatch(sha))
            {
                return sha[..7].ToLowerInvariant();
            }
        }
        catch { }
        return null;
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly HttpClient Http = CreateHttpClient();

    public string GolemRoot { get; }
    public string ToolchainRoot => Path.Combine(GolemRoot, "toolchain");

    public IReadOnlyList<ToolchainScopeInfo> Scopes { get; } =
    [
        new("shared", "Baseline", "#F59E0B", "Required for every platform — LLVM-MinGW, CMake, Ninja, Ghidra, OpenJDK, uv/Python RE, and m2c."),
        new("pc", "PC", "#22C55E", "Win32 hooking, DirectX-to-Vulkan translation, SDL2 dev libraries, and archive unpacking."),
        new("n64", "N64", "#EF4444", "Nintendo 64 ROM splitters, static recompiler oracle, and RDP/RSP renderer."),
        new("ps1", "PS1", "#A855F7", "PlayStation 1 disc extractors, PsyCross native HAL, and intake codex."),
        new("ps2", "PS2", "#3B82F6", "PlayStation 2 static recompiler, CHD utilities, and macro/peripherals pipeline.")
    ];

    public IReadOnlyList<ToolchainToolDef> Tools { get; } = BuildCatalog();

    public ToolchainManagerService(string? golemRootOverride = null)
    {
        GolemRoot = string.IsNullOrWhiteSpace(golemRootOverride)
            ? ResolveGolemRoot()
            : Path.GetFullPath(golemRootOverride);
    }

    public static string ResolveGolemRoot()
    {
        string baseDir = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        if (string.IsNullOrEmpty(baseDir))
        {
            baseDir = Directory.GetCurrentDirectory();
        }

        var dir = new DirectoryInfo(baseDir);
        for (int i = 0; i < 10 && dir is not null; i++)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "Golem.csproj")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }

        return baseDir;
    }

    public string GetScopeDir(string scopeId) => Path.Combine(ToolchainRoot, scopeId);

    public string GetToolInstallDir(ToolchainToolDef tool) => Path.Combine(ToolchainRoot, tool.Scope, tool.Id);

    public IReadOnlyList<ToolchainToolDef> GetToolsForScope(string scopeId)
        => Tools.Where(t => string.Equals(t.Scope, scopeId, StringComparison.OrdinalIgnoreCase)).ToList();

    public (int ReadyCount, int TotalCount) GetScopeCounts(string scopeId, string hubRoot)
    {
        IReadOnlyList<ToolchainToolDef> scoped = GetToolsForScope(scopeId);
        int ready = scoped.Count(t => InspectTool(t, hubRoot).Status != ToolchainStatus.NotInstalled);
        return (ready, scoped.Count);
    }

    public (string TargetScope, IReadOnlyList<ToolchainToolDef> MissingRequired) GetMissingRequiredForPlatform(
        string? platformFilter,
        string hubRoot)
    {
        var missing = new List<ToolchainToolDef>();
        if (!string.IsNullOrWhiteSpace(platformFilter))
        {
            string norm = platformFilter.Trim().ToLowerInvariant();
            var platMissing = GetToolsForScope(norm)
                .Where(t => !t.IsOptional && InspectTool(t, hubRoot).Status == ToolchainStatus.NotInstalled)
                .ToList();
            var sharedMissing = GetToolsForScope("shared")
                .Where(t => !t.IsOptional && InspectTool(t, hubRoot).Status == ToolchainStatus.NotInstalled)
                .ToList();

            missing.AddRange(platMissing);
            missing.AddRange(sharedMissing);
            string targetScope = platMissing.Count > 0 ? norm : "shared";
            return (targetScope, missing);
        }

        string? firstScopeWithMissing = null;
        foreach (string scope in new[] { "shared", "pc", "n64", "ps1", "ps2" })
        {
            var scopeMissing = GetToolsForScope(scope)
                .Where(t => !t.IsOptional && InspectTool(t, hubRoot).Status == ToolchainStatus.NotInstalled)
                .ToList();
            if (scopeMissing.Count > 0)
            {
                firstScopeWithMissing ??= scope;
                missing.AddRange(scopeMissing);
            }
        }

        return (firstScopeWithMissing ?? "shared", missing);
    }

    public ToolchainScanResult InspectTool(ToolchainToolDef tool, string hubRoot)
    {
        string installDir = GetToolInstallDir(tool);
        if (Directory.Exists(installDir))
        {
            ToolchainManifest? manifest = TryReadManifest(installDir);
            string? marker = FindFirstMarker(installDir, tool.ExpectedMarkerFiles, maxDepth: 4);
            if (marker is not null || (manifest is not null && tool.ExpectedMarkerFiles.Length == 0))
            {
                string? versionLabel = !string.IsNullOrWhiteSpace(manifest?.VersionTag)
                    ? manifest.VersionTag
                    : TryReadGitShortCommit(installDir);
                return new ToolchainScanResult(
                    ToolchainStatus.Installed,
                    installDir,
                    versionLabel,
                    manifest is not null ? $"Installed in toolchain ({manifest.Source})" : "Installed in toolchain");
            }
        }

        string? linkedPath = GetLinkedExternalPath(tool.Id);
        if (!string.IsNullOrWhiteSpace(linkedPath) && (File.Exists(linkedPath) || Directory.Exists(linkedPath)))
        {
            return new ToolchainScanResult(
                ToolchainStatus.DetectedExternal,
                linkedPath,
                "External",
                "Linked external dependency");
        }

        if (tool.InstallKind == ToolchainInstallKind.Bundled)
        {
            string localBundled = Path.Combine(ToolchainRoot, "bundled", tool.Id);
            if (Directory.Exists(localBundled))
            {
                if (tool.ExpectedMarkerFiles.Length == 0
                    || FindFirstMarker(localBundled, tool.ExpectedMarkerFiles, maxDepth: 3) is not null)
                {
                    return new ToolchainScanResult(ToolchainStatus.BundledReady, localBundled, "Built-in", "Bundled with Golem");
                }
            }

            string? bundledPath = FindInHubFallbacks(tool, hubRoot);
            if (bundledPath is not null)
            {
                return new ToolchainScanResult(ToolchainStatus.BundledReady, bundledPath, "Built-in", "Bundled with Golem hub");
            }
            return new ToolchainScanResult(ToolchainStatus.NotInstalled, null, null, "Bundled scripts not found");
        }

        return new ToolchainScanResult(ToolchainStatus.NotInstalled, null, null, "Not installed");
    }

    public async Task<ToolchainScanResult> DownloadAndInstallAsync(
        ToolchainToolDef tool,
        string hubRoot,
        IProgress<ToolchainProgress> progress,
        CancellationToken ct)
    {
        if (tool.InstallKind == ToolchainInstallKind.PipPackageGroup)
        {
            return await InstallPipPackagesAsync(tool, hubRoot, progress, ct).ConfigureAwait(false);
        }

        string downloadUrl;
        string fileName;
        string versionTag = "upstream";

        if (tool.InstallKind is ToolchainInstallKind.GitHubRelease or ToolchainInstallKind.DirectUrl)
        {
            string msg = tool.InstallKind == ToolchainInstallKind.GitHubRelease
                ? $"Querying GitHub latest release for {tool.GitHubRepo}..."
                : $"Resolving latest {tool.Name}...";
            progress.Report(new ToolchainProgress(5, msg, IsIndeterminate: true));
            (downloadUrl, fileName, versionTag, long assetSize) = await ResolveUpstreamVersionAsync(tool, ct).ConfigureAwait(false);
            SaveSingleLatestCache(tool.Id, versionTag, assetSize);
        }
        else
        {
            throw new InvalidOperationException($"{tool.Name} uses manual Site + Import.");
        }

        string tmpRoot = Path.Combine(ToolchainRoot, ".tmp");
        Directory.CreateDirectory(tmpRoot);
        string tmpFile = Path.Combine(tmpRoot, $"{tool.Id}_{Guid.NewGuid():N}_{SanitizeFileName(fileName)}");

        try
        {
            await DownloadFileAsync(downloadUrl, tmpFile, progress, ct).ConfigureAwait(false);
            string sourceLabel = tool.InstallKind == ToolchainInstallKind.GitHubRelease ? "github" : "direct";
            await InstallDownloadedPayloadAsync(tool, tmpFile, fileName, sourceLabel, versionTag, 75, progress, ct).ConfigureAwait(false);
            progress.Report(new ToolchainProgress(100, $"Installed {tool.Name} ({versionTag})."));
            return InspectTool(tool, hubRoot);
        }
        finally
        {
            TryDeleteFile(tmpFile);
        }
    }

    public async Task<ToolchainScanResult> ImportSmartPathAsync(
        ToolchainToolDef tool,
        string selectedPath,
        string hubRoot,
        IProgress<ToolchainProgress> progress,
        CancellationToken ct)
    {
        string full = Path.GetFullPath(selectedPath);
        if (Directory.Exists(full))
        {
            return await ImportFolderAsync(tool, full, hubRoot, progress, ct).ConfigureAwait(false);
        }

        if (!File.Exists(full))
        {
            throw new FileNotFoundException("Selected file or folder does not exist.", full);
        }

        string fileName = Path.GetFileName(full);
        string lower = fileName.ToLowerInvariant();
        if (lower.EndsWith(".zip", StringComparison.Ordinal)
            || lower.EndsWith(".tar.gz", StringComparison.Ordinal)
            || lower.EndsWith(".tgz", StringComparison.Ordinal)
            || lower.EndsWith(".7z", StringComparison.Ordinal))
        {
            return await ImportFileAsync(tool, full, hubRoot, progress, ct).ConfigureAwait(false);
        }

        string? parentDir = Path.GetDirectoryName(full);
        if (string.IsNullOrWhiteSpace(parentDir) || IsSharedUserDirectory(parentDir, hubRoot))
        {
            return await ImportFileAsync(tool, full, hubRoot, progress, ct).ConfigureAwait(false);
        }

        string folderToImport = parentDir;
        string parentName = Path.GetFileName(parentDir);
        if (parentName.Equals("bin", StringComparison.OrdinalIgnoreCase)
            || parentName.Equals("build", StringComparison.OrdinalIgnoreCase)
            || parentName.Equals("include", StringComparison.OrdinalIgnoreCase)
            || parentName.Equals("lib", StringComparison.OrdinalIgnoreCase)
            || parentName.Equals("x64", StringComparison.OrdinalIgnoreCase)
            || parentName.Equals("x86", StringComparison.OrdinalIgnoreCase))
        {
            string? grandParent = Path.GetDirectoryName(parentDir);
            if (!string.IsNullOrWhiteSpace(grandParent)
                && !IsSharedUserDirectory(grandParent, hubRoot)
                && HasSiblingToolStructure(grandParent, tool.ExpectedMarkerFiles))
            {
                folderToImport = grandParent;
            }
        }

        return await ImportFolderAsync(tool, folderToImport, hubRoot, progress, ct).ConfigureAwait(false);
    }

    public async Task<ToolchainScanResult> ImportFileAsync(
        ToolchainToolDef tool,
        string sourceFilePath,
        string hubRoot,
        IProgress<ToolchainProgress> progress,
        CancellationToken ct)
    {
        if (!File.Exists(sourceFilePath))
        {
            throw new FileNotFoundException("Selected file does not exist.", sourceFilePath);
        }

        string fileName = Path.GetFileName(sourceFilePath);
        await InstallDownloadedPayloadAsync(tool, sourceFilePath, fileName, "imported-file", fileName, 10, progress, ct).ConfigureAwait(false);
        progress.Report(new ToolchainProgress(100, $"Imported {fileName} into {tool.Scope}/{tool.Id}."));
        return InspectTool(tool, hubRoot);
    }

    public async Task<ToolchainScanResult> ImportFolderAsync(
        ToolchainToolDef tool,
        string sourceFolder,
        string hubRoot,
        IProgress<ToolchainProgress> progress,
        CancellationToken ct)
    {
        string fullSrc = Path.GetFullPath(sourceFolder);
        if (!Directory.Exists(fullSrc))
        {
            throw new DirectoryNotFoundException($"Selected folder does not exist: {fullSrc}");
        }

        string fullToolchain = Path.GetFullPath(ToolchainRoot);
        string fullTarget = Path.GetFullPath(GetToolInstallDir(tool));
        if (IsSameOrSubPath(fullSrc, fullToolchain) || IsSameOrSubPath(fullToolchain, fullSrc) || IsSameOrSubPath(fullTarget, fullSrc))
        {
            throw new InvalidOperationException("Cannot import the toolchain directory itself or an ancestor containing it.");
        }

        string stagingDir = CreateStagingDir(tool.Id);
        try
        {
            await Task.Run(() =>
            {
                List<string> files = Directory.GetFiles(fullSrc, "*", SearchOption.AllDirectories).ToList();
                int total = Math.Max(1, files.Count);
                for (int i = 0; i < files.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    string srcFile = files[i];
                    string rel = Path.GetRelativePath(fullSrc, srcFile);
                    string dstFile = Path.Combine(stagingDir, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(dstFile)!);
                    File.Copy(srcFile, dstFile, overwrite: true);

                    if (i % 15 == 0 || i == files.Count - 1)
                    {
                        double pct = 10.0 + 80.0 * (i + 1) / total;
                        progress.Report(new ToolchainProgress(pct, $"Copying files ({i + 1}/{files.Count})..."));
                    }
                }
            }, ct).ConfigureAwait(false);

            progress.Report(new ToolchainProgress(94, "Finalizing folder import..."));
            ct.ThrowIfCancellationRequested();
            CommitStagingToInstallDir(tool, stagingDir, "imported-folder", Path.GetFileName(fullSrc));
            progress.Report(new ToolchainProgress(100, $"Imported folder into {tool.Scope}/{tool.Id}."));
            return InspectTool(tool, hubRoot);
        }
        finally
        {
            TryDeleteDir(stagingDir);
        }
    }

    public void RemoveInstalledTool(ToolchainToolDef tool)
    {
        string fullToolchain = Path.GetFullPath(ToolchainRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string fullTarget = Path.GetFullPath(GetToolInstallDir(tool));
        if (!fullTarget.StartsWith(fullToolchain, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Refusing to delete path outside toolchain root: {fullTarget}");
        }
        if (Directory.Exists(fullTarget))
        {
            Directory.Delete(fullTarget, recursive: true);
        }
    }

    public string ExternalLinksFilePath => Path.Combine(GolemRoot, ExternalLinksFileName);

    public Dictionary<string, string> LoadExternalLinks()
    {
        if (!File.Exists(ExternalLinksFilePath))
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
        try
        {
            var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(ExternalLinksFilePath));
            return dict is not null
                ? new Dictionary<string, string>(dict, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public void SaveExternalLinks(Dictionary<string, string> links)
    {
        Directory.CreateDirectory(GolemRoot);
        var ordered = links
            .Where(kv => !string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
            .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
        string tmp = ExternalLinksFilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(ordered, JsonOptions) + "\n");
        File.Move(tmp, ExternalLinksFilePath, overwrite: true);
    }

    public string? GetLinkedExternalPath(string toolId)
    {
        if (string.IsNullOrWhiteSpace(toolId)) return null;
        return LoadExternalLinks().TryGetValue(toolId, out string? path) && !string.IsNullOrWhiteSpace(path)
            ? path
            : null;
    }

    public ToolchainScanResult LinkExternalTool(ToolchainToolDef tool, string selectedPath, string hubRoot)
    {
        if (string.IsNullOrWhiteSpace(selectedPath))
        {
            throw new ArgumentException("Selected path cannot be empty.", nameof(selectedPath));
        }

        string full = Path.GetFullPath(selectedPath.Trim().Trim('"'));
        if (!File.Exists(full) && !Directory.Exists(full))
        {
            throw new FileNotFoundException("Selected file or folder does not exist.", full);
        }

        Dictionary<string, string> links = LoadExternalLinks();
        links[tool.Id] = full;
        SaveExternalLinks(links);
        return InspectTool(tool, hubRoot);
    }

    public void UnlinkExternalTool(ToolchainToolDef tool)
    {
        Dictionary<string, string> links = LoadExternalLinks();
        if (links.Remove(tool.Id))
        {
            SaveExternalLinks(links);
        }
    }

    public static void RunSelfTestExternalLinkRoundTrip()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"golem_extlink_test_{Guid.NewGuid():N}");
        string extDir = Path.Combine(tempRoot, "external_ghidra");
        Directory.CreateDirectory(extDir);
        try
        {
            string markerExe = Path.Combine(extDir, "ghidraRun.bat");
            File.WriteAllText(markerExe, "@echo off\n");

            var svc = new ToolchainManagerService(tempRoot);
            ToolchainToolDef ghidra = svc.Tools.First(t => string.Equals(t.Id, "ghidra", StringComparison.OrdinalIgnoreCase));

            var (beforeReady, total) = svc.GetScopeCounts("shared", tempRoot);
            ToolchainScanResult before = svc.InspectTool(ghidra, tempRoot);
            if (before.Status != ToolchainStatus.NotInstalled)
            {
                throw new InvalidOperationException($"Expected initial external link test tool status NotInstalled, got {before.Status}.");
            }

            ToolchainScanResult linked = svc.LinkExternalTool(ghidra, extDir, tempRoot);
            var (afterReady, afterTotal) = svc.GetScopeCounts("shared", tempRoot);
            if (linked.Status != ToolchainStatus.DetectedExternal
                || !string.Equals(linked.ResolvedPath, Path.GetFullPath(extDir), StringComparison.OrdinalIgnoreCase)
                || afterTotal != total
                || afterReady != beforeReady + 1)
            {
                throw new InvalidOperationException("External tool link round-trip verification failed.");
            }

            svc.UnlinkExternalTool(ghidra);
            ToolchainScanResult unlinked = svc.InspectTool(ghidra, tempRoot);
            if (unlinked.Status != ToolchainStatus.NotInstalled)
            {
                throw new InvalidOperationException($"Expected status NotInstalled after UnlinkExternalTool, got {unlinked.Status}.");
            }
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    public static void RunSelfTestImportRoundTrip()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"golem_tc_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var svc = new ToolchainManagerService(tempRoot);
            ToolchainToolDef dummyTool = new()
            {
                Id = "dummy-tool",
                Scope = "n64",
                Name = "Dummy Tool",
                Description = "Self-test",
                CategoryTag = "TEST",
                InstallKind = ToolchainInstallKind.VisitAndImport,
                ExpectedMarkerFiles = ["tool.exe"]
            };

            string zipPath = Path.Combine(tempRoot, "dummy_release.zip");
            using (ZipArchive arc = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                ZipArchiveEntry e = arc.CreateEntry("dummy-release-v1.2/bin/tool.exe");
                using var w = new StreamWriter(e.Open());
                w.Write("MZ");
            }

            ToolchainScanResult res = svc.ImportSmartPathAsync(
                dummyTool,
                zipPath,
                tempRoot,
                new Progress<ToolchainProgress>(),
                CancellationToken.None).GetAwaiter().GetResult();

            string expectedExe = Path.Combine(svc.GetToolInstallDir(dummyTool), "bin", "tool.exe");
            string expectedManifest = Path.Combine(svc.GetToolInstallDir(dummyTool), ManifestFileName);
            if (res.Status != ToolchainStatus.Installed || !File.Exists(expectedExe) || !File.Exists(expectedManifest))
            {
                throw new InvalidOperationException("Toolchain smart ZIP import round-trip self-test failed.");
            }

            svc.RemoveInstalledTool(dummyTool);
            if (Directory.Exists(svc.GetToolInstallDir(dummyTool)))
            {
                throw new InvalidOperationException("Toolchain RemoveInstalledTool self-test failed.");
            }

            // Also verify smart folder promotion when selecting a file inside extracted_tool/bin/tool.exe
            string extractedRoot = Path.Combine(tempRoot, "extracted_tool");
            string extractedBin = Path.Combine(extractedRoot, "bin");
            string extractedLib = Path.Combine(extractedRoot, "lib");
            Directory.CreateDirectory(extractedBin);
            Directory.CreateDirectory(extractedLib);
            string binExe = Path.Combine(extractedBin, "tool.exe");
            File.WriteAllText(binExe, "MZ");
            File.WriteAllText(Path.Combine(extractedLib, "helper.dll"), "DLL");

            ToolchainScanResult smartFolderRes = svc.ImportSmartPathAsync(
                dummyTool,
                binExe,
                tempRoot,
                new Progress<ToolchainProgress>(),
                CancellationToken.None).GetAwaiter().GetResult();

            string importedHelper = Path.Combine(svc.GetToolInstallDir(dummyTool), "lib", "helper.dll");
            if (smartFolderRes.Status != ToolchainStatus.Installed
                || !File.Exists(expectedExe)
                || !File.Exists(importedHelper))
            {
                throw new InvalidOperationException("Toolchain smart subfolder import self-test failed.");
            }

            svc.RemoveInstalledTool(dummyTool);
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    public long GetCurrentToolchainSizeBytes()
    {
        if (!Directory.Exists(ToolchainRoot))
        {
            return 0;
        }

        return SumDirectoryBytes(ToolchainRoot, excludeTmp: true);
    }

    public long GetScopeDiskUsageBytes(string scopeId)
    {
        string scopeDir = GetScopeDir(scopeId);
        return Directory.Exists(scopeDir) ? SumDirectoryBytes(scopeDir, excludeTmp: false) : 0;
    }

    private static long SumDirectoryBytes(string rootDir, bool excludeTmp)
    {
        long total = 0;
        try
        {
            string tmpPrefix = Path.GetFullPath(Path.Combine(rootDir, ".tmp")).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            foreach (string file in Directory.EnumerateFiles(rootDir, "*", SearchOption.AllDirectories))
            {
                if (excludeTmp && Path.GetFullPath(file).StartsWith(tmpPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                try { total += new FileInfo(file).Length; } catch { }
            }
        }
        catch { }
        return total;
    }

    public ToolchainLatestInfo? TryGetCachedLatestInfo(string toolId)
    {
        Dictionary<string, ToolchainLatestInfo> cache = LoadLatestVersionsCache();
        return cache.TryGetValue(toolId, out ToolchainLatestInfo? info) ? info : null;
    }

    public async Task<ToolchainCheckResult> CheckForLatestVersionsAsync(
        string hubRoot,
        IProgress<ToolchainProgress> progress,
        CancellationToken ct)
    {
        List<ToolchainToolDef> checkable = Tools
            .Where(t => t.InstallKind is ToolchainInstallKind.GitHubRelease or ToolchainInstallKind.DirectUrl)
            .ToList();

        Dictionary<string, ToolchainLatestInfo> cache = LoadLatestVersionsCache();
        var updates = new List<ToolchainUpdateCandidate>();
        int checkedCount = 0;
        int errorCount = 0;
        string? lastError = null;

        for (int i = 0; i < checkable.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            ToolchainToolDef tool = checkable[i];
            double pct = 5.0 + 90.0 * i / Math.Max(1, checkable.Count);
            progress.Report(new ToolchainProgress(pct, $"Checking {tool.Name} ({i + 1}/{checkable.Count})..."));

            try
            {
                (_, _, string latestVer, long assetSize) = await ResolveUpstreamVersionAsync(tool, ct).ConfigureAwait(false);
                checkedCount++;

                cache[tool.Id] = new ToolchainLatestInfo
                {
                    ToolId = tool.Id,
                    LatestVersion = latestVer,
                    AssetSizeBytes = assetSize,
                    CheckedAtUtc = DateTime.UtcNow.ToString("O")
                };

                ToolchainScanResult scan = InspectTool(tool, hubRoot);
                if (scan.Status == ToolchainStatus.Installed)
                {
                    string currentVer = (scan.VersionLabel ?? "").Trim();
                    if (!IsVersionUpToDate(currentVer, latestVer))
                    {
                        long estBytes = tool.EstimatedInstalledBytes > 0 ? tool.EstimatedInstalledBytes : assetSize;
                        updates.Add(new ToolchainUpdateCandidate(
                            tool,
                            string.IsNullOrWhiteSpace(currentVer) ? "unknown" : currentVer,
                            latestVer,
                            estBytes));
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                errorCount++;
                lastError = $"{tool.Name}: {ex.Message}";
            }
        }

        SaveLatestVersionsCache(cache);
        progress.Report(new ToolchainProgress(100, $"Checked {checkedCount} tools."));
        return new ToolchainCheckResult(updates, checkedCount, errorCount, lastError);
    }

    private async Task<(string Url, string FileName, string VersionTag, long AssetSizeBytes)> ResolveUpstreamVersionAsync(
        ToolchainToolDef tool,
        CancellationToken ct)
    {
        if (tool.InstallKind == ToolchainInstallKind.GitHubRelease)
        {
            return await ResolveGitHubAssetAsync(tool, ct).ConfigureAwait(false);
        }

        if (string.Equals(tool.Id, "jdk", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                const string adoptiumMeta = "https://api.adoptium.net/v3/assets/latest/21/hotspot?architecture=x64&image_type=jdk&os=windows&vendor=eclipse";
                using HttpResponseMessage resp = await Http.GetAsync(adoptiumMeta, ct).ConfigureAwait(false);
                if (resp.IsSuccessStatusCode)
                {
                    await using Stream stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    using JsonDocument doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
                    if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0)
                    {
                        JsonElement first = doc.RootElement[0];
                        string relName = first.TryGetProperty("release_name", out JsonElement rEl) && rEl.ValueKind == JsonValueKind.String
                            ? rEl.GetString() ?? "jdk-21"
                            : "jdk-21";
                        if (first.TryGetProperty("binary", out JsonElement binEl)
                            && binEl.TryGetProperty("package", out JsonElement pkgEl))
                        {
                            string link = pkgEl.TryGetProperty("link", out JsonElement lEl) ? lEl.GetString() ?? tool.DirectDownloadUrl : tool.DirectDownloadUrl;
                            string pkgName = pkgEl.TryGetProperty("name", out JsonElement nEl) ? nEl.GetString() ?? tool.DirectFileName : tool.DirectFileName;
                            long size = pkgEl.TryGetProperty("size", out JsonElement sEl) && sEl.TryGetInt64(out long sVal) ? sVal : 0;
                            return (link, pkgName, relName, size);
                        }
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }

            return (tool.DirectDownloadUrl, string.IsNullOrWhiteSpace(tool.DirectFileName) ? "temurin-jdk21-win64.zip" : tool.DirectFileName, "jdk-21-latest", tool.EstimatedInstalledBytes);
        }

        if (string.Equals(tool.Id, "sdl2", StringComparison.OrdinalIgnoreCase))
        {
            const string fallbackVer = "release-2.32.10";
            try
            {
                const string tagsUrl = "https://api.github.com/repos/libsdl-org/SDL/tags?per_page=100";
                using JsonDocument tagsDoc = await FetchGitHubJsonAsync(tagsUrl, ct).ConfigureAwait(false);
                if (tagsDoc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement tagItem in tagsDoc.RootElement.EnumerateArray())
                    {
                        string? tagName = tagItem.TryGetProperty("name", out JsonElement nEl) && nEl.ValueKind == JsonValueKind.String
                            ? nEl.GetString()
                            : null;
                        if (string.IsNullOrWhiteSpace(tagName)
                            || !tagName.StartsWith("release-2.", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        string relUrl = $"https://api.github.com/repos/libsdl-org/SDL/releases/tags/{tagName}";
                        using JsonDocument relDoc = await FetchGitHubJsonAsync(relUrl, ct).ConfigureAwait(false);
                        var sdl2Rx = new Regex(@"SDL2-devel-.*-mingw\.zip$", RegexOptions.IgnoreCase);
                        if (TryMatchReleaseAssets(relDoc.RootElement, sdl2Rx, out var matched, out _))
                        {
                            return matched;
                        }
                        break;
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }

            return (
                tool.DirectDownloadUrl ?? "",
                string.IsNullOrWhiteSpace(tool.DirectFileName) ? "SDL2-devel-2.32.10-mingw.zip" : tool.DirectFileName,
                fallbackVer,
                tool.EstimatedInstalledBytes);
        }

        Match ghArchiveMatch = Regex.Match(
            tool.DirectDownloadUrl ?? "",
            @"^https://github\.com/([^/]+/[^/]+)/archive/refs/heads/([^/.]+)\.zip$",
            RegexOptions.IgnoreCase);
        if (ghArchiveMatch.Success)
        {
            string ownerRepo = ghArchiveMatch.Groups[1].Value;
            string branch = ghArchiveMatch.Groups[2].Value;
            string ver = branch;
            try
            {
                string commitUrl = $"https://api.github.com/repos/{ownerRepo}/commits/{branch}";
                using JsonDocument doc = await FetchGitHubJsonAsync(commitUrl, ct).ConfigureAwait(false);
                JsonElement root = doc.RootElement;
                string sha = root.TryGetProperty("sha", out JsonElement shaEl) && shaEl.ValueKind == JsonValueKind.String
                    ? shaEl.GetString() ?? ""
                    : "";
                string date = "";
                if (root.TryGetProperty("commit", out JsonElement cEl)
                    && cEl.TryGetProperty("committer", out JsonElement cmEl)
                    && cmEl.TryGetProperty("date", out JsonElement dEl)
                    && dEl.ValueKind == JsonValueKind.String)
                {
                    string rawDate = dEl.GetString() ?? "";
                    if (rawDate.Length >= 10) date = rawDate[..10];
                }
                if (sha.Length >= 7)
                {
                    ver = string.IsNullOrEmpty(date) ? sha[..7] : $"{date} ({sha[..7]})";
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }

            return (
                tool.DirectDownloadUrl ?? "",
                string.IsNullOrWhiteSpace(tool.DirectFileName) ? $"{tool.Id}-{branch}.zip" : tool.DirectFileName,
                ver,
                tool.EstimatedInstalledBytes);
        }

        return (
            tool.DirectDownloadUrl ?? "",
            string.IsNullOrWhiteSpace(tool.DirectFileName) ? $"{tool.Id}.zip" : tool.DirectFileName,
            "upstream",
            tool.EstimatedInstalledBytes);
    }

    private Dictionary<string, ToolchainLatestInfo> LoadLatestVersionsCache()
    {
        string path = Path.Combine(ToolchainRoot, LatestCacheFileName);
        if (!File.Exists(path)) return new Dictionary<string, ToolchainLatestInfo>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var list = JsonSerializer.Deserialize<List<ToolchainLatestInfo>>(File.ReadAllText(path));
            var dict = new Dictionary<string, ToolchainLatestInfo>(StringComparer.OrdinalIgnoreCase);
            if (list is not null)
            {
                foreach (ToolchainLatestInfo item in list)
                {
                    if (!string.IsNullOrWhiteSpace(item.ToolId))
                    {
                        dict[item.ToolId] = item;
                    }
                }
            }
            return dict;
        }
        catch
        {
            return new Dictionary<string, ToolchainLatestInfo>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private void SaveLatestVersionsCache(Dictionary<string, ToolchainLatestInfo> cache)
    {
        try
        {
            Directory.CreateDirectory(ToolchainRoot);
            string path = Path.Combine(ToolchainRoot, LatestCacheFileName);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(cache.Values.OrderBy(x => x.ToolId).ToList(), JsonOptions) + "\n");
            File.Move(tmp, path, overwrite: true);
        }
        catch { }
    }

    private void SaveSingleLatestCache(string toolId, string versionTag, long assetSizeBytes)
    {
        Dictionary<string, ToolchainLatestInfo> cache = LoadLatestVersionsCache();
        cache[toolId] = new ToolchainLatestInfo
        {
            ToolId = toolId,
            LatestVersion = versionTag,
            AssetSizeBytes = assetSizeBytes,
            CheckedAtUtc = DateTime.UtcNow.ToString("O")
        };
        SaveLatestVersionsCache(cache);
    }

    private async Task<(string Url, string FileName, string VersionTag, long AssetSizeBytes)> ResolveGitHubAssetAsync(
        ToolchainToolDef tool,
        CancellationToken ct)
    {
        Regex? pattern = !string.IsNullOrWhiteSpace(tool.AssetRegex)
            ? new Regex(tool.AssetRegex, RegexOptions.IgnoreCase | RegexOptions.Compiled)
            : null;

        string latestUrl = $"https://api.github.com/repos/{tool.GitHubRepo}/releases/latest";
        using JsonDocument latestDoc = await FetchGitHubJsonAsync(latestUrl, ct).ConfigureAwait(false);
        JsonElement latestRoot = latestDoc.RootElement;

        if (TryMatchReleaseAssets(latestRoot, pattern, out var matched, out var fallback))
        {
            return matched;
        }

        if (pattern is not null)
        {
            string listUrl = $"https://api.github.com/repos/{tool.GitHubRepo}/releases?per_page=30";
            using JsonDocument listDoc = await FetchGitHubJsonAsync(listUrl, ct).ConfigureAwait(false);
            if (listDoc.RootElement.ValueKind == JsonValueKind.Array)
            {
                (string Url, string FileName, string VersionTag, long AssetSizeBytes)? prereleaseMatch = null;
                foreach (JsonElement rel in listDoc.RootElement.EnumerateArray())
                {
                    bool isDraft = rel.TryGetProperty("draft", out JsonElement dEl) && dEl.ValueKind == JsonValueKind.True;
                    if (isDraft) continue;
                    bool isPre = rel.TryGetProperty("prerelease", out JsonElement pEl) && pEl.ValueKind == JsonValueKind.True;

                    if (TryMatchReleaseAssets(rel, pattern, out var relMatch, out _))
                    {
                        if (!isPre) return relMatch;
                        prereleaseMatch ??= relMatch;
                    }
                }
                if (prereleaseMatch.HasValue)
                {
                    return prereleaseMatch.Value;
                }
            }
        }

        if (fallback.HasValue)
        {
            return fallback.Value;
        }

        throw new InvalidOperationException("No matching Windows archive found in upstream releases.");
    }

    private static async Task<JsonDocument> FetchGitHubJsonAsync(string apiUrl, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, apiUrl);
        req.Headers.Accept.ParseAdd("application/vnd.github+json");
        using HttpResponseMessage resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.Forbidden || resp.StatusCode == HttpStatusCode.TooManyRequests)
        {
            throw new InvalidOperationException(
                "GitHub API rate limit reached. Click 'Site ↗', download the Windows archive, and use 'Import'.");
        }
        resp.EnsureSuccessStatusCode();

        await using Stream stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
    }

    private static bool TryMatchReleaseAssets(
        JsonElement releaseRoot,
        Regex? pattern,
        out (string Url, string FileName, string VersionTag, long AssetSizeBytes) matched,
        out (string Url, string FileName, string VersionTag, long AssetSizeBytes)? fallback)
    {
        matched = default;
        fallback = null;

        string tag = releaseRoot.TryGetProperty("tag_name", out JsonElement tagEl) && tagEl.ValueKind == JsonValueKind.String
            ? tagEl.GetString() ?? "latest"
            : "latest";

        if (string.Equals(tag, "latest", StringComparison.OrdinalIgnoreCase)
            && releaseRoot.TryGetProperty("published_at", out JsonElement pubEl)
            && pubEl.ValueKind == JsonValueKind.String)
        {
            string pub = pubEl.GetString() ?? "";
            if (pub.Length >= 10)
            {
                tag = $"latest-{pub[..10]}";
            }
        }

        if (!releaseRoot.TryGetProperty("assets", out JsonElement assetsEl) || assetsEl.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (JsonElement asset in assetsEl.EnumerateArray())
        {
            string? name = asset.TryGetProperty("name", out JsonElement nEl) ? nEl.GetString() : null;
            string? url = asset.TryGetProperty("browser_download_url", out JsonElement uEl) ? uEl.GetString() : null;
            long size = asset.TryGetProperty("size", out JsonElement sEl) && sEl.TryGetInt64(out long sVal) ? sVal : 0;
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url))
            {
                continue;
            }

            if (pattern is not null && pattern.IsMatch(name))
            {
                matched = (url, name, tag, size);
                return true;
            }

            if (fallback is null
                && (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                && (name.Contains("win", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("x64", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("x86_64", StringComparison.OrdinalIgnoreCase)))
            {
                fallback = (url, name, tag, size);
            }
        }

        return false;
    }

    private static async Task DownloadFileAsync(
        string url,
        string destPath,
        IProgress<ToolchainProgress> progress,
        CancellationToken ct)
    {
        using HttpResponseMessage resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.Forbidden || resp.StatusCode == HttpStatusCode.TooManyRequests)
        {
            throw new InvalidOperationException("Download blocked or rate-limited by upstream host. Try again later or place the tool folder directly inside Golem's toolchain directory.");
        }
        resp.EnsureSuccessStatusCode();

        long? totalBytes = resp.Content.Headers.ContentLength;
        await using Stream src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using FileStream dst = new(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

        byte[] buffer = new byte[81920];
        long readTotal = 0;
        long lastReportBytes = 0;
        int read;
        while ((read = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            readTotal += read;
            if (readTotal - lastReportBytes >= 262144 || (totalBytes.HasValue && readTotal == totalBytes.Value))
            {
                lastReportBytes = readTotal;
                if (totalBytes is > 0)
                {
                    double pct = 5.0 + 70.0 * readTotal / totalBytes.Value;
                    progress.Report(new ToolchainProgress(pct, $"Downloading {FormatBytes(readTotal)} / {FormatBytes(totalBytes.Value)}..."));
                }
                else
                {
                    progress.Report(new ToolchainProgress(35, $"Downloading {FormatBytes(readTotal)}...", IsIndeterminate: true));
                }
            }
        }
    }

    private async Task InstallDownloadedPayloadAsync(
        ToolchainToolDef tool,
        string payloadPath,
        string displayFileName,
        string sourceLabel,
        string versionTag,
        double startPct,
        IProgress<ToolchainProgress> progress,
        CancellationToken ct)
    {
        string stagingDir = CreateStagingDir(tool.Id);
        string lower = displayFileName.ToLowerInvariant();
        try
        {
            if (lower.EndsWith(".zip", StringComparison.Ordinal) || lower.EndsWith(".nupkg", StringComparison.Ordinal))
            {
                await Task.Run(() => ExtractZipSafe(payloadPath, stagingDir, startPct, 94.0, progress, ct), ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                UnwrapSingleSubdirectory(stagingDir);
            }
            else if (lower.EndsWith(".tar.gz", StringComparison.Ordinal) || lower.EndsWith(".tgz", StringComparison.Ordinal))
            {
                await Task.Run(() => ExtractTarGzSafe(payloadPath, stagingDir, startPct, 94.0, progress, ct), ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                UnwrapSingleSubdirectory(stagingDir);
            }
            else if (lower.EndsWith(".7z", StringComparison.Ordinal))
            {
                await ExtractSevenZipAsync(payloadPath, stagingDir, progress, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                UnwrapSingleSubdirectory(stagingDir);
            }
            else
            {
                ct.ThrowIfCancellationRequested();
                progress.Report(new ToolchainProgress(85, $"Installing {displayFileName}..."));
                Directory.CreateDirectory(stagingDir);
                File.Copy(payloadPath, Path.Combine(stagingDir, displayFileName), overwrite: true);
            }

            ct.ThrowIfCancellationRequested();
            progress.Report(new ToolchainProgress(96, "Writing manifest..."));
            CommitStagingToInstallDir(tool, stagingDir, sourceLabel, versionTag);
        }
        finally
        {
            TryDeleteDir(stagingDir);
        }
    }

    private async Task<ToolchainScanResult> InstallPipPackagesAsync(
        ToolchainToolDef tool,
        string hubRoot,
        IProgress<ToolchainProgress> progress,
        CancellationToken ct)
    {
        string uvRoot = Path.Combine(ToolchainRoot, "shared", "uv");
        string? uvExe = Directory.Exists(uvRoot)
            ? FindFirstMarker(uvRoot, ["uv.exe"], maxDepth: 3)
            : null;
        string? pythonExe = uvExe is null ? FindPythonExecutable(hubRoot) : null;

        if (uvExe is null && pythonExe is null)
        {
            throw new InvalidOperationException(
                "Install 'uv (Portable Python & Pip)' in Baseline first (or install Python 3 on PATH).");
        }

        string stagingDir = CreateStagingDir(tool.Id);
        try
        {
            static async Task RunCommandAsync(
                ProcessStartInfo psi,
                double reportPct,
                string failPrefix,
                IProgress<ToolchainProgress> prog,
                CancellationToken token)
            {
                using var proc = Process.Start(psi)
                    ?? throw new InvalidOperationException($"Failed to launch {failPrefix}.");

                using CancellationTokenRegistration reg = token.Register(() =>
                {
                    try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                });

                string lastErr = "";
                Task outTask = Task.Run(async () =>
                {
                    while (await proc.StandardOutput.ReadLineAsync(token).ConfigureAwait(false) is { } line)
                    {
                        if (!string.IsNullOrWhiteSpace(line))
                        {
                            prog.Report(new ToolchainProgress(reportPct, Truncate(line.Trim(), 82), IsIndeterminate: true));
                        }
                    }
                }, token);
                Task errTask = Task.Run(async () =>
                {
                    while (await proc.StandardError.ReadLineAsync(token).ConfigureAwait(false) is { } line)
                    {
                        if (!string.IsNullOrWhiteSpace(line))
                        {
                            lastErr = line.Trim();
                        }
                    }
                }, token);

                await Task.WhenAll(outTask, errTask, proc.WaitForExitAsync(token)).ConfigureAwait(false);
                if (proc.ExitCode != 0)
                {
                    throw new InvalidOperationException(string.IsNullOrWhiteSpace(lastErr)
                        ? $"{failPrefix} exited with code {proc.ExitCode}."
                        : $"{failPrefix} failed: {Truncate(lastErr, 140)}");
                }
            }

            string sourceLabel;
            if (uvExe is not null)
            {
                string uvPythonDir = Path.Combine(uvRoot, "python");
                string uvCacheDir = Path.Combine(ToolchainRoot, ".tmp", "uv-cache");
                Directory.CreateDirectory(uvPythonDir);
                Directory.CreateDirectory(uvCacheDir);

                ProcessStartInfo MakeUvPsi(params string[] args)
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = uvExe,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true
                    };
                    psi.Environment["UV_PYTHON_INSTALL_DIR"] = uvPythonDir;
                    psi.Environment["UV_CACHE_DIR"] = uvCacheDir;
                    foreach (string a in args) psi.ArgumentList.Add(a);
                    return psi;
                }

                progress.Report(new ToolchainProgress(10, "Preparing portable Python 3.12 via uv...", IsIndeterminate: true));
                await RunCommandAsync(
                    MakeUvPsi("python", "install", "3.12"),
                    reportPct: 22,
                    failPrefix: "uv python install",
                    progress,
                    ct).ConfigureAwait(false);

                progress.Report(new ToolchainProgress(35, $"Installing {tool.PipPackages.Length} Python packages via uv...", IsIndeterminate: true));
                var pipArgs = new List<string> { "pip", "install", "--python", "3.12", "--target", stagingDir };
                pipArgs.AddRange(tool.PipPackages);
                await RunCommandAsync(
                    MakeUvPsi([.. pipArgs]),
                    reportPct: 65,
                    failPrefix: "uv pip install",
                    progress,
                    ct).ConfigureAwait(false);

                sourceLabel = "uv";
            }
            else
            {
                progress.Report(new ToolchainProgress(15, $"Installing {tool.PipPackages.Length} Python packages via pip...", IsIndeterminate: true));
                var psi = new ProcessStartInfo
                {
                    FileName = pythonExe!,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("-m");
                psi.ArgumentList.Add("pip");
                psi.ArgumentList.Add("install");
                psi.ArgumentList.Add("--upgrade");
                psi.ArgumentList.Add("--no-warn-script-location");
                psi.ArgumentList.Add("--target");
                psi.ArgumentList.Add(stagingDir);
                foreach (string pkg in tool.PipPackages)
                {
                    psi.ArgumentList.Add(pkg);
                }

                await RunCommandAsync(psi, reportPct: 55, failPrefix: "pip", progress, ct).ConfigureAwait(false);
                sourceLabel = "pip";
            }

            CommitStagingToInstallDir(tool, stagingDir, sourceLabel, string.Join(" ", tool.PipPackages));
            progress.Report(new ToolchainProgress(100, $"Installed {tool.Name}."));
            return InspectTool(tool, hubRoot);
        }
        finally
        {
            TryDeleteDir(stagingDir);
        }
    }

    private async Task ExtractSevenZipAsync(
        string archivePath,
        string stagingDir,
        IProgress<ToolchainProgress> progress,
        CancellationToken ct)
    {
        string? sevenZip = FindSevenZipExecutable();
        if (sevenZip is null)
        {
            throw new InvalidOperationException(
                "7z archive support needs 7za.exe. Extract the .7z manually and click 'Import Folder'.");
        }

        progress.Report(new ToolchainProgress(45, "Extracting .7z archive...", IsIndeterminate: true));
        Directory.CreateDirectory(stagingDir);

        var psi = new ProcessStartInfo
        {
            FileName = sevenZip,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("x");
        psi.ArgumentList.Add("-y");
        psi.ArgumentList.Add($"-o{stagingDir}");
        psi.ArgumentList.Add(archivePath);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to launch 7za.exe.");
        using CancellationTokenRegistration reg = ct.Register(() =>
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
        });
        await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        if (proc.ExitCode != 0)
        {
            throw new InvalidOperationException($"7za.exe exited with code {proc.ExitCode}.");
        }
    }

    private static void ExtractZipSafe(
        string zipPath,
        string destDir,
        double startPct,
        double endPct,
        IProgress<ToolchainProgress> progress,
        CancellationToken ct)
    {
        Directory.CreateDirectory(destDir);
        string destFull = Path.GetFullPath(destDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        using ZipArchive archive = ZipFile.OpenRead(zipPath);
        int total = Math.Max(1, archive.Entries.Count);

        for (int i = 0; i < archive.Entries.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            ZipArchiveEntry entry = archive.Entries[i];
            if (string.IsNullOrEmpty(entry.FullName))
            {
                continue;
            }

            string targetPath = Path.GetFullPath(Path.Combine(destDir, entry.FullName));
            if (!targetPath.StartsWith(destFull, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Blocked unsafe archive entry path: {entry.FullName}");
            }

            if (entry.FullName.EndsWith("/", StringComparison.Ordinal) || entry.FullName.EndsWith("\\", StringComparison.Ordinal))
            {
                Directory.CreateDirectory(targetPath);
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                entry.ExtractToFile(targetPath, overwrite: true);
            }

            if (i % 20 == 0 || i == archive.Entries.Count - 1)
            {
                double pct = startPct + (endPct - startPct) * (i + 1) / total;
                progress.Report(new ToolchainProgress(pct, $"Extracting ({i + 1}/{archive.Entries.Count})..."));
            }
        }
    }

    private static void ExtractTarGzSafe(
        string tarGzPath,
        string destDir,
        double startPct,
        double endPct,
        IProgress<ToolchainProgress> progress,
        CancellationToken ct)
    {
        Directory.CreateDirectory(destDir);
        string destFull = Path.GetFullPath(destDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        progress.Report(new ToolchainProgress(startPct, "Extracting .tar.gz archive...", IsIndeterminate: true));

        using FileStream fs = File.OpenRead(tarGzPath);
        using GZipStream gz = new(fs, CompressionMode.Decompress);
        using TarReader reader = new(gz);

        int count = 0;
        while (reader.GetNextEntry() is { } entry)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(entry.Name))
            {
                continue;
            }

            string targetPath = Path.GetFullPath(Path.Combine(destDir, entry.Name));
            if (!targetPath.StartsWith(destFull, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Blocked unsafe tar entry path: {entry.Name}");
            }

            if (entry.EntryType == TarEntryType.Directory)
            {
                Directory.CreateDirectory(targetPath);
            }
            else if (entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                entry.ExtractToFile(targetPath, overwrite: true);
                count++;
                if (count % 20 == 0)
                {
                    progress.Report(new ToolchainProgress((startPct + endPct) * 0.5, $"Extracted {count} files...", IsIndeterminate: true));
                }
            }
        }
    }

    private static void UnwrapSingleSubdirectory(string stagingDir)
    {
        string[] topFiles = Directory.GetFiles(stagingDir);
        string[] topDirs = Directory.GetDirectories(stagingDir);
        if (topFiles.Length != 0 || topDirs.Length != 1)
        {
            return;
        }

        string innerDir = topDirs[0];
        foreach (string dir in Directory.GetDirectories(innerDir))
        {
            string dst = Path.Combine(stagingDir, Path.GetFileName(dir));
            if (!Directory.Exists(dst))
            {
                Directory.Move(dir, dst);
            }
        }
        foreach (string file in Directory.GetFiles(innerDir))
        {
            string dst = Path.Combine(stagingDir, Path.GetFileName(file));
            if (!File.Exists(dst))
            {
                File.Move(file, dst);
            }
        }
        TryDeleteDir(innerDir);
    }

    private void CommitStagingToInstallDir(ToolchainToolDef tool, string stagingDir, string sourceLabel, string versionTag)
    {
        string installDir = GetToolInstallDir(tool);
        Directory.CreateDirectory(Path.GetDirectoryName(installDir)!);
        if (Directory.Exists(installDir))
        {
            Directory.Delete(installDir, recursive: true);
        }

        try
        {
            Directory.Move(stagingDir, installDir);
        }
        catch
        {
            CopyDirectoryRecursive(stagingDir, installDir);
            TryDeleteDir(stagingDir);
        }

        string? marker = FindFirstMarker(installDir, tool.ExpectedMarkerFiles, maxDepth: 4);
        var manifest = new ToolchainManifest
        {
            ToolId = tool.Id,
            Scope = tool.Scope,
            Source = sourceLabel,
            VersionTag = versionTag,
            InstalledAtUtc = DateTime.UtcNow.ToString("O"),
            ResolvedMarker = marker
        };
        File.WriteAllText(
            Path.Combine(installDir, ManifestFileName),
            JsonSerializer.Serialize(manifest, JsonOptions) + "\n");
    }

    private string CreateStagingDir(string toolId)
    {
        string dir = Path.Combine(ToolchainRoot, ".tmp", $"stage_{toolId}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string? FindInHubFallbacks(ToolchainToolDef tool, string hubRoot)
    {
        if (string.IsNullOrWhiteSpace(hubRoot) || !Directory.Exists(hubRoot))
        {
            return null;
        }

        foreach (string rel in tool.HubFallbackSubpaths)
        {
            string candidate = Path.Combine(hubRoot, rel);
            if (File.Exists(candidate))
            {
                return candidate;
            }
            if (Directory.Exists(candidate))
            {
                if (tool.ExpectedMarkerFiles.Length == 0)
                {
                    return candidate;
                }
                string? found = FindFirstMarker(candidate, tool.ExpectedMarkerFiles, maxDepth: 3);
                if (found is not null)
                {
                    return candidate;
                }
            }
        }
        return null;
    }

    private static string? FindInSystemPath(ToolchainToolDef tool)
    {
        if (tool.SystemPathCommands.Length == 0)
        {
            return null;
        }

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                string trimmed = dir.Trim().Trim('"');
                if (string.IsNullOrEmpty(trimmed) || !Directory.Exists(trimmed)) continue;
                foreach (string cmd in tool.SystemPathCommands)
                {
                    string exe = Path.Combine(trimmed, cmd.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? cmd : cmd + ".exe");
                    if (File.Exists(exe)) return exe;
                    string bare = Path.Combine(trimmed, cmd);
                    if (File.Exists(bare)) return bare;
                }
            }
        }

        if (tool.SystemPathCommands.Contains("clang", StringComparer.OrdinalIgnoreCase))
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string wingetPkgs = Path.Combine(localAppData, "Microsoft", "WinGet", "Packages");
            if (Directory.Exists(wingetPkgs))
            {
                foreach (string pkgDir in Directory.GetDirectories(wingetPkgs, "*WinLibs*"))
                {
                    string clang = Path.Combine(pkgDir, "mingw64", "bin", "clang.exe");
                    if (File.Exists(clang)) return clang;
                }
            }
            string llvm = @"C:\Program Files\LLVM\bin\clang.exe";
            if (File.Exists(llvm)) return llvm;
        }

        return null;
    }

    private string? FindPythonExecutable(string hubRoot)
    {
        var candidates = new List<string>();

        string? localPy = FindFirstMarker(Path.Combine(ToolchainRoot, "shared"), ["python.exe"], maxDepth: 3);
        if (localPy is not null) candidates.Add(localPy);

        string? pathPy = FindInSystemPath(new ToolchainToolDef
        {
            Id = "py-probe",
            Scope = "shared",
            Name = "Python",
            Description = "",
            CategoryTag = "",
            InstallKind = ToolchainInstallKind.Bundled,
            SystemPathCommands = ["python"]
        });
        if (pathPy is not null) candidates.Add(pathPy);

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string pyPrograms = Path.Combine(localAppData, "Programs", "Python");
        if (Directory.Exists(pyPrograms))
        {
            foreach (string pyDir in Directory.GetDirectories(pyPrograms, "Python3*").OrderByDescending(x => x))
            {
                candidates.Add(Path.Combine(pyDir, "python.exe"));
            }
        }

        string hubPy = Path.Combine(hubRoot, "PC Games", "utilities", "python_env", "Scripts", "python.exe");
        candidates.Add(hubPy);

        foreach (string cand in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (IsWorkingPython(cand))
            {
                return cand;
            }
        }
        return null;
    }

    private static bool IsWorkingPython(string exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            return false;
        }
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("--version");
            using var proc = Process.Start(psi);
            if (proc is null) return false;
            if (!proc.WaitForExit(2500))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return false;
            }
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private string? FindSevenZipExecutable()
    {
        string? local = FindFirstMarker(ToolchainRoot, ["7za.exe", "7z.exe"], maxDepth: 4);
        if (local is not null) return local;

        string hub7za = Path.Combine(GolemRoot, "..", "PC Games", "utilities", "bin", "cryengine_tools", "7za.exe");
        if (File.Exists(hub7za)) return Path.GetFullPath(hub7za);

        return FindInSystemPath(new ToolchainToolDef
        {
            Id = "7z-probe",
            Scope = "shared",
            Name = "7z",
            Description = "",
            CategoryTag = "",
            InstallKind = ToolchainInstallKind.Bundled,
            SystemPathCommands = ["7za", "7z"]
        });
    }

    private static string? FindFirstMarker(string rootDir, string[] markerNames, int maxDepth)
    {
        if (!Directory.Exists(rootDir) || markerNames.Length == 0)
        {
            return null;
        }

        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((rootDir, 0));
        while (queue.Count > 0)
        {
            (string dir, int depth) = queue.Dequeue();
            foreach (string m in markerNames)
            {
                string fileCand = Path.Combine(dir, m);
                if (File.Exists(fileCand) || Directory.Exists(fileCand))
                {
                    return fileCand;
                }
            }
            if (depth >= maxDepth) continue;
            try
            {
                foreach (string sub in Directory.GetDirectories(dir))
                {
                    string name = Path.GetFileName(sub);
                    if (name.StartsWith(".", StringComparison.Ordinal) || name == "__pycache__") continue;
                    queue.Enqueue((sub, depth + 1));
                }
            }
            catch { }
        }
        return null;
    }

    private static ToolchainManifest? TryReadManifest(string installDir)
    {
        string path = Path.Combine(installDir, ManifestFileName);
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<ToolchainManifest>(File.ReadAllText(path)); }
        catch { return null; }
    }

    private static void CopyDirectoryRecursive(string srcDir, string dstDir)
    {
        Directory.CreateDirectory(dstDir);
        foreach (string file in Directory.GetFiles(srcDir))
        {
            File.Copy(file, Path.Combine(dstDir, Path.GetFileName(file)), overwrite: true);
        }
        foreach (string sub in Directory.GetDirectories(srcDir))
        {
            CopyDirectoryRecursive(sub, Path.Combine(dstDir, Path.GetFileName(sub)));
        }
    }

    private bool IsSharedUserDirectory(string dir, string hubRoot)
    {
        string full = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar);
        if (Path.GetDirectoryName(full) is null)
        {
            return true;
        }

        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] shared =
        [
            userProfile,
            Path.Combine(userProfile, "Downloads"),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Path.GetTempPath(),
            GolemRoot,
            ToolchainRoot,
            hubRoot
        ];

        foreach (string s in shared)
        {
            if (string.IsNullOrWhiteSpace(s)) continue;
            string norm = Path.GetFullPath(s).TrimEnd(Path.DirectorySeparatorChar);
            if (string.Equals(full, norm, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return IsSameOrSubPath(ToolchainRoot, full);
    }

    private static bool HasSiblingToolStructure(string grandParent, string[] markerFiles)
    {
        try
        {
            if (Directory.GetDirectories(grandParent).Length > 1)
            {
                return true;
            }
            if (File.Exists(Path.Combine(grandParent, "CMakeLists.txt"))
                || File.Exists(Path.Combine(grandParent, "README.md")))
            {
                return true;
            }
            foreach (string marker in markerFiles)
            {
                if (File.Exists(Path.Combine(grandParent, marker))
                    || Directory.Exists(Path.Combine(grandParent, marker)))
                {
                    return true;
                }
            }
        }
        catch { }
        return false;
    }

    private static bool IsSameOrSubPath(string candidate, string baseDir)
    {
        string a = Path.GetFullPath(candidate).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string b = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return a.StartsWith(b, StringComparison.OrdinalIgnoreCase);
    }

    private static string SanitizeFileName(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(c, '_');
        }
        return name;
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes >= 1024L * 1024L * 1024L) return $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB";
        if (bytes >= 1024L * 1024L) return $"{bytes / (1024.0 * 1024.0):F1} MB";
        if (bytes >= 1024L) return $"{bytes / 1024.0:F0} KB";
        return $"{bytes} B";
    }

    private static string Truncate(string s, int max)
        => s.Length <= max ? s : s[..Math.Max(1, max - 1)] + "…";

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static void TryDeleteDir(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
    }

    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Golem-Toolchain-Manager/1.0");
        return client;
    }

    private static IReadOnlyList<ToolchainToolDef> BuildCatalog() =>
    [
        // === SHARED ===
        new()
        {
            Id = "llvm-mingw",
            Scope = "shared",
            Name = "LLVM-MinGW (Clang C99/C++)",
            Description = "Portable Clang / LLD / MinGW-w64 toolchain for strict C99 verification and native PC ports.",
            CategoryTag = "COMPILER",
            InstallKind = ToolchainInstallKind.GitHubRelease,
            WebsiteUrl = "https://github.com/mstorsjo/llvm-mingw/releases",
            GitHubRepo = "mstorsjo/llvm-mingw",
            AssetRegex = @"llvm-mingw-.*-ucrt-x86_64\.zip$",
            ExpectedMarkerFiles = ["clang.exe", "clang++.exe"],
            EstimatedInstalledBytes = 680L * 1024 * 1024
        },
        new()
        {
            Id = "cmake",
            Scope = "shared",
            Name = "CMake (Build Generator)",
            Description = "Portable CMake build system generator for compiling native PC ports and static recompilers.",
            CategoryTag = "BUILD",
            InstallKind = ToolchainInstallKind.GitHubRelease,
            WebsiteUrl = "https://github.com/Kitware/CMake/releases",
            GitHubRepo = "Kitware/CMake",
            AssetRegex = @"cmake-.*-windows-x86_64\.zip$",
            ExpectedMarkerFiles = ["cmake.exe"],
            EstimatedInstalledBytes = 120L * 1024 * 1024
        },
        new()
        {
            Id = "ninja",
            Scope = "shared",
            Name = "Ninja (Parallel Build Tool)",
            Description = "Fast single-binary parallel build runner paired with CMake and LLVM-MinGW.",
            CategoryTag = "BUILD",
            InstallKind = ToolchainInstallKind.GitHubRelease,
            WebsiteUrl = "https://github.com/ninja-build/ninja/releases",
            GitHubRepo = "ninja-build/ninja",
            AssetRegex = @"ninja-win\.zip$",
            ExpectedMarkerFiles = ["ninja.exe"],
            EstimatedInstalledBytes = 1L * 1024 * 1024
        },
        new()
        {
            Id = "ghidra",
            Scope = "shared",
            Name = "Ghidra",
            Description = "NSA reverse-engineering suite for headless disassembly, type recovery, and PS2/N64/PS1/PC lifting.",
            CategoryTag = "RE SUITE",
            InstallKind = ToolchainInstallKind.GitHubRelease,
            WebsiteUrl = "https://github.com/NationalSecurityAgency/ghidra/releases",
            GitHubRepo = "NationalSecurityAgency/ghidra",
            AssetRegex = @"ghidra_.*_PUBLIC_.*\.zip$",
            ExpectedMarkerFiles = ["analyzeHeadless.bat", "ghidraRun.bat"],
            EstimatedInstalledBytes = 1100L * 1024 * 1024
        },
        new()
        {
            Id = "jdk",
            Scope = "shared",
            Name = "OpenJDK 21 LTS (Temurin)",
            Description = "Portable 64-bit Java runtime required by Ghidra headless and GUI sessions.",
            CategoryTag = "RUNTIME",
            InstallKind = ToolchainInstallKind.DirectUrl,
            WebsiteUrl = "https://adoptium.net/temurin/releases/",
            DirectDownloadUrl = "https://api.adoptium.net/v3/binary/latest/21/ga/windows/x64/jdk/hotspot/normal/eclipse?project=jdk",
            DirectFileName = "temurin-jdk21-win64.zip",
            ExpectedMarkerFiles = ["java.exe"],
            EstimatedInstalledBytes = 360L * 1024 * 1024
        },
        new()
        {
            Id = "m2c",
            Scope = "shared",
            Name = "m2c (MIPS/EE Assembly → C)",
            Description = "Translates splat/MIPS R3000A, VR4300, and EE R5900 assembly functions into C drafts.",
            CategoryTag = "LIFTER",
            InstallKind = ToolchainInstallKind.DirectUrl,
            WebsiteUrl = "https://github.com/matt-kempster/m2c",
            DirectDownloadUrl = "https://github.com/matt-kempster/m2c/archive/refs/heads/master.zip",
            DirectFileName = "m2c-master.zip",
            ExpectedMarkerFiles = ["m2c.py"],
            EstimatedInstalledBytes = 8L * 1024 * 1024
        },
        new()
        {
            Id = "uv",
            Scope = "shared",
            Name = "uv (Portable Python & Pip)",
            Description = "Fast standalone Python & package manager — provisions portable Python 3.12 inside Golem with zero system Python setup.",
            CategoryTag = "PYTHON",
            InstallKind = ToolchainInstallKind.GitHubRelease,
            WebsiteUrl = "https://github.com/astral-sh/uv/releases",
            GitHubRepo = "astral-sh/uv",
            AssetRegex = @"uv-x86_64-pc-windows-msvc\.zip$",
            ExpectedMarkerFiles = ["uv.exe"],
            EstimatedInstalledBytes = 40L * 1024 * 1024
        },
        new()
        {
            Id = "git",
            Scope = "shared",
            Name = "MinGit (Portable Git)",
            Description = "Portable Git CLI for recursively cloning N64Recomp, N64ModernRuntime, RT64, and their submodules cleanly into Golem's toolchain.",
            CategoryTag = "VCS",
            InstallKind = ToolchainInstallKind.GitHubRelease,
            WebsiteUrl = "https://gitforwindows.org/",
            GitHubRepo = "git-for-windows/git",
            AssetRegex = @"^MinGit-.*-64-bit\.zip$",
            ExpectedMarkerFiles = ["git.exe"],
            EstimatedInstalledBytes = 90L * 1024 * 1024
        },
        new()
        {
            Id = "python-re",
            Scope = "shared",
            Name = "Python RE Packages",
            Description = "Installs capstone, keystone-engine, pefile, pyelftools, pycparser, psutil, toml, colorama, pyyaml.",
            CategoryTag = "PYTHON",
            InstallKind = ToolchainInstallKind.PipPackageGroup,
            WebsiteUrl = "https://www.python.org/downloads/",
            PipPackages = ["capstone", "keystone-engine", "pefile", "pyelftools", "pycparser", "psutil", "toml", "colorama", "pyyaml"],
            ExpectedMarkerFiles = ["capstone", "pefile.py"],
            EstimatedInstalledBytes = 45L * 1024 * 1024
        },
        new()
        {
            Id = "golem-semantic-scripts",
            Scope = "shared",
            Name = "Golem Semantic Suite",
            Description = "Bundled semantic_verify.py, semantic_bridge_gen.py, fnpack.py, and namepack.py scripts.",
            CategoryTag = "BUNDLED",
            InstallKind = ToolchainInstallKind.Bundled,
            ExpectedMarkerFiles = ["semantic_verify.py"],
            HubFallbackSubpaths = [@"utilities\decomp_tools\scripts"]
        },

        // === PC ===
        new()
        {
            Id = "minhook",
            Scope = "pc",
            Name = "MinHook (x86/x64 Hooking)",
            Description = "Minimalist API hooking library for non-destructive proxy DLLs and runtime patches.",
            CategoryTag = "HOOKING",
            InstallKind = ToolchainInstallKind.GitHubRelease,
            WebsiteUrl = "https://github.com/TsudaKageyu/minhook/releases",
            GitHubRepo = "TsudaKageyu/minhook",
            AssetRegex = @"MinHook_.*_lib\.zip$",
            ExpectedMarkerFiles = ["MinHook.h"],
            EstimatedInstalledBytes = 2L * 1024 * 1024
        },
        new()
        {
            Id = "dxvk",
            Scope = "pc",
            Name = "DXVK (D3D9 → Vulkan)",
            Description = "Drop-in Direct3D 9-to-Vulkan translation DLLs for compatibility and GPU capture.",
            CategoryTag = "GRAPHICS",
            InstallKind = ToolchainInstallKind.GitHubRelease,
            WebsiteUrl = "https://github.com/doitsujin/dxvk/releases",
            GitHubRepo = "doitsujin/dxvk",
            AssetRegex = @"dxvk-.*\.tar\.gz$",
            ExpectedMarkerFiles = ["d3d9.dll"],
            EstimatedInstalledBytes = 35L * 1024 * 1024
        },
        new()
        {
            Id = "sdl2",
            Scope = "pc",
            Name = "SDL2 Dev Libraries",
            Description = "Windowing, input, and audio development headers/libs for native PC ports.",
            CategoryTag = "PORT SDK",
            InstallKind = ToolchainInstallKind.DirectUrl,
            WebsiteUrl = "https://github.com/libsdl-org/SDL/releases/tag/release-2.32.10",
            DirectDownloadUrl = "https://github.com/libsdl-org/SDL/releases/download/release-2.32.10/SDL2-devel-2.32.10-mingw.zip",
            DirectFileName = "SDL2-devel-2.32.10-mingw.zip",
            ExpectedMarkerFiles = ["SDL.h"],
            EstimatedInstalledBytes = 45L * 1024 * 1024
        },
        new()
        {
            Id = "quickbms",
            Scope = "pc",
            Name = "QuickBMS (Archive Unpacker)",
            Description = "Scriptable GPLv2 game archive extractor supporting 470+ .pak/.dat/.wad/.wrs containers.",
            CategoryTag = "ARCHIVE",
            InstallKind = ToolchainInstallKind.GitHubRelease,
            WebsiteUrl = "https://github.com/LittleBigBug/QuickBMS/releases",
            GitHubRepo = "LittleBigBug/QuickBMS",
            AssetRegex = @"quickbms_win\.zip$",
            ExpectedMarkerFiles = ["quickbms.exe"],
            EstimatedInstalledBytes = 15L * 1024 * 1024
        },
        new()
        {
            Id = "pc-pipeline-scripts",
            Scope = "pc",
            Name = "PC Decomp Pipeline",
            Description = "Bundled ghidra_headless_analyze.py, macro_decompiler.py, and mod_readiness_builder.py.",
            CategoryTag = "BUNDLED",
            InstallKind = ToolchainInstallKind.Bundled,
            ExpectedMarkerFiles = ["macro_decompiler.py"],
            HubFallbackSubpaths = [@"PC Games\pipeline\scripts"]
        },

        // === N64 ===
        new()
        {
            Id = "n64-python",
            Scope = "n64",
            Name = "N64 Splitters (splat64 + rabbitizer)",
            Description = "Installs splat64[mips], spimdisasm, rabbitizer, n64img, pygfxd, and crunch64 via pip.",
            CategoryTag = "PYTHON",
            InstallKind = ToolchainInstallKind.PipPackageGroup,
            WebsiteUrl = "https://github.com/ethteck/splat",
            PipPackages = ["splat64[mips]", "spimdisasm", "rabbitizer", "n64img", "pygfxd", "crunch64"],
            ExpectedMarkerFiles = ["splat", "rabbitizer"],
            EstimatedInstalledBytes = 60L * 1024 * 1024
        },
        new()
        {
            Id = "n64recomp",
            Scope = "n64",
            Name = "N64Recomp + RSPRecomp",
            Description = "Static N64 VR4300 & RSP microcode recompilers (builds N64Recomp.exe & RSPRecomp.exe) for semantic oracles and playable PC ports.",
            CategoryTag = "RECOMPILER",
            InstallKind = ToolchainInstallKind.DirectUrl,
            WebsiteUrl = "https://github.com/N64Recomp/N64Recomp",
            DirectDownloadUrl = "https://github.com/N64Recomp/N64Recomp/archive/refs/heads/main.zip",
            DirectFileName = "N64Recomp-main.zip",
            ExpectedMarkerFiles = ["N64Recomp.exe", "RSPRecomp.exe", "CMakeLists.txt"],
            EstimatedInstalledBytes = 45L * 1024 * 1024
        },
        new()
        {
            Id = "n64modernruntime",
            Scope = "n64",
            Name = "N64ModernRuntime (ultramodern + librecomp)",
            Description = "Modern N64 libultra OS, PI/VI/AI/SI/SP/DP runtime and overlay manager powering N64Recomp + RT64 PC ports.",
            CategoryTag = "PORT RUNTIME",
            InstallKind = ToolchainInstallKind.DirectUrl,
            WebsiteUrl = "https://github.com/N64Recomp/N64ModernRuntime",
            DirectDownloadUrl = "https://github.com/N64Recomp/N64ModernRuntime/archive/refs/heads/main.zip",
            DirectFileName = "N64ModernRuntime-main.zip",
            ExpectedMarkerFiles = ["libultramodern.a", "liblibrecomp.a", "ultramodern.hpp", "recomp.h"],
            EstimatedInstalledBytes = 65L * 1024 * 1024
        },
        new()
        {
            Id = "rt64",
            Scope = "n64",
            Name = "RT64 (Modern RDP/RSP Renderer)",
            Description = "High-precision Vulkan/D3D12 N64 RDP/RSP renderer (with plume, re-spirv, zstd, and SPIR-V shaders) for native N64 PC ports.",
            CategoryTag = "PORT RENDERER",
            InstallKind = ToolchainInstallKind.DirectUrl,
            WebsiteUrl = "https://github.com/rt64/rt64",
            DirectDownloadUrl = "https://github.com/rt64/rt64/archive/refs/heads/main.zip",
            DirectFileName = "rt64-main.zip",
            ExpectedMarkerFiles = ["rt64.a", "rt64.h", "CMakeLists.txt"],
            EstimatedInstalledBytes = 380L * 1024 * 1024
        },
        new()
        {
            Id = "n64-intake",
            Scope = "n64",
            Name = "N64 Intake & Bootstrap",
            Description = "Bundled n64_rom_inspector.py and n64_semantic_bootstrap.py S0 tools.",
            CategoryTag = "BUNDLED",
            InstallKind = ToolchainInstallKind.Bundled,
            ExpectedMarkerFiles = ["n64_rom_inspector.py"],
            HubFallbackSubpaths = [@"Nintedo 64\utilities\N64_Intake"]
        },

        // === PS1 ===
        new()
        {
            Id = "psxiso",
            Scope = "ps1",
            Name = "mkpsxiso / dumpsxiso",
            Description = "Extracts and rebuilds Mode 2 Form 1/2 PS1 .bin/.cue disc images with LBA preservation.",
            CategoryTag = "DISC",
            InstallKind = ToolchainInstallKind.GitHubRelease,
            WebsiteUrl = "https://github.com/Lameguy64/mkpsxiso/releases",
            GitHubRepo = "Lameguy64/mkpsxiso",
            AssetRegex = @"mkpsxiso-.*-win64\.zip$",
            ExpectedMarkerFiles = ["dumpsxiso.exe", "mkpsxiso.exe"],
            EstimatedInstalledBytes = 6L * 1024 * 1024
        },
        new()
        {
            Id = "psycross",
            Scope = "ps1",
            Name = "PsyCross (Native PS1 HAL)",
            Description = "Open-source Psy-Q hardware abstraction layer (GPU, audio, input) for native PS1 PC ports.",
            CategoryTag = "PORT HAL",
            InstallKind = ToolchainInstallKind.DirectUrl,
            WebsiteUrl = "https://github.com/OpenDriver2/PsyCross",
            DirectDownloadUrl = "https://github.com/OpenDriver2/PsyCross/archive/refs/heads/master.zip",
            DirectFileName = "PsyCross-master.zip",
            ExpectedMarkerFiles = ["CMakeLists.txt"],
            EstimatedInstalledBytes = 25L * 1024 * 1024
        },
        new()
        {
            Id = "ps1-intake-codex",
            Scope = "ps1",
            Name = "PS1 Intake & Codex",
            Description = "Bundled ps1_exe_inspector.py, ps1_semantic_bootstrap.py, and ps1_codex.py.",
            CategoryTag = "BUNDLED",
            InstallKind = ToolchainInstallKind.Bundled,
            ExpectedMarkerFiles = ["ps1_exe_inspector.py"],
            HubFallbackSubpaths = [@"PlayStation 1\utilities\PS1_Intake"]
        },

        // === PS2 ===
        new()
        {
            Id = "ps2recomp",
            Scope = "ps2",
            Name = "PS2Recomp (Recompiler & Runtime)",
            Description = "Static EE R5900 recompiler, SDK analyzer, IOP interpreter, and C++ port runtime.",
            CategoryTag = "RECOMPILER",
            InstallKind = ToolchainInstallKind.DirectUrl,
            WebsiteUrl = "https://github.com/ran-j/PS2Recomp",
            DirectDownloadUrl = "https://github.com/ran-j/PS2Recomp/archive/refs/heads/main.zip",
            DirectFileName = "PS2Recomp-main.zip",
            ExpectedMarkerFiles = ["ps2_recomp.exe", "ps2_analyzer.exe", "CMakeLists.txt"],
            EstimatedInstalledBytes = 35L * 1024 * 1024
        },
        new()
        {
            Id = "ps2-chd",
            Scope = "ps2",
            Name = "PS2 CHD Tools (chd2iso / libchdr)",
            Description = "Bundled chd2iso.exe and chd_iso_peek.exe for lossless .chd/.iso disc inspection.",
            CategoryTag = "BUNDLED",
            InstallKind = ToolchainInstallKind.Bundled,
            ExpectedMarkerFiles = ["chd2iso.exe"],
            HubFallbackSubpaths = [@"PlayStation 2\utilities\PS2_CHD"]
        },
        new()
        {
            Id = "ps2-intake-macro",
            Scope = "ps2",
            Name = "PS2 Intake, Macro & Peripherals",
            Description = "Bundled ps2_decomp_bootstrap.py, ps2_macro_decompiler.py, and PS2_Peripherals.",
            CategoryTag = "BUNDLED",
            InstallKind = ToolchainInstallKind.Bundled,
            ExpectedMarkerFiles = ["ps2_decomp_bootstrap.py"],
            HubFallbackSubpaths = [@"PlayStation 2\utilities\PS2_Intake"]
        }
    ];
}
