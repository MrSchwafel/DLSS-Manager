namespace DLSSManager.Core;

public sealed record ShaderCacheCleanupResult(
    long FreedBytes,
    int DeletedFiles,
    int SkippedFiles,
    string[] CleanedVendors);

public static class ShaderCacheService
{
    public static (string Vendor, string Path)[] DefaultCacheDirectories()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData)) return [];
        return
        [
            ("NVIDIA", Path.Combine(localAppData, "NVIDIA", "DXCache")),
            ("NVIDIA", Path.Combine(localAppData, "NVIDIA", "GLCache")),
            ("NVIDIA", Path.Combine(localAppData, "NVIDIA", "NV_Cache")),
            ("DirectX", Path.Combine(localAppData, "D3DSCache")),
            ("AMD", Path.Combine(localAppData, "AMD", "DxCache")),
            ("AMD", Path.Combine(localAppData, "AMD", "GLCache")),
            ("Intel", Path.Combine(localAppData, "Intel", "ShaderCache"))
        ];
    }

    public static ShaderCacheCleanupResult Clean(
        IEnumerable<(string Vendor, string Path)>? targets = null,
        CancellationToken token = default)
    {
        long freedBytes = 0;
        var deleted = 0;
        var skipped = 0;
        var vendors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (vendor, rawPath) in targets ?? DefaultCacheDirectories())
        {
            token.ThrowIfCancellationRequested();
            string root;
            try { root = SafePaths.Root(rawPath); }
            catch (IOException) { continue; }
            if (!Directory.Exists(root)) continue;

            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                IgnoreInaccessible = true
            };

            var vendorTouched = false;
            foreach (var file in new DirectoryInfo(root).EnumerateFiles("*", options))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    SafePaths.RejectLinks(file.FullName);
                    var size = file.Length;
                    file.Delete();
                    freedBytes += size;
                    deleted++;
                    vendorTouched = true;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    skipped++;
                }
            }

            if (vendorTouched) vendors.Add(vendor);
        }

        return new ShaderCacheCleanupResult(freedBytes, deleted, skipped, [.. vendors]);
    }
}
