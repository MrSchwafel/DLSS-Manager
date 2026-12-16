using static DLSSManager.Core.LocalizationService;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DLSSManager.Core;

public enum ReleaseChannel { Stable, Beta }

public sealed record ReleaseCandidate(
    string Tag,
    bool Draft,
    bool Prerelease,
    string? PackageName = null,
    Uri? PackageUrl = null,
    long? PackageSize = null,
    string? PackageDigest = null,
    Uri? ChecksumUrl = null,
    Uri? ReleasePageUrl = null)
{
    public bool HasDownloadablePackage => PackageName is not null && PackageUrl is not null && PackageSize is > 0;
}

public sealed record AppUpdateProgress(long DownloadedBytes, long? TotalBytes, int? Percent);

public sealed record StagedAppUpdate(
    string Tag,
    string StagingDirectory,
    string StagedExecutablePath,
    string ExecutableSha256,
    string[] SupportFiles);

public static partial class UpdateService
{
    private const string Repository = "MrSchwafel/DLSS-Manager";
    private const long MaxPackageBytes = 512L * 1024 * 1024;
    private const long MaxSupportFileBytes = 2L * 1024 * 1024;
    private sealed record ReleaseManifest(string? format, string? version, string? executable);

    [GeneratedRegex(@"\Av?(?<number>[0-9]+\.[0-9]+\.[0-9]+(?:\.[0-9]+)?)(?:-(?<type>beta|rc)(?:\.(?<sequence>[0-9]+))?)?\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReleaseTag();

    private static (Version Number, int Rank, long Sequence)? Parse(string tag)
    {
        var match = ReleaseTag().Match(tag);
        if (!match.Success || DllVersionService.Parse(match.Groups["number"].Value) is not { } number)
            return null;

        var rank = match.Groups["type"].Value.ToLowerInvariant() switch
        {
            "beta" => 0,
            "rc" => 1,
            _ => 2
        };
        long sequence = 0;
        if (match.Groups["sequence"].Success && !long.TryParse(match.Groups["sequence"].Value,
                NumberStyles.None, CultureInfo.InvariantCulture, out sequence))
            return null;
        return (number, rank, sequence);
    }

    public static async Task<ReleaseCandidate?> CheckManagerAsync(HttpClient client, string installed,
        ReleaseChannel channel, CancellationToken token = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var releases = new List<ReleaseCandidate>();
        for (var page = 1; page <= 20; page++)
        {
            var uri = new Uri($"https://api.github.com/repos/MrSchwafel/DLSS-Manager/releases?per_page=100&page={page}");
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("DLSSManager-CSharp");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await client.SendAsync(request, timeout.Token).ConfigureAwait(false);
            if (response.RequestMessage?.RequestUri != uri)
                throw new IOException(GetText("UpdateService.UnexpectedRedirectInTheGitHubRequest"));
            if (response.StatusCode == HttpStatusCode.TooManyRequests ||
                (response.StatusCode == HttpStatusCode.Forbidden &&
                 response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) && remaining.Contains("0")))
            {
                var retry = response.Headers.RetryAfter?.ToString();
                throw new IOException(retry is null ? GetText("ModDownloadService.GitHubRateLimitReachedTryAgainLater") :
                    GetText("UpdateService.GitHubRateLimitReachedRetryAfter", retry));
            }
            response.EnsureSuccessStatusCode();
            await using var source = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(source, cancellationToken: timeout.Token).ConfigureAwait(false);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() > 100)
                throw new IOException(GetText("UpdateService.GitHubReturnedAnInvalidReleaseList"));

            foreach (var item in root.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object ||
                    !item.TryGetProperty("tag_name", out var tag) || tag.ValueKind != JsonValueKind.String ||
                    !item.TryGetProperty("draft", out var draft) || draft.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                    !item.TryGetProperty("prerelease", out var preview) || preview.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    continue;
                var tagName = tag.GetString()!;
                releases.Add(ParseCandidate(item, tagName, draft.GetBoolean(), preview.GetBoolean()));
            }

            if (root.GetArrayLength() < 100) return SelectUpdate(installed, channel, releases);
        }

        throw new IOException(GetText("UpdateService.CouldNotParseTheCompleteGitHubRelease"));
    }

    public static ReleaseCandidate? SelectUpdate(string installed, ReleaseChannel channel, IEnumerable<ReleaseCandidate> releases)
    {
        var current = Parse(installed) ?? throw new ArgumentException(GetText("UpdateService.TheInstalledReleaseVersionIsInvalid"), nameof(installed));
        ReleaseCandidate? selected = null;
        foreach (var release in releases)
        {
            if (release.Draft || Parse(release.Tag) is not { } version || release.Prerelease != (version.Rank < 2) ||
                (channel == ReleaseChannel.Stable && release.Prerelease) || version.CompareTo(current) <= 0)
                continue;

            current = version;
            selected = release;
        }
        return selected;
    }

    private static ReleaseCandidate ParseCandidate(JsonElement item, string tag, bool draft, bool prerelease)
    {
        Uri? releasePage = null;
        if (item.TryGetProperty("html_url", out var htmlProp) && htmlProp.ValueKind == JsonValueKind.String &&
            Uri.TryCreate(htmlProp.GetString(), UriKind.Absolute, out var htmlUri) &&
            htmlUri.Scheme == Uri.UriSchemeHttps && htmlUri.IdnHost.Equals("github.com", StringComparison.OrdinalIgnoreCase))
            releasePage = htmlUri;

        string? packageName = null;
        Uri? packageUrl = null;
        long? packageSize = null;
        string? packageDigest = null;
        Uri? checksumUrl = null;

        var version = tag.TrimStart('v', 'V');
        var expectedZip = $"DLSS-Manager-CSharp-win-x64-{version}.zip";
        var expectedSha = expectedZip + ".sha256";
        var expectedZipUrl = $"https://github.com/{Repository}/releases/download/{Uri.EscapeDataString(tag)}/{Uri.EscapeDataString(expectedZip)}";
        var expectedShaUrl = $"https://github.com/{Repository}/releases/download/{Uri.EscapeDataString(tag)}/{Uri.EscapeDataString(expectedSha)}";

        if (item.TryGetProperty("assets", out var assetsProp) && assetsProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assetsProp.EnumerateArray())
            {
                if (asset.ValueKind != JsonValueKind.Object ||
                    !asset.TryGetProperty("name", out var nameProp) || nameProp.ValueKind != JsonValueKind.String ||
                    !asset.TryGetProperty("browser_download_url", out var urlProp) || urlProp.ValueKind != JsonValueKind.String ||
                    !asset.TryGetProperty("size", out var sizeProp) || !sizeProp.TryGetInt64(out var size))
                    continue;

                var name = nameProp.GetString()!;
                var url = urlProp.GetString()!;
                if (name.Equals(expectedZip, StringComparison.Ordinal) &&
                    url.Equals(expectedZipUrl, StringComparison.Ordinal) &&
                    size is > 0 and <= MaxPackageBytes)
                {
                    packageName = name;
                    packageUrl = new Uri(url);
                    packageSize = size;
                    if (asset.TryGetProperty("digest", out var digestProp) && digestProp.ValueKind == JsonValueKind.String &&
                        digestProp.GetString() is { Length: 71 } digest &&
                        digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) &&
                        digest[7..].All(Uri.IsHexDigit))
                        packageDigest = digest[7..].ToUpperInvariant();
                }
                else if (name.Equals(expectedSha, StringComparison.Ordinal) &&
                         url.Equals(expectedShaUrl, StringComparison.Ordinal) &&
                         size is > 0 and <= 4096)
                {
                    checksumUrl = new Uri(url);
                }
            }
        }

        return new(tag, draft, prerelease, packageName, packageUrl, packageSize, packageDigest, checksumUrl, releasePage);
    }

    public static async Task<StagedAppUpdate> DownloadAndStageUpdateAsync(
        HttpClient client,
        ReleaseCandidate release,
        string stagingRoot,
        IProgress<AppUpdateProgress>? progress = null,
        CancellationToken token = default)
    {
        if (!release.HasDownloadablePackage || release.PackageSize is not (> 0 and <= MaxPackageBytes))
            throw new IOException(GetText("AppUpdate.NoDownloadableReleasePackageFound", release.Tag));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        var ct = timeout.Token;

        var expectedSha = await ResolvePackageSha256Async(client, release, ct).ConfigureAwait(false);
        var root = SafePaths.Root(stagingRoot);
        Directory.CreateDirectory(root);
        var stagingDir = SafePaths.Child(root, "update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingDir);
        var zipPath = SafePaths.Child(stagingDir, "package.zip");
        var extractDir = SafePaths.Child(stagingDir, "files");
        Directory.CreateDirectory(extractDir);

        try
        {
            await DownloadFileAsync(client, release.PackageUrl!, zipPath, release.PackageSize.Value, progress, ct).ConfigureAwait(false);
            if (!StringComparer.OrdinalIgnoreCase.Equals(DurableFiles.Hash(zipPath, ct), expectedSha))
                throw new IOException(GetText("AppUpdate.PackageShaVerificationFailed"));

            var (exePath, exeSha, supportFiles) = ExtractAndVerifyPackage(zipPath, extractDir, release.Tag, ct);
            File.Delete(zipPath);
            return new(release.Tag, stagingDir, exePath, exeSha, supportFiles);
        }
        catch
        {
            SafePaths.DeleteDirectory(stagingDir);
            throw;
        }
    }

    public static void ApplyStagedUpdate(StagedAppUpdate staged, string currentExecutablePath)
    {
        if (string.IsNullOrWhiteSpace(currentExecutablePath) || !Path.IsPathFullyQualified(currentExecutablePath) ||
            !currentExecutablePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(currentExecutablePath).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
            throw new IOException(GetText("AppUpdate.SelfUpdateRequiresPublishedExecutable"));

        var targetExe = Path.GetFullPath(currentExecutablePath);
        SafePaths.RejectLinks(targetExe);
        if (!File.Exists(targetExe))
            throw new IOException(GetText("AppUpdate.SelfUpdateRequiresPublishedExecutable"));

        var targetDir = Path.GetDirectoryName(targetExe)!;
        if (!StringComparer.OrdinalIgnoreCase.Equals(DurableFiles.Hash(staged.StagedExecutablePath), staged.ExecutableSha256))
            throw new IOException(GetText("AppUpdate.StagedExecutableChanged"));

        var tempExe = SafePaths.Child(targetDir, $"{Path.GetFileName(targetExe)}.update-{Guid.NewGuid():N}.tmp");
        var backupExe = SafePaths.Child(targetDir, $"{Path.GetFileName(targetExe)}.previous-{Guid.NewGuid():N}.old");
        var movedCurrent = false;
        try
        {
            DurableFiles.Copy(staged.StagedExecutablePath, tempExe);
            if (!StringComparer.OrdinalIgnoreCase.Equals(DurableFiles.Hash(tempExe), staged.ExecutableSha256))
                throw new IOException(GetText("AppUpdate.StagedExecutableChanged"));

            SafePaths.ClearReadOnly(targetExe);
            File.Move(targetExe, backupExe);
            movedCurrent = true;
            File.Move(tempExe, targetExe);

            if (staged.SupportFiles.Length > 0)
            {
                var iniDefaultsTarget = SafePaths.Child(targetDir, "IniDefaults");
                Directory.CreateDirectory(iniDefaultsTarget);
                foreach (var support in staged.SupportFiles)
                {
                    if (!File.Exists(support)) continue;
                    var dest = SafePaths.Child(iniDefaultsTarget, Path.GetFileName(support));
                    SafePaths.ClearReadOnly(dest);
                    File.Copy(support, dest, overwrite: true);
                }
            }
        }
        catch
        {
            if (movedCurrent && !File.Exists(targetExe) && File.Exists(backupExe))
            {
                try { File.Move(backupExe, targetExe); } catch { }
            }
            try { if (File.Exists(tempExe)) File.Delete(tempExe); } catch { }
            throw;
        }
        finally
        {
            try { SafePaths.DeleteDirectory(staged.StagingDirectory); } catch { }
        }
    }

    public static void CleanupPreviousBinaries(string? currentExecutablePath, string? stagingRoot = null)
    {
        if (!string.IsNullOrWhiteSpace(currentExecutablePath) && Path.IsPathFullyQualified(currentExecutablePath))
        {
            var dir = Path.GetDirectoryName(currentExecutablePath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                foreach (var pattern in new[] { "*.previous-*.old", "*.update-*.tmp" })
                {
                    try
                    {
                        foreach (var file in Directory.EnumerateFiles(dir, pattern))
                        {
                            try
                            {
                                SafePaths.ClearReadOnly(file);
                                File.Delete(file);
                            }
                            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                        }
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(stagingRoot) && Directory.Exists(stagingRoot))
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(stagingRoot, "update-*"))
                {
                    try { SafePaths.DeleteDirectory(dir); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private static async Task<string> ResolvePackageSha256Async(HttpClient client, ReleaseCandidate release, CancellationToken token)
    {
        if (release.PackageDigest is { Length: 64 } digest && digest.All(Uri.IsHexDigit))
            return digest.ToUpperInvariant();

        if (release.ChecksumUrl is null)
            throw new IOException(GetText("AppUpdate.NoShaChecksumAvailable"));

        var text = await ReadSmallTextAsync(client, release.ChecksumUrl, token).ConfigureAwait(false);
        var parts = text.Trim().Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 1 && parts[0].Length == 64 && parts[0].All(Uri.IsHexDigit) &&
            (parts.Length == 1 || parts[^1].Equals(release.PackageName, StringComparison.Ordinal)))
            return parts[0].ToUpperInvariant();

        throw new IOException(GetText("AppUpdate.NoShaChecksumAvailable"));
    }

    private static async Task<string> ReadSmallTextAsync(HttpClient client, Uri source, CancellationToken token)
    {
        using var response = await SendGetWithAssetRedirectAsync(client, source, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
    }

    private static async Task DownloadFileAsync(
        HttpClient client,
        Uri source,
        string destination,
        long expectedSize,
        IProgress<AppUpdateProgress>? progress,
        CancellationToken token)
    {
        using var response = await SendGetWithAssetRedirectAsync(client, source, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is { } contentLength && contentLength != expectedSize)
            throw new IOException(GetText("AppUpdate.PackageSizeMismatch"));

        await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await using var output = File.Open(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var buffer = new byte[64 * 1024];
        long total = 0;
        var lastReportedPercent = -1;
        progress?.Report(new(0, expectedSize, 0));
        int count;
        while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
        {
            total += count;
            if (total > expectedSize)
                throw new IOException(GetText("AppUpdate.PackageSizeMismatch"));
            await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            var percent = (int)Math.Clamp(total * 100L / expectedSize, 0, 100);
            if (percent != lastReportedPercent)
            {
                lastReportedPercent = percent;
                progress?.Report(new(total, expectedSize, percent));
            }
        }
        if (total != expectedSize)
            throw new IOException(GetText("AppUpdate.PackageDownloadIncomplete"));
        output.Flush(flushToDisk: true);
    }

    private static async Task<HttpResponseMessage> SendGetWithAssetRedirectAsync(HttpClient client, Uri source, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, source);
        request.Headers.UserAgent.ParseAdd("DLSSManager-CSharp");
        var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or
                HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect &&
            response.Headers.Location is { IsAbsoluteUri: true } redirect &&
            IsReleaseAssetUri(redirect))
        {
            response.Dispose();
            using var redirectedRequest = new HttpRequestMessage(HttpMethod.Get, redirect);
            redirectedRequest.Headers.UserAgent.ParseAdd("DLSSManager-CSharp");
            var redirected = await client.SendAsync(redirectedRequest, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (redirected.RequestMessage?.RequestUri is not { } final || !IsReleaseAssetUri(final))
            {
                redirected.Dispose();
                throw new IOException(GetText("UpdateService.UnexpectedRedirectInTheGitHubRequest"));
            }
            return redirected;
        }
        if (response.RequestMessage?.RequestUri is not { } directFinal || (directFinal != source && !IsReleaseAssetUri(directFinal)))
        {
            response.Dispose();
            throw new IOException(GetText("UpdateService.UnexpectedRedirectInTheGitHubRequest"));
        }
        return response;
    }

    private static bool IsReleaseAssetUri(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        uri.IdnHost is "release-assets.githubusercontent.com" or "objects.githubusercontent.com";

    private static (string ExePath, string ExeSha256, string[] SupportFiles) ExtractAndVerifyPackage(
        string zipPath, string extractDir, string expectedTag, CancellationToken token)
    {
        using var stream = File.Open(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        if (zip.Entries.Count > 64)
            throw new IOException(GetText("AppUpdate.InvalidReleasePackage"));

        var expectedVersion = expectedTag.TrimStart('v', 'V');
        var manifestEntry = zip.Entries.SingleOrDefault(e =>
            e.FullName.Replace('\\', '/').Equals("dlss-manager-release.json", StringComparison.Ordinal))
            ?? throw new IOException(GetText("AppUpdate.InvalidReleasePackage"));
        if (manifestEntry.Length is <= 0 or > 64 * 1024)
            throw new IOException(GetText("AppUpdate.InvalidReleasePackage"));

        ReleaseManifest? manifest;
        using (var manifestStream = manifestEntry.Open())
            manifest = JsonSerializer.Deserialize<ReleaseManifest>(manifestStream);
        if (manifest is not { format: "dlss-manager-csharp-win-x64-v1", executable: "DLSSManager.App.exe" } ||
            !StringComparer.Ordinal.Equals(manifest.version, expectedVersion))
            throw new IOException(GetText("AppUpdate.InvalidReleasePackage"));

        var exeEntry = zip.Entries.SingleOrDefault(e =>
            e.FullName.Replace('\\', '/').Equals("DLSSManager.App.exe", StringComparison.Ordinal))
            ?? throw new IOException(GetText("AppUpdate.InvalidReleasePackage"));
        if (exeEntry.Length is <= 0 or > MaxPackageBytes)
            throw new IOException(GetText("AppUpdate.InvalidReleasePackage"));

        var exePath = SafePaths.Child(extractDir, "DLSSManager.App.exe");
        ExtractEntry(exeEntry, exePath, MaxPackageBytes, token);
        VerifyX64Executable(exePath);
        var exeSha = DurableFiles.Hash(exePath, token)
            ?? throw new IOException(GetText("AppUpdate.InvalidReleasePackage"));

        var supportFiles = new List<string>();
        foreach (var entry in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            var normalized = entry.FullName.Replace('\\', '/');
            if (!normalized.StartsWith("IniDefaults/", StringComparison.Ordinal) ||
                !normalized.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ||
                entry.Name.Length == 0)
                continue;
            var dest = SafePaths.Child(extractDir, normalized);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            ExtractEntry(entry, dest, MaxSupportFileBytes, token);
            supportFiles.Add(dest);
        }

        return (exePath, exeSha, supportFiles.ToArray());
    }

    private static void ExtractEntry(ZipArchiveEntry entry, string destination, long maxBytes, CancellationToken token)
    {
        using var input = entry.Open();
        using var output = File.Open(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var buffer = new byte[64 * 1024];
        long total = 0;
        int count;
        while ((count = input.Read(buffer, 0, buffer.Length)) != 0)
        {
            token.ThrowIfCancellationRequested();
            total += count;
            if (total > maxBytes)
                throw new IOException(GetText("AppUpdate.InvalidReleasePackage"));
            output.Write(buffer, 0, count);
        }
        output.Flush(flushToDisk: true);
    }

    private static void VerifyX64Executable(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var pe = new PEReader(stream);
        var headers = pe.PEHeaders;
        if (headers.PEHeader is null ||
            headers.CoffHeader.Machine != Machine.Amd64 ||
            headers.CoffHeader.Characteristics.HasFlag(Characteristics.Dll))
            throw new IOException(GetText("AppUpdate.InvalidReleasePackage"));
    }
}
