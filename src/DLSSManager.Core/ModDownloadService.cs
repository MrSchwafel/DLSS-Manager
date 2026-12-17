using static DLSSManager.Core.LocalizationService;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DLSSManager.Core;

public sealed record DownloadedMod(string Tag, string Directory, string[] Proxies);
public sealed record DownloadProgress(long BytesTransferred, long TotalBytes, string Phase);

public sealed partial class ModDownloadService(HttpClient client, string cacheDirectory)
{
    private const string Repository = "sdli1995/dlssg_for_sm86";
    private const long MaxBytes = 512L * 1024 * 1024;
    internal const string ExtractedManifestName = ".package-manifest.json";
    private sealed record Release(string tag_name, bool draft, bool prerelease, Asset[] assets);
    private sealed record CachedRelease(string Tag, string Hash);
    private sealed record Asset(string name, long size, string? digest, string browser_download_url);
    internal sealed record ExtractedFileEntry(string RelativePath, string Sha256, long Size, DateTime ModifiedUtc);
    internal sealed record ExtractedPackageManifest(string Tag, string ArchiveHash, long ArchiveSize, DateTime ArchiveModifiedUtc,
        string[] Proxies, ExtractedFileEntry[] Files);

    public readonly record struct ModReleaseVersion(Version Core, int PatchStage, int PatchNumber) : IComparable<ModReleaseVersion>
    {
        public int CompareTo(ModReleaseVersion other)
        {
            var core = Core.CompareTo(other.Core);
            if (core != 0) return core;
            var stage = PatchStage.CompareTo(other.PatchStage);
            return stage != 0 ? stage : PatchNumber.CompareTo(other.PatchNumber);
        }
    }

    [GeneratedRegex(@"\A[vV]?(?<core>[0-9]+\.[0-9]+(?:\.[0-9]+){0,2})(?:-(?<kind>bugfix|hotfix|patch|fix)[._-]?(?<seq>[0-9]{0,6}))?\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StableReleaseTag();

    public static ModReleaseVersion? ParseStableTag(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var match = StableReleaseTag().Match(tag.Trim());
        if (!match.Success || DllVersionService.Parse(match.Groups["core"].Value) is not { } core)
            return null;
        if (!match.Groups["kind"].Success)
            return new(core, 0, 0);
        var seqGroup = match.Groups["seq"].Value;
        if (seqGroup.Length == 0)
            return new(core, 1, 0);
        return int.TryParse(seqGroup, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            ? new(core, 1, number)
            : null;
    }

    public static bool IsUpgrade(string? installedTag, string? candidateTag) =>
        ParseStableTag(installedTag) is { } current &&
        ParseStableTag(candidateTag) is { } available &&
        available.CompareTo(current) > 0;

    public Task<DownloadedMod> GetLatestAsync(CancellationToken token = default) =>
        GetLatestAsync(progress: null, token);

    public async Task<DownloadedMod> GetLatestAsync(IProgress<DownloadProgress>? progress, CancellationToken token = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        token = timeout.Token;
        var uri = new Uri($"https://api.github.com/repos/{Repository}/releases/latest");
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("DLSSManager-CSharp");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.TooManyRequests ||
            (response.StatusCode == HttpStatusCode.Forbidden &&
             response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) && remaining.Contains("0")))
            throw new IOException(GetText("ModDownloadService.GitHubRateLimitReachedTryAgainLater"));
        response.EnsureSuccessStatusCode();
        if (response.RequestMessage?.RequestUri != uri)
            throw new IOException(GetText("ModDownloadService.UnexpectedRedirectWhileLookingUpTheSM86"));

        var release = await response.Content.ReadFromJsonAsync<Release>(cancellationToken: token).ConfigureAwait(false);
        if (release is not { tag_name: { } rawTag, assets: { } releaseAssets } || release.draft || release.prerelease ||
            ParseStableTag(rawTag) is null)
            throw new IOException(GetText("ModDownloadService.GitHubDidNotReportAValidStable"));
        var tag = rawTag.Trim();
        var expectedName = $"dlssg-release-{tag.TrimStart('v', 'V')}-x64.zip";
        var assets = releaseAssets.Where(a => a.name == expectedName).Take(2).ToArray();
        if (assets.Length == 0)
            assets = releaseAssets.Where(a => a.name.EndsWith("-x64.zip", StringComparison.OrdinalIgnoreCase) &&
                a.name == Path.GetFileName(a.name)).Take(2).ToArray();
        if (assets.Length != 1 || assets[0] is not { size: > 0 and <= MaxBytes } asset)
            throw new IOException(GetText("ModDownloadService.TheSM86ReleaseHasNoUniqueX64"));

        var download = new Uri($"https://github.com/{Repository}/releases/download/{Uri.EscapeDataString(tag)}/{Uri.EscapeDataString(asset.name)}");
        if (!string.Equals(asset.browser_download_url, download.AbsoluteUri, StringComparison.Ordinal))
            throw new IOException(GetText("ModDownloadService.UnexpectedSM86PackageSource"));

        var hash = await ResolveSha256Async(releaseAssets, tag, asset, token).ConfigureAwait(false);
        var root = SafePaths.Root(cacheDirectory);
        Directory.CreateDirectory(root);
        var zipPath = SafePaths.Child(root, hash + ".zip");

        if (TryReuseExtracted(root, zipPath, tag, hash, expectedArchiveSize: asset.size, token) is { } cachedPackage)
        {
            DurableFiles.Json(SafePaths.Child(root, "release.json"), new CachedRelease(tag, hash), overwrite: true);
            return cachedPackage;
        }

        var zipInfo = File.Exists(zipPath) ? new FileInfo(zipPath) : null;
        if (zipInfo is null || zipInfo.Length != asset.size || DurableFiles.Hash(zipPath, token) != hash)
            await DownloadAsync(download, zipPath, asset.size, hash, progress, token).ConfigureAwait(false);

        var package = ExtractPackage(root, zipPath, tag, hash, progress, token);
        DurableFiles.Json(SafePaths.Child(root, "release.json"), new CachedRelease(tag, hash), overwrite: true);
        return package;
    }

    private async Task<string> ResolveSha256Async(Asset[] releaseAssets, string tag, Asset asset, CancellationToken token)
    {
        if (asset.digest is { Length: 71 } digest &&
            digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) &&
            digest[7..].All(Uri.IsHexDigit))
            return digest[7..].ToUpperInvariant();

        var sidecarName = asset.name + ".sha256";
        var sidecars = releaseAssets.Where(a => a.name == sidecarName && a.size is > 0 and <= 4096).Take(2).ToArray();
        if (sidecars.Length == 1)
        {
            var sidecarUri = new Uri($"https://github.com/{Repository}/releases/download/{Uri.EscapeDataString(tag)}/{Uri.EscapeDataString(sidecarName)}");
            if (string.Equals(sidecars[0].browser_download_url, sidecarUri.AbsoluteUri, StringComparison.Ordinal))
            {
                var text = await ReadSmallTextAsync(sidecarUri, token).ConfigureAwait(false);
                var tokenHex = text.Trim().Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                if (tokenHex is { Length: 64 } && tokenHex.All(Uri.IsHexDigit))
                    return tokenHex.ToUpperInvariant();
            }
        }

        throw new IOException(GetText("ModDownloadService.TheSM86ReleaseHasNoUniqueX64"));
    }

    private async Task<string> ReadSmallTextAsync(Uri source, CancellationToken token)
    {
        using var response = await client.GetAsync(source, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (IsRedirect(response.StatusCode) &&
            response.Headers.Location is { IsAbsoluteUri: true } redirect &&
            IsReleaseAsset(redirect))
        {
            using var redirected = await client.GetAsync(redirect, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            redirected.EnsureSuccessStatusCode();
            return await redirected.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        }
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
    }

    public DownloadedMod? ReadCached(CancellationToken token)
    {
        var root = SafePaths.Root(cacheDirectory);
        var manifest = SafePaths.Child(root, "release.json");
        if (!File.Exists(manifest)) return null;
        var release = JsonSerializer.Deserialize<CachedRelease>(File.ReadAllText(manifest));
        if (release is not { Hash.Length: 64 } || !release.Hash.All(Uri.IsHexDigit) ||
            ParseStableTag(release.Tag) is null)
            throw new IOException(GetText("ModDownloadService.InvalidUnlockerCatalogData"));
        var archive = SafePaths.Child(root, release.Hash + ".zip");
        if (TryReuseExtracted(root, archive, release.Tag, release.Hash, expectedArchiveSize: null, token) is { } reused)
            return reused;
        return ExtractPackage(root, archive, release.Tag, release.Hash, progress: null, token);
    }

    internal static ExtractedPackageManifest? TryReadManifest(string packageDirectory, CancellationToken token = default)
    {
        try
        {
            var root = SafePaths.Root(packageDirectory);
            var manifestPath = SafePaths.Child(root, ExtractedManifestName);
            if (!File.Exists(manifestPath)) return null;
            var manifest = JsonSerializer.Deserialize<ExtractedPackageManifest>(File.ReadAllText(manifestPath));
            if (manifest is not { ArchiveHash.Length: 64, Files.Length: > 0, Proxies.Length: > 0 }) return null;
            foreach (var entry in manifest.Files)
            {
                token.ThrowIfCancellationRequested();
                var full = SafePaths.Child(root, entry.RelativePath);
                var attr = SafePaths.Attributes(full);
                if (attr is null || attr.Value.HasFlag(FileAttributes.ReparsePoint) || attr.Value.HasFlag(FileAttributes.Directory))
                    return null;
                var info = new FileInfo(full);
                if (info.Length != entry.Size || info.LastWriteTimeUtc != entry.ModifiedUtc)
                    return null;
            }
            return manifest;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static DownloadedMod? TryReuseExtracted(string root, string zipPath, string tag, string hash,
        long? expectedArchiveSize, CancellationToken token)
    {
        var archiveInfo = File.Exists(zipPath) ? new FileInfo(zipPath) : null;
        if (archiveInfo is null || (expectedArchiveSize is { } size && archiveInfo.Length != size))
            return null;
        var directory = SafePaths.Child(root, "package-" + hash[..16].ToLowerInvariant());
        if (!Directory.Exists(directory)) return null;
        var manifest = TryReadManifest(directory, token);
        if (manifest is null ||
            !manifest.ArchiveHash.Equals(hash, StringComparison.OrdinalIgnoreCase) ||
            manifest.ArchiveSize != archiveInfo.Length ||
            manifest.ArchiveModifiedUtc != archiveInfo.LastWriteTimeUtc)
            return null;
        return new(tag, directory, manifest.Proxies);
    }

    private static DownloadedMod ExtractPackage(string root, string zipPath, string tag, string hash,
        IProgress<DownloadProgress>? progress, CancellationToken token)
    {
        var finalDirectory = SafePaths.Child(root, "package-" + hash[..16].ToLowerInvariant());
        var stagingDirectory = SafePaths.Child(root, "package-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingDirectory);
        try
        {
            var extractedFiles = Extract(zipPath, stagingDirectory, hash, progress, token);
            var proxies = ModPackage.ReadProxies(stagingDirectory);
            var archiveInfo = new FileInfo(zipPath);
            var manifest = new ExtractedPackageManifest(tag, hash, archiveInfo.Length, archiveInfo.LastWriteTimeUtc,
                proxies, extractedFiles);
            DurableFiles.Json(SafePaths.Child(stagingDirectory, ExtractedManifestName), manifest, overwrite: true);
            token.ThrowIfCancellationRequested();

            if (Directory.Exists(finalDirectory))
                SafePaths.DeleteDirectory(finalDirectory);
            try
            {
                DurableFiles.RetryTransient(finalDirectory, () => Directory.Move(stagingDirectory, finalDirectory), token);
                return new(tag, finalDirectory, proxies);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // If another reader holds the deterministic folder open, keep the fresh staging directory.
                return new(tag, stagingDirectory, proxies);
            }
        }
        catch
        {
            SafePaths.DeleteDirectory(stagingDirectory);
            throw;
        }
    }

    private async Task DownloadAsync(Uri download, string target, long expectedSize, string hash,
        IProgress<DownloadProgress>? progress, CancellationToken token)
    {
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            string actualHash;
            using var response = await client.GetAsync(download, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (IsRedirect(response.StatusCode) &&
                response.Headers.Location is { IsAbsoluteUri: true } redirect &&
                IsReleaseAsset(redirect))
            {
                using var redirected = await client.GetAsync(redirect, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                actualHash = await SaveResponse(redirected).ConfigureAwait(false);
            }
            else actualHash = await SaveResponse(response).ConfigureAwait(false);

            if (!actualHash.Equals(hash, StringComparison.OrdinalIgnoreCase))
                throw new IOException(GetText("ModDownloadService.SM86ArchiveSHAVerificationFailed"));
            token.ThrowIfCancellationRequested();
            SafePaths.RejectLinks(target);
            SafePaths.ClearReadOnly(target);
            DurableFiles.RetryTransient(target, () => File.Move(temporary, target, overwrite: true), token);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
        }

        async Task<string> SaveResponse(HttpResponseMessage response)
        {
            response.EnsureSuccessStatusCode();
            if (response.RequestMessage?.RequestUri is not { } final || (final != download && !IsReleaseAsset(final)))
                throw new IOException(GetText("ModDownloadService.UnexpectedSM86PackageDownloadDestination"));
            if (response.Content.Headers.ContentLength is { } length && length != expectedSize)
                throw new IOException(GetText("ModDownloadService.TheSM86ArchiveSizeDoesNotMatch"));
            await using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await using var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                DurableFiles.StreamBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(DurableFiles.StreamBufferSize);
            try
            {
                long total = 0;
                int count;
                while ((count = await source.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
                {
                    total += count;
                    if (total > expectedSize) throw new IOException(GetText("ModDownloadService.TheSM86ArchiveIsLargerThanExpected"));
                    sha.AppendData(buffer, 0, count);
                    await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                    progress?.Report(new(total, expectedSize, "download"));
                }
                if (total != expectedSize) throw new IOException(GetText("ModDownloadService.TheSM86DownloadIsIncomplete"));
                await output.FlushAsync(token).ConfigureAwait(false);
                return Convert.ToHexString(sha.GetHashAndReset());
            }
            finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
        }
    }

    private static bool IsRedirect(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or
            HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    private static bool IsReleaseAsset(Uri uri) => uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort &&
        uri.UserInfo.Length == 0 &&
        uri.IdnHost is "release-assets.githubusercontent.com" or "objects.githubusercontent.com";

    private static ExtractedFileEntry[] Extract(string zipPath, string directory, string hash,
        IProgress<DownloadProgress>? progress, CancellationToken token)
    {
        using var stream = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            DurableFiles.StreamBufferSize, FileOptions.SequentialScan);
        if (DurableFiles.Hash(stream, token) != hash) throw new IOException(GetText("ModDownloadService.TheCachedSM86ArchiveChanged"));
        stream.Position = 0;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        if (zip.Entries.Count > 1024) throw new IOException(GetText("ModDownloadService.TheSM86ArchiveContainsTooManyEntries"));
        long total = 0;
        var expectedUncompressed = zip.Entries.Sum(e => e.Length > 0 ? e.Length : 0L);
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(DurableFiles.StreamBufferSize);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var extracted = new List<ExtractedFileEntry>();
        try
        {
            foreach (var entry in zip.Entries)
            {
                token.ThrowIfCancellationRequested();
                var relative = entry.FullName.Replace('\\', '/');
                var target = SafePaths.Child(directory, relative.TrimEnd('/'));
                if (entry.Name.Length == 0) continue;
                if (!paths.Add(target)) throw new IOException(GetText("ModDownloadService.DuplicateFileInTheSM86Archive"));
                var isDll = relative.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
                if (!relative.Equals("dlssg_sm86.ini", StringComparison.OrdinalIgnoreCase) &&
                    !(isDll && (relative.StartsWith("dlssg_sm86/", StringComparison.OrdinalIgnoreCase) ||
                        relative.StartsWith("alternatives/", StringComparison.OrdinalIgnoreCase) ||
                        relative.Equals("version.dll", StringComparison.OrdinalIgnoreCase))))
                    continue;
                if (entry.Length > MaxBytes - total) throw new IOException(GetText("ModDownloadService.TheExtractedSM86PackageIsTooLarge"));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                string fileHash;
                long fileBytes = 0;
                using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                using (var input = entry.Open())
                using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    DurableFiles.StreamBufferSize, FileOptions.SequentialScan))
                {
                    int count;
                    while ((count = input.Read(buffer, 0, buffer.Length)) != 0)
                    {
                        token.ThrowIfCancellationRequested();
                        total += count;
                        fileBytes += count;
                        if (total > MaxBytes) throw new IOException(GetText("ModDownloadService.TheExtractedSM86PackageIsTooLarge"));
                        sha.AppendData(buffer, 0, count);
                        output.Write(buffer, 0, count);
                        progress?.Report(new(total, expectedUncompressed, "extract"));
                    }
                    fileHash = Convert.ToHexString(sha.GetHashAndReset());
                }
                if (isDll && !IsAmd64Dll(target))
                    throw new IOException(GetText("ModInstallationService.SM86PackageFileIsNotAnX64", relative));
                var info = new FileInfo(target);
                extracted.Add(new(relative, fileHash, fileBytes, info.LastWriteTimeUtc));
            }
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }

        var required = extracted.Select(f => f.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!required.IsSupersetOf(["version.dll", "dlssg_sm86.ini", "dlssg_sm86/backend/sm86_backend.dll",
                "dlssg_sm86/kernels/fg_kernels.dll", "dlssg_sm86/runtime/nvngx_dlssg.dll"]))
            throw new IOException(GetText("ModInstallationService.TheSM86PackageIsMissingRequiredFG"));
        return [.. extracted];
    }

    private static bool IsAmd64Dll(string path)
    {
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var pe = new PEReader(stream);
            var headers = pe.PEHeaders;
            return headers.PEHeader is not null &&
                headers.CoffHeader.Machine == Machine.Amd64 &&
                headers.CoffHeader.Characteristics.HasFlag(Characteristics.Dll);
        }
        catch (BadImageFormatException) { return false; }
    }
}
