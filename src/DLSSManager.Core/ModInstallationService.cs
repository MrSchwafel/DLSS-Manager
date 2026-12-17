using static DLSSManager.Core.LocalizationService;
using System.Reflection.PortableExecutable;

namespace DLSSManager.Core;

public sealed record ModPackageFile(string RelativePath, string Source, string Sha256);
public sealed record ModPackage(string Proxy, IReadOnlyList<ModPackageFile> Files)
{
    // Upstream recommended proxy priority: version.dll first, render-path proxies (dxgi.dll, d3d12.dll) last.
    public static readonly IReadOnlyList<string> DefaultProxies =
        ["version.dll", "winmm.dll", "dbghelp.dll", "dinput8.dll", "dxgi.dll", "d3d12.dll"];

    private static int ProxyPriority(string name)
    {
        for (var i = 0; i < DefaultProxies.Count; i++)
            if (DefaultProxies[i].Equals(name, StringComparison.OrdinalIgnoreCase))
                return i;
        return DefaultProxies.Count;
    }

    public static string[] ReadProxies(string source)
    {
        var root = SafePaths.Root(source);
        var alternatives = SafePaths.Child(root, "alternatives");
        var files = Directory.Exists(alternatives) ? Directory.GetFiles(alternatives, "*.dll") : [];
        var defaultProxy = SafePaths.Child(root, "version.dll");
        return files.Append(defaultProxy)
            .Where(p => (SafePaths.Attributes(p) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) == 0)
            .Select(Path.GetFileName).OfType<string>().Where(DllDetectionService.IsProxy)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(ProxyPriority)
            .ThenBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static ModPackage Read(string source, string proxy, CancellationToken token = default, bool backupLayout = false)
    {
        if (!DllDetectionService.IsProxy(proxy)) throw new IOException(GetText("ModInstallationService.UnknownSM86Proxy"));
        var root = SafePaths.Root(source);
        var proxyRelative = backupLayout || proxy.Equals("version.dll", StringComparison.OrdinalIgnoreCase)
            ? proxy : "alternatives/" + proxy;

        if (!backupLayout && ModDownloadService.TryReadManifest(root, token) is { } manifest)
        {
            var byRelative = manifest.Files.ToDictionary(f => f.RelativePath, StringComparer.OrdinalIgnoreCase);
            if (byRelative.TryGetValue(proxyRelative, out var proxyEntry) &&
                byRelative.TryGetValue("dlssg_sm86.ini", out var iniEntry))
            {
                var cachedFiles = new List<ModPackageFile>
                {
                    new(proxy, SafePaths.Child(root, proxyEntry.RelativePath), proxyEntry.Sha256),
                    new("dlssg_sm86.ini", SafePaths.Child(root, iniEntry.RelativePath), iniEntry.Sha256)
                };
                foreach (var entry in manifest.Files)
                {
                    if (entry.RelativePath.StartsWith("dlssg_sm86/", StringComparison.OrdinalIgnoreCase) &&
                        entry.RelativePath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                        cachedFiles.Add(new(entry.RelativePath, SafePaths.Child(root, entry.RelativePath), entry.Sha256));
                }
                var cachedPaths = cachedFiles.Select(f => f.RelativePath.Replace('\\', '/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (cachedPaths.IsSupersetOf(["dlssg_sm86/backend/sm86_backend.dll", "dlssg_sm86/kernels/fg_kernels.dll",
                        "dlssg_sm86/runtime/nvngx_dlssg.dll"]))
                    return new(proxy, cachedFiles);
            }
        }

        var mod = SafePaths.Child(root, "dlssg_sm86");
        var files = new List<ModPackageFile>();
        Add(proxy, SafePaths.Child(root, proxyRelative));
        Add("dlssg_sm86.ini", SafePaths.Child(root, "dlssg_sm86.ini"));

        var pending = new Stack<string>();
        pending.Push(mod);
        while (pending.TryPop(out var directory))
        {
            token.ThrowIfCancellationRequested();
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                var attributes = SafePaths.Attributes(path) ?? throw new IOException(GetText("ModInstallationService.AnSM86PackageFileIsMissing"));
                if (attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException(GetText("ModInstallationService.TheSM86PackageContainsALink"));
                if (attributes.HasFlag(FileAttributes.Directory)) pending.Push(path);
                else if (Path.GetExtension(path).Equals(".dll", StringComparison.OrdinalIgnoreCase))
                    Add(Path.GetRelativePath(root, path), path);
            }
        }

        var paths = files.Select(f => f.RelativePath.Replace('\\', '/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!paths.IsSupersetOf(["dlssg_sm86/backend/sm86_backend.dll", "dlssg_sm86/kernels/fg_kernels.dll",
                "dlssg_sm86/runtime/nvngx_dlssg.dll"]))
            throw new IOException(GetText("ModInstallationService.TheSM86PackageIsMissingRequiredFG"));
        return new(proxy, files);

        void Add(string relative, string path)
        {
            if (path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                var sha256 = InspectAmd64DllAndHash(path, relative, token);
                files.Add(new(relative, path, sha256));
            }
            else
                files.Add(new(relative, path, DurableFiles.Hash(path, token) ??
                    throw new IOException(GetText("ModInstallationService.SM86PackageFileMissing", relative))));
        }
    }

    private static string InspectAmd64DllAndHash(string path, string relative, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        SafePaths.RejectLinks(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            DurableFiles.StreamBufferSize, FileOptions.SequentialScan);
        var isAmd64Dll = false;
        using (var pe = new PEReader(stream, PEStreamOptions.LeaveOpen))
        {
            try
            {
                var headers = pe.PEHeaders;
                isAmd64Dll = headers.PEHeader is not null &&
                    headers.CoffHeader.Machine == Machine.Amd64 &&
                    headers.CoffHeader.Characteristics.HasFlag(Characteristics.Dll);
            }
            catch (BadImageFormatException) { }
        }
        if (!isAmd64Dll)
            throw new IOException(GetText("ModInstallationService.SM86PackageFileIsNotAnX64", relative));
        return DurableFiles.Hash(stream, token);
    }
}

public sealed class ModInstallationService(FileTransactions transactions, ModIniProfiles? profiles = null)
{
    public Guid? Install(Installation game, string executable, string nativeFrameGenerationDll,
        ModPackage package, ModPackage? previous = null, CancellationToken token = default, ModRevision? revision = null,
        bool recordUnchanged = true, bool overwriteUnmanaged = false)
    {
        var root = SafePaths.Root(game.Root);
        var frameGeneration = SafePaths.Child(root, nativeFrameGenerationDll);
        if (!Path.GetFileName(frameGeneration).Equals("nvngx_dlssg.dll", StringComparison.OrdinalIgnoreCase) ||
            nativeFrameGenerationDll.Split('/', '\\').Contains("dlssg_sm86", StringComparer.OrdinalIgnoreCase) ||
            DllDetectionService.Inspect(frameGeneration, token) is not { IsDll: true, Machine: Machine.Amd64 })
            throw new IOException(GetText("ModInstallationService.ANativeX64FrameGenerationDLLIs"));

        return Apply(game, executable, package, previous, token, revision, recordUnchanged, overwriteUnmanaged);
    }

    public Guid? Uninstall(Installation game, string executable, ModPackage installedPackage,
        CancellationToken token = default, ModRevision? revision = null) =>
        Apply(game, executable, null, installedPackage, token, revision);

    private Guid? Apply(Installation game, string executable, ModPackage? desired, ModPackage? previous,
        CancellationToken token, ModRevision? revision, bool recordUnchanged = true, bool overwriteUnmanaged = false)
    {
        var root = SafePaths.Root(game.Root);
        var exe = SafePaths.Child(root, executable);
        if (!game.Executables.Any(p => StringComparer.OrdinalIgnoreCase.Equals(SafePaths.Child(root, p), exe)))
            throw new IOException(GetText("Ini.TheTargetExecutableIsOutsideTheVerified"));
        var target = Path.GetDirectoryName(exe)!;
        var oldFiles = Index(previous);
        var newFiles = Index(desired);
        var plan = new List<FileChange>();

        const string iniName = "dlssg_sm86.ini";
        var sourceIni = newFiles.GetValueOrDefault(iniName);
        using var merged = profiles is not null && sourceIni is not null
            ? profiles.Stage(profiles.Merge(IniMod.Sm86, root, ModIniService.ReadVerified(sourceIni.Source, sourceIni.Sha256)))
            : null;
        if (merged is not null) newFiles[iniName] = new(iniName, merged.Path, merged.Hash);

        foreach (var key in oldFiles.Keys.Union(newFiles.Keys, StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            var full = SafePaths.Child(target, key);
            var current = DurableFiles.Hash(full, token);
            var next = newFiles.GetValueOrDefault(key);
            var isIni = key.Equals("dlssg_sm86.ini", StringComparison.OrdinalIgnoreCase);
            var ownsIni = isIni && (merged is not null || (profiles is not null && revision?.Predecessor is not null));
            if (!ownsIni && current is not null && current != oldFiles.GetValueOrDefault(key)?.Sha256)
            {
                if (isIni || (next is null && desired is null)) continue;
                if (!overwriteUnmanaged || next is null)
                    throw new IOException(GetText("ModInstallationService.AnExternalOrModifiedFileIsBlocking", key));
            }
            if (current == next?.Sha256) continue;
            // Keep an existing INI on update so custom values and comments survive.
            if (isIni && !ownsIni && current is not null && next is not null) continue;
            plan.Add(new(Path.GetRelativePath(root, full), current, next?.Source, next?.Sha256));
        }

        Guid? id = plan.Count == 0 && (revision is null || !recordUnchanged) ? null : transactions.Apply(game, plan, token, createTargetDirectories: true, mod: revision);
        if (desired is null)
            CleanupEmptyModDirectories(SafePaths.Child(target, "dlssg_sm86"));
        return id;
    }

    private static void CleanupEmptyModDirectories(string modDirectory)
    {
        if (!Directory.Exists(modDirectory) ||
            (SafePaths.Attributes(modDirectory) is { } rootAttr && rootAttr.HasFlag(FileAttributes.ReparsePoint)))
            return;
        try
        {
            var dirs = Directory.EnumerateDirectories(modDirectory, "*", SearchOption.AllDirectories)
                .OrderByDescending(d => d.Length)
                .ToArray();
            foreach (var dir in dirs)
            {
                if (SafePaths.Attributes(dir) is { } attr && attr.HasFlag(FileAttributes.ReparsePoint)) continue;
                if (!Directory.EnumerateFileSystemEntries(dir).Any())
                {
                    SafePaths.ClearReadOnly(dir);
                    Directory.Delete(dir);
                }
            }
            if (!Directory.EnumerateFileSystemEntries(modDirectory).Any())
            {
                SafePaths.ClearReadOnly(modDirectory);
                Directory.Delete(modDirectory);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static Dictionary<string, ModPackageFile> Index(ModPackage? package)
    {
        var result = new Dictionary<string, ModPackageFile>(StringComparer.OrdinalIgnoreCase);
        if (package is null) return result;
        if (!DllDetectionService.IsProxy(package.Proxy)) throw new IOException(GetText("ModInstallationService.UnknownSM86Proxy"));
        foreach (var file in package.Files)
        {
            var relative = file.RelativePath.Replace('\\', '/');
            if (!(relative.StartsWith("dlssg_sm86/", StringComparison.OrdinalIgnoreCase) ||
                relative.Equals("dlssg_sm86.ini", StringComparison.OrdinalIgnoreCase) ||
                relative.Equals(package.Proxy, StringComparison.OrdinalIgnoreCase)) ||
                file.Sha256.Length != 64 || !file.Sha256.All(Uri.IsHexDigit) ||
                !result.TryAdd(relative, file with { Sha256 = file.Sha256.ToUpperInvariant() }))
                throw new IOException(GetText("ModInstallationService.InvalidSM86PackagePathOrHash", relative));
        }
        return result;
    }
}
