using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace WinFloat.Core.Services;

/// <summary>Result of checking Gitee / GitHub Releases for a newer WinFloat package.</summary>
public sealed record UpdateCheckResult(
    bool Succeeded,
    bool HasUpdate,
    string CurrentVersion,
    string LatestVersion,
    string TagName,
    string? AssetName,
    string? DownloadUrl,
    string? FallbackDownloadUrl,
    long AssetSizeBytes,
    string SourceName,
    string? ReleasePageUrl,
    string? ErrorMessage = null);

/// <summary>
/// Checks Gitee (fast China mirror) and GitHub Releases (including Alpha/Beta prereleases) with automatic failover,
/// downloads the latest standalone zip, and applies an in-place replacement + restart via a detached PowerShell script.
/// </summary>
public sealed class GitHubUpdateService
{
    private const string GiteeReleasesApiUrl = "https://gitee.com/api/v5/repos/lyfZhixing/winfloat/releases?per_page=10&direction=desc";
    private const string GitHubReleasesApiUrl = "https://api.github.com/repos/lyfZhixing/winfloat/releases?per_page=10";

    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("WinFloat", "1.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return client;
    }

    /// <summary>Returns the current semantic version string (e.g. "0.1.0-alpha.8").</summary>
    public static string GetCurrentVersion()
    {
        var entry = Assembly.GetEntryAssembly() ?? typeof(GitHubUpdateService).Assembly;
        var infoAttr = entry.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoAttr))
        {
            int plusIdx = infoAttr.IndexOf('+');
            return (plusIdx > 0 ? infoAttr[..plusIdx] : infoAttr).TrimStart('v', 'V');
        }

        var v = entry.GetName().Version;
        return v is not null ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.1.0-alpha.1";
    }

    /// <summary>
    /// Queries Gitee and/or GitHub Releases according to <paramref name="updateSource"/> ("Auto", "Gitee", or "GitHub").
    /// In "Auto" mode, queries both concurrently, prefers Gitee for speed when versions match, and falls back on failure.
    /// </summary>
    public async Task<UpdateCheckResult> CheckForUpdateAsync(string? updateSource = "Auto", CancellationToken ct = default)
    {
        string current = GetCurrentVersion();
        string mode = NormalizeUpdateSource(updateSource);
        string giteeLabel = LocalizationService.Get("Update.Source.Gitee");

        ReleaseCandidate? giteeRel = null;
        string? giteeErr = null;
        ReleaseCandidate? githubRel = null;
        string? githubErr = null;

        if (mode == "Gitee")
        {
            (giteeRel, giteeErr) = await TryQueryProviderAsync(giteeLabel, GiteeReleasesApiUrl, ct);
        }
        else if (mode == "GitHub")
        {
            (githubRel, githubErr) = await TryQueryProviderAsync("GitHub", GitHubReleasesApiUrl, ct);
        }
        else
        {
            var giteeTask = TryQueryProviderAsync(giteeLabel, GiteeReleasesApiUrl, ct);
            var githubTask = TryQueryProviderAsync("GitHub", GitHubReleasesApiUrl, ct);
            await Task.WhenAll(giteeTask, githubTask);
            (giteeRel, giteeErr) = await giteeTask;
            (githubRel, githubErr) = await githubTask;
        }

        ReleaseCandidate? primary = null;
        ReleaseCandidate? fallback = null;

        if (giteeRel is not null && githubRel is not null)
        {
            int cmp = CompareSemVer(giteeRel.Version, githubRel.Version);
            if (cmp >= 0)
            {
                primary = giteeRel;
                fallback = cmp == 0 ? githubRel : null;
            }
            else
            {
                primary = githubRel;
                fallback = null;
            }
        }
        else if (giteeRel is not null)
        {
            primary = giteeRel;
        }
        else if (githubRel is not null)
        {
            primary = githubRel;
        }

        if (primary is null)
        {
            string noPkg = LocalizationService.Get("Update.Error.NoPackage");
            string errMsg = mode switch
            {
                "Gitee" => LocalizationService.Format("Update.Error.SingleSourceFailed", giteeLabel, giteeErr ?? noPkg),
                "GitHub" => LocalizationService.Format("Update.Error.SingleSourceFailed", "GitHub", githubErr ?? noPkg),
                _ => LocalizationService.Format("Update.Error.NoConnection", giteeErr ?? noPkg, githubErr ?? noPkg)
            };
            AppLog.Error($"CheckForUpdateAsync(mode={mode}) failed: {errMsg}");
            return new UpdateCheckResult(false, false, current, current, string.Empty, null, null, null, 0, string.Empty, null, errMsg);
        }

        bool hasUpdate = CompareSemVer(primary.Version, current) > 0;
        AppLog.Info($"Update check (mode={mode}): current={current}, latest={primary.Version} ({primary.SourceName}), hasUpdate={hasUpdate}, asset={primary.AssetName}");

        return new UpdateCheckResult(
            Succeeded: true,
            HasUpdate: hasUpdate,
            CurrentVersion: current,
            LatestVersion: primary.Version,
            TagName: primary.TagName,
            AssetName: primary.AssetName,
            DownloadUrl: primary.DownloadUrl,
            FallbackDownloadUrl: fallback?.DownloadUrl,
            AssetSizeBytes: primary.AssetSizeBytes,
            SourceName: primary.SourceName,
            ReleasePageUrl: primary.ReleasePageUrl);
    }

    public static string NormalizeUpdateSource(string? source)
    {
        if (string.Equals(source?.Trim(), "Gitee", StringComparison.OrdinalIgnoreCase)) return "Gitee";
        if (string.Equals(source?.Trim(), "GitHub", StringComparison.OrdinalIgnoreCase)) return "GitHub";
        return "Auto";
    }

    public async Task DownloadAndInstallAsync(
        UpdateCheckResult update,
        IProgress<double>? progress,
        Action requestAppExit,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(update.DownloadUrl))
        {
            throw new InvalidOperationException("No downloadable package URL found.");
        }

        string tempRoot = Path.Combine(Path.GetTempPath(), "WinFloatUpdate");
        string stageDir = Path.Combine(tempRoot, SanitizePathSegment(update.TagName));
        string zipPath = Path.Combine(stageDir, update.AssetName ?? "update.zip");
        string extractDir = Path.Combine(stageDir, "extracted");

        if (Directory.Exists(stageDir))
        {
            Directory.Delete(stageDir, recursive: true);
        }

        Directory.CreateDirectory(stageDir);

        try
        {
            await DownloadAndExtractAsync(update.DownloadUrl, zipPath, extractDir, update.AssetSizeBytes, progress, ct);
        }
        catch (Exception primaryEx) when (!ct.IsCancellationRequested && !string.IsNullOrWhiteSpace(update.FallbackDownloadUrl))
        {
            AppLog.Error($"Primary download/extract failed ({update.SourceName}), falling back to alternate mirror", primaryEx);
            if (Directory.Exists(extractDir))
            {
                Directory.Delete(extractDir, recursive: true);
            }
            if (File.Exists(zipPath))
            {
                File.Delete(zipPath);
            }
            progress?.Report(0.0);
            await DownloadAndExtractAsync(update.FallbackDownloadUrl!, zipPath, extractDir, update.AssetSizeBytes, progress, ct);
        }

        // Locate directory containing WinFloat.App.exe (handles both flat zip and single-folder zip).
        string sourceDir = LocateExtractedAppDir(extractDir)
            ?? throw new InvalidOperationException(LocalizationService.Get("Update.Error.MissingExe"));

        string installDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string scriptPath = Path.Combine(tempRoot, "apply_update.ps1");
        int currentPid = Environment.ProcessId;

        string script = $$"""
            param()
            $ErrorActionPreference = 'SilentlyContinue'
            $targetPid = {{currentPid}}
            $src = '{{EscapePsSingleQuote(sourceDir)}}'
            $dst = '{{EscapePsSingleQuote(installDir)}}'
            $stage = '{{EscapePsSingleQuote(stageDir)}}'

            try { Wait-Process -Id $targetPid -Timeout 10 } catch {}
            if (Get-Process -Id $targetPid -ErrorAction SilentlyContinue) {
                try { Stop-Process -Id $targetPid -Force -ErrorAction SilentlyContinue } catch {}
                Start-Sleep -Milliseconds 500
            }
            Start-Sleep -Milliseconds 300

            for ($attempt = 1; $attempt -le 8; $attempt++) {
                try {
                    Copy-Item -Path (Join-Path $src '*') -Destination $dst -Recurse -Force -ErrorAction Stop
                    break
                } catch {
                    Start-Sleep -Milliseconds 500
                }
            }

            $exe = Join-Path $dst 'WinFloat.App.exe'
            if (Test-Path $exe) {
                Start-Process -FilePath $exe -WorkingDirectory $dst
            }

            Remove-Item -Path $stage -Recurse -Force -ErrorAction SilentlyContinue
            """;

        await File.WriteAllTextAsync(scriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), ct);
        progress?.Report(1.0);

        AppLog.Info($"Launching updater script {scriptPath} to replace {installDir}");
        Process.Start(new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true
        });

        requestAppExit();
    }

    private static async Task DownloadAndExtractAsync(
        string url,
        string zipPath,
        string extractDir,
        long expectedBytes,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        await DownloadFileAsync(url, zipPath, expectedBytes, progress, ct);
        progress?.Report(0.96);

        await Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            ZipFile.ExtractToDirectory(zipPath, extractDir, overwriteFiles: true);
            if (LocateExtractedAppDir(extractDir) is null)
            {
                throw new InvalidOperationException(LocalizationService.Get("Update.Error.MissingExe"));
            }
        }, ct);
    }

    private static string? LocateExtractedAppDir(string extractDir)
    {
        if (File.Exists(Path.Combine(extractDir, "WinFloat.App.exe")))
        {
            return extractDir;
        }

        var foundExe = Directory.GetFiles(extractDir, "WinFloat.App.exe", SearchOption.AllDirectories).FirstOrDefault();
        return foundExe is not null ? Path.GetDirectoryName(foundExe) : null;
    }

    private static async Task<(ReleaseCandidate? Candidate, string? Error)> TryQueryProviderAsync(
        string sourceName,
        string apiUrl,
        CancellationToken ct)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));

            using var response = await Http.GetAsync(apiUrl, timeoutCts.Token);
            if (!response.IsSuccessStatusCode)
            {
                return (null, $"HTTP {(int)response.StatusCode}");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(timeoutCts.Token);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: timeoutCts.Token);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return (null, LocalizationService.Get("Update.Error.InvalidResponse"));
            }

            ReleaseCandidate? newest = null;
            foreach (var rel in doc.RootElement.EnumerateArray())
            {
                if (rel.TryGetProperty("draft", out var draftProp) && draftProp.ValueKind == JsonValueKind.True)
                {
                    continue;
                }

                string tag = rel.TryGetProperty("tag_name", out var tagProp) ? (tagProp.GetString() ?? string.Empty) : string.Empty;
                if (string.IsNullOrWhiteSpace(tag))
                {
                    continue;
                }

                string version = tag.TrimStart('v', 'V');
                string? htmlUrl = rel.TryGetProperty("html_url", out var htmlProp) ? htmlProp.GetString() : null;

                string? bestName = null;
                string? bestUrl = null;
                long bestSize = 0;

                if (rel.TryGetProperty("assets", out var assetsProp) && assetsProp.ValueKind == JsonValueKind.Array)
                {
                    foreach (var asset in assetsProp.EnumerateArray())
                    {
                        string name = asset.TryGetProperty("name", out var nProp) ? (nProp.GetString() ?? string.Empty) : string.Empty;
                        string url = asset.TryGetProperty("browser_download_url", out var uProp) ? (uProp.GetString() ?? string.Empty) : string.Empty;
                        long size = asset.TryGetProperty("size", out var sProp) && sProp.ValueKind == JsonValueKind.Number ? sProp.GetInt64() : 0;

                        if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(url))
                        {
                            continue;
                        }

                        // Ignore auto-generated source archives (e.g. Gitee's "v0.1.0-alpha.18.zip" before
                        // the standalone binary asset finishes uploading).
                        bool isReleasePackage = name.Contains("winfloat", StringComparison.OrdinalIgnoreCase)
                            && (name.Contains("standalone", StringComparison.OrdinalIgnoreCase)
                                || name.Contains("win-x64", StringComparison.OrdinalIgnoreCase)
                                || name.Contains("win-arm64", StringComparison.OrdinalIgnoreCase));
                        if (!isReleasePackage)
                        {
                            continue;
                        }

                        if (bestUrl is null || name.Contains("standalone", StringComparison.OrdinalIgnoreCase))
                        {
                            bestName = name;
                            bestUrl = url;
                            bestSize = size;
                            if (name.Contains("standalone", StringComparison.OrdinalIgnoreCase))
                            {
                                break;
                            }
                        }
                    }
                }

                if (bestUrl is null)
                {
                    continue;
                }

                var candidate = new ReleaseCandidate(version, tag, bestName!, bestUrl, bestSize, sourceName, htmlUrl);
                if (newest is null || CompareSemVer(candidate.Version, newest.Version) > 0)
                {
                    newest = candidate;
                }
            }

            return (newest, newest is null ? LocalizationService.Get("Update.Error.NoZip") : null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (null, LocalizationService.Get("Update.Error.Timeout"));
        }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }
    }

    private static async Task DownloadFileAsync(
        string url,
        string zipPath,
        long expectedBytes,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        AppLog.Info($"Downloading update from {url} -> {zipPath}");
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        long? totalBytes = response.Content.Headers.ContentLength ?? (expectedBytes > 0 ? expectedBytes : null);

        await using var src = await response.Content.ReadAsStreamAsync(ct);
        await using var dst = File.Create(zipPath);

        var buffer = new byte[81920];
        long readTotal = 0;
        int bytesRead;
        while ((bytesRead = await src.ReadAsync(buffer, ct)) > 0)
        {
            await dst.WriteAsync(buffer.AsMemory(0, bytesRead), ct);
            readTotal += bytesRead;
            if (totalBytes is > 0)
            {
                progress?.Report(Math.Clamp((double)readTotal / totalBytes.Value, 0.0, 0.95));
            }
        }
    }

    /// <summary>Compares semantic versions such as "0.1.0-alpha.8" vs "0.1.0-alpha.7" or "0.1.0".</summary>
    public static int CompareSemVer(string a, string b)
    {
        var (coreA, preA) = SplitSemVer(a);
        var (coreB, preB) = SplitSemVer(b);

        for (int i = 0; i < Math.Max(coreA.Length, coreB.Length); i++)
        {
            int va = i < coreA.Length ? coreA[i] : 0;
            int vb = i < coreB.Length ? coreB[i] : 0;
            if (va != vb)
            {
                return va.CompareTo(vb);
            }
        }

        if (string.IsNullOrEmpty(preA) && string.IsNullOrEmpty(preB)) return 0;
        if (string.IsNullOrEmpty(preA)) return 1;
        if (string.IsNullOrEmpty(preB)) return -1;

        var partsA = preA.Split('.', StringSplitOptions.RemoveEmptyEntries);
        var partsB = preB.Split('.', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < Math.Max(partsA.Length, partsB.Length); i++)
        {
            if (i >= partsA.Length) return -1;
            if (i >= partsB.Length) return 1;

            bool numA = int.TryParse(partsA[i], out int ia);
            bool numB = int.TryParse(partsB[i], out int ib);
            int cmp = (numA && numB)
                ? ia.CompareTo(ib)
                : string.Compare(partsA[i], partsB[i], StringComparison.OrdinalIgnoreCase);
            if (cmp != 0)
            {
                return cmp;
            }
        }

        return 0;
    }

    private static (int[] Core, string Pre) SplitSemVer(string raw)
    {
        string cleaned = raw.Trim().TrimStart('v', 'V');
        int dashIdx = cleaned.IndexOf('-');
        string corePart = dashIdx >= 0 ? cleaned[..dashIdx] : cleaned;
        string prePart = dashIdx >= 0 ? cleaned[(dashIdx + 1)..] : string.Empty;

        int[] core = corePart
            .Split('.', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => int.TryParse(p, out int n) ? n : 0)
            .ToArray();

        return (core, prePart);
    }

    private static string SanitizePathSegment(string input)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(input.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }

    private static string EscapePsSingleQuote(string value) => value.Replace("'", "''");

    private sealed record ReleaseCandidate(
        string Version,
        string TagName,
        string AssetName,
        string DownloadUrl,
        long AssetSizeBytes,
        string SourceName,
        string? ReleasePageUrl);
}
