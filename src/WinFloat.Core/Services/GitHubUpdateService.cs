using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace WinFloat.Core.Services;

/// <summary>Result of checking GitHub Releases for a newer WinFloat package.</summary>
public sealed record UpdateCheckResult(
    bool Succeeded,
    bool HasUpdate,
    string CurrentVersion,
    string LatestVersion,
    string TagName,
    string? AssetName,
    string? DownloadUrl,
    long AssetSizeBytes,
    string? ReleasePageUrl,
    string? ErrorMessage = null);

/// <summary>
/// Checks GitHub Releases (including Alpha/Beta prereleases), downloads the latest standalone zip,
/// and applies an in-place replacement + restart via a detached PowerShell updater script.
/// </summary>
public sealed class GitHubUpdateService
{
    private const string ReleasesApiUrl = "https://api.github.com/repos/lyfZhixing/winfloat/releases?per_page=10";

    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("WinFloat", "1.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    /// <summary>Returns the current semantic version string (e.g. "0.1.0-alpha.3").</summary>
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

    public async Task<UpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default)
    {
        string current = GetCurrentVersion();
        try
        {
            using var response = await Http.GetAsync(ReleasesApiUrl, ct);
            if (!response.IsSuccessStatusCode)
            {
                string msg = (int)response.StatusCode == 403
                    ? "GitHub API 请求频率受限，请稍后再试。"
                    : $"检查更新失败 (HTTP {(int)response.StatusCode})。";
                AppLog.Error($"CheckForUpdateAsync HTTP {(int)response.StatusCode}");
                return new UpdateCheckResult(false, false, current, current, string.Empty, null, null, 0, null, msg);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return new UpdateCheckResult(false, false, current, current, string.Empty, null, null, 0, null, "无法解析 GitHub Release 数据。");
            }

            foreach (var rel in doc.RootElement.EnumerateArray())
            {
                if (rel.TryGetProperty("draft", out var draftProp) && draftProp.GetBoolean())
                {
                    continue;
                }

                string tag = rel.TryGetProperty("tag_name", out var tagProp) ? (tagProp.GetString() ?? string.Empty) : string.Empty;
                if (string.IsNullOrWhiteSpace(tag))
                {
                    continue;
                }

                string latestVersion = tag.TrimStart('v', 'V');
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
                        long size = asset.TryGetProperty("size", out var sProp) ? sProp.GetInt64() : 0;

                        if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(url))
                        {
                            continue;
                        }

                        // Prefer standalone zip over framework-dependent zip.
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

                bool hasUpdate = CompareSemVer(latestVersion, current) > 0;
                AppLog.Info($"Update check: current={current}, latest={latestVersion}, hasUpdate={hasUpdate}, asset={bestName}");
                return new UpdateCheckResult(true, hasUpdate, current, latestVersion, tag, bestName, bestUrl, bestSize, htmlUrl);
            }

            return new UpdateCheckResult(true, false, current, current, string.Empty, null, null, 0, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLog.Error("CheckForUpdateAsync failed", ex);
            return new UpdateCheckResult(false, false, current, current, string.Empty, null, null, 0, null, $"网络错误：{ex.Message}");
        }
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

        AppLog.Info($"Downloading update from {update.DownloadUrl} -> {zipPath}");
        using (var response = await Http.GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            response.EnsureSuccessStatusCode();
            long? totalBytes = response.Content.Headers.ContentLength ?? (update.AssetSizeBytes > 0 ? update.AssetSizeBytes : null);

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

        progress?.Report(0.96);
        ZipFile.ExtractToDirectory(zipPath, extractDir, overwriteFiles: true);

        // Locate directory containing WinFloat.App.exe (handles both flat zip and single-folder zip).
        string sourceDir = extractDir;
        if (!File.Exists(Path.Combine(sourceDir, "WinFloat.App.exe")))
        {
            var foundExe = Directory.GetFiles(extractDir, "WinFloat.App.exe", SearchOption.AllDirectories).FirstOrDefault();
            if (foundExe is null)
            {
                throw new InvalidOperationException("更新包中未找到 WinFloat.App.exe。");
            }

            sourceDir = Path.GetDirectoryName(foundExe)!;
        }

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

            try { Wait-Process -Id $targetPid -Timeout 15 } catch {}
            Start-Sleep -Milliseconds 400

            for ($attempt = 1; $attempt -le 5; $attempt++) {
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

    /// <summary>Compares semantic versions such as "0.1.0-alpha.3" vs "0.1.0-alpha.2" or "0.1.0".</summary>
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

        // Stable release > prerelease of same core version.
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
}
