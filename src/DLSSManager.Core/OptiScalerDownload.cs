using static DLSSManager.Core.LocalizationService;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace DLSSManager.Core;

[SupportedOSPlatform("windows")]
public sealed class OptiScalerDownload(HttpClient client, string cache, LocalDllCatalog catalog)
{
    private const string Repository = "optiscaler/OptiScaler";
    private const long Limit = 192L * 1024 * 1024;
    private sealed record Release(string tag_name, DateTimeOffset published_at, Asset[] assets, bool draft, bool prerelease);
    private sealed record Asset(string name, long size, string? digest, string browser_download_url);

    public Task<DllCatalogEntry> GetAsync(CancellationToken token) => GetAsync(progress: null, token);

    public async Task<DllCatalogEntry> GetAsync(IProgress<DownloadProgress>? progress, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        token = timeout.Token;
        var api = new Uri($"https://api.github.com/repos/{Repository}/releases/latest");
        using var request = new HttpRequestMessage(HttpMethod.Get, api);
        request.Headers.UserAgent.ParseAdd("DLSSManager-CSharp");
        using var manifest = await client.SendAsync(request, token).ConfigureAwait(false);
        manifest.EnsureSuccessStatusCode();
        if (manifest.RequestMessage?.RequestUri != api) throw new IOException(GetText("OptiScalerDownload.UnexpectedOptiScalerReleaseDestination"));
        var release = await manifest.Content.ReadFromJsonAsync<Release>(cancellationToken: token).ConfigureAwait(false)
            ?? throw new IOException(GetText("OptiScalerDownload.TheOptiScalerReleaseIsMissing"));
        if (release.draft || release.prerelease || DllVersionService.Parse(release.tag_name.TrimStart('v', 'V')) is null)
            throw new IOException(GetText("OptiScalerDownload.CouldNotReadTheOptiScalerReleaseVersion"));
        var archives = release.assets.Where(a => a.name.EndsWith(".7z", StringComparison.OrdinalIgnoreCase) &&
            a.name.StartsWith("OptiScaler_", StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (archives.Length != 1 || archives[0] is not { size: > 0 and <= Limit, digest: { Length: 71 } hash } asset ||
            !hash.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) || !hash[7..].All(Uri.IsHexDigit) ||
            asset.name != Path.GetFileName(asset.name))
            throw new IOException(GetText("OptiScalerDownload.NoUniqueOptiScalerArchiveWithASHA"));
        var url = new Uri($"https://github.com/{Repository}/releases/download/{release.tag_name}/{Uri.EscapeDataString(asset.name)}");
        if (asset.browser_download_url != url.AbsoluteUri) throw new IOException(GetText("OptiScalerDownload.UnexpectedOptiScalerSource"));

        var expectedSource = $"OptiScaler {release.tag_name}";
        var existingEntry = catalog.Read(token).FirstOrDefault(e =>
            e.Kind == "OptiScaler" &&
            string.Equals(e.Source, expectedSource, StringComparison.OrdinalIgnoreCase) &&
            e.LocalPath is { } local && File.Exists(local) && Directory.Exists(local + ".files"));
        if (existingEntry is not null)
            return existingEntry;

        var expectedHash = hash[7..].ToUpperInvariant();
        var root = SafePaths.Root(cache);
        Directory.CreateDirectory(root);
        var work = SafePaths.Child(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        var archive = SafePaths.Child(work, "OptiScaler.7z");
        var staging = SafePaths.Child(work, "extract");
        var extracted = SafePaths.Child(work, "files");
        Directory.CreateDirectory(staging);
        Directory.CreateDirectory(extracted);
        try
        {
            string actualHash;
            using var first = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            var redirect = first.Headers.Location;
            if ((int)first.StatusCode is 302 or 307 && redirect is { IsAbsoluteUri: true, IsDefaultPort: true, Scheme: "https", UserInfo.Length: 0 } &&
                redirect.IdnHost == "release-assets.githubusercontent.com")
            {
                using var response = await client.GetAsync(redirect, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                if (response.RequestMessage?.RequestUri != redirect) throw new IOException(GetText("OptiScalerDownload.UnexpectedOptiScalerDownloadDestination"));
                actualHash = await WriteArchiveAsync(response, archive, asset.size, progress, token).ConfigureAwait(false);
            }
            else actualHash = await WriteArchiveAsync(first, archive, asset.size, progress, token).ConfigureAwait(false);
            if (!expectedHash.Equals(actualHash, StringComparison.OrdinalIgnoreCase))
                throw new IOException(GetText("OptiScalerDownload.OptiScalerArchiveSHAVerificationFailed"));

            progress?.Report(new(0, 1, "extract"));
            await ExtractArchiveOnceAsync(archive, staging, token).ConfigureAwait(false);

            var dll = MoveValidatedMember(staging, work, "OptiScaler.dll", Limit, optional: false)!;
            foreach (var member in OptiScalerService.SupportFiles)
            {
                var limit = member.EndsWith(".ini", StringComparison.Ordinal) ? 2 * 1024 * 1024 : Limit;
                MoveValidatedMember(staging, extracted, member, limit, optional: member != "OptiScaler.ini");
            }
            var entry = catalog.Import(dll, token, expectedSource, release.published_at);
            var support = entry.LocalPath + ".files";
            SafePaths.RejectLinks(support);
            if (!Directory.Exists(support))
                DurableFiles.RetryTransient(support, () => Directory.Move(extracted, support), token);
            return entry;
        }
        finally
        {
            SafePaths.DeleteDirectory(work);
        }
    }

    private static string? MoveValidatedMember(string staging, string destinationDir, string member, long limit, bool optional)
    {
        var source = SafePaths.Child(staging, member);
        var attributes = SafePaths.Attributes(source);
        if (attributes is null)
        {
            if (optional) return null;
            throw new IOException(GetText("OptiScalerDownload.CouldNotRead", member, "missing"));
        }
        if (attributes.Value.HasFlag(FileAttributes.ReparsePoint) || attributes.Value.HasFlag(FileAttributes.Directory))
            throw new IOException(GetText("OptiScalerDownload.CouldNotRead", member, "invalid entry"));
        var info = new FileInfo(source);
        if (info.Length <= 0)
        {
            if (optional) return null;
            throw new IOException(GetText("OptiScalerDownload.CouldNotRead", member, "empty"));
        }
        if (info.Length > limit)
            throw new IOException(GetText("OptiScalerDownload.TheOptiScalerFileExceedsTheSizeLimit"));
        var destination = SafePaths.Child(destinationDir, member);
        File.Move(source, destination);
        return destination;
    }

    private static async Task<string> WriteArchiveAsync(HttpResponseMessage response, string archive, long size,
        IProgress<DownloadProgress>? progress, CancellationToken token)
    {
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is { } length && length != size)
            throw new IOException(GetText("OptiScalerDownload.TheOptiScalerArchiveSizeDoesNotMatch"));
        await using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var (copied, sha256) = await CopyAndHashAsync(source, archive, size, progress, token).ConfigureAwait(false);
        if (copied != size)
            throw new IOException(GetText("OptiScalerDownload.TheOptiScalerDownloadIsIncomplete"));
        return sha256;
    }

    private static async Task ExtractArchiveOnceAsync(string archive, string staging, CancellationToken token)
    {
        var tar = Path.Combine(Environment.SystemDirectory, "tar.exe");
        if (!File.Exists(tar)) throw new IOException(GetText("OptiScalerDownload.WindowsTarExeIsRequiredToExtract"));
        var start = new ProcessStartInfo(tar)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        // Extract the solid .7z archive in a single pass into an isolated staging directory.
        start.ArgumentList.Add("-xf");
        start.ArgumentList.Add(archive);
        start.ArgumentList.Add("-C");
        start.ArgumentList.Add(staging);
        using var process = Process.Start(start) ?? throw new IOException(GetText("OptiScalerDownload.CouldNotStartWindowsTarExe"));
        try
        {
            var outputTask = process.StandardOutput.ReadToEndAsync(token);
            var errorTask = process.StandardError.ReadToEndAsync(token);
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            var error = await errorTask.ConfigureAwait(false);
            _ = await outputTask.ConfigureAwait(false);
            if (process.ExitCode != 0)
                throw new IOException(GetText("OptiScalerDownload.CouldNotRead", "OptiScaler.7z", error));
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync().ConfigureAwait(false);
            }
        }
    }

    private static async Task<(long Total, string Sha256)> CopyAndHashAsync(Stream input, string output, long limit,
        IProgress<DownloadProgress>? progress, CancellationToken token)
    {
        await using var target = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            DurableFiles.StreamBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(DurableFiles.StreamBufferSize);
        try
        {
            long total = 0;
            int count;
            while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
            {
                total += count;
                if (total > limit) throw new IOException(GetText("OptiScalerDownload.TheOptiScalerFileExceedsTheSizeLimit"));
                sha.AppendData(buffer, 0, count);
                await target.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                progress?.Report(new(total, limit, "download"));
            }
            return (total, Convert.ToHexString(sha.GetHashAndReset()));
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
    }
}
