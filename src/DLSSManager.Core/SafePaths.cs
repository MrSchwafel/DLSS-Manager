using static DLSSManager.Core.LocalizationService;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace DLSSManager.Core;

public static class SafePaths
{
    public static string Root(string path)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        RejectLinks(root);
        return root;
    }

    public static bool Contains(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    public static string Child(string root, string relative)
    {
        var path = ResolveChildPath(root, relative);
        RejectLinks(path);
        return path;
    }

    internal static string ResolveChildPath(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) ||
            relative.Split('/', '\\').Any(p => p.Length == 0 || p is "." or ".." ||
                p.EndsWith('.') || p.EndsWith(' ') || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                p.Contains(':') || IsDevice(p)))
            throw new IOException(GetText("SafePaths.InvalidRelativePath", relative));
        var path = Path.GetFullPath(Path.Combine(root, relative));
        if (!Contains(root, path)) throw new IOException(GetText("SafePaths.ThePathIsOutsideTheRootFolder"));
        return path;
    }

    private static bool IsDevice(string name)
    {
        var stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) &&
             "0123456789¹²³".Contains(stem[3]));
    }

    public static FileAttributes? Attributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public static void RejectLinks(string path)
    {
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
            if (Attributes(current) is { } flags && flags.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException(GetText("SafePaths.LinksOrReparsePointsAreNotAllowed", current));
    }

    public static void ClearReadOnly(string path)
    {
        if (Attributes(path) is { } flags && flags.HasFlag(FileAttributes.ReadOnly))
            File.SetAttributes(path, flags & ~FileAttributes.ReadOnly);
    }

    public static void DeleteDirectory(string path)
    {
        if (!Directory.Exists(path)) return;
        foreach (var entry in Directory.EnumerateFileSystemEntries(path, "*", SearchOption.AllDirectories))
            if (Attributes(entry) is { } flags && (flags & (FileAttributes.ReadOnly | FileAttributes.ReparsePoint)) == FileAttributes.ReadOnly)
                File.SetAttributes(entry, flags & ~FileAttributes.ReadOnly);
        ClearReadOnly(path);
        Directory.Delete(path, recursive: true);
    }
}

internal static class DurableFiles
{
    internal const int StreamBufferSize = 256 * 1024;
    private static readonly int[] TransientRetryDelaysMs = [25, 50, 100, 150];

    public static string? Hash(string path, CancellationToken token = default)
    {
        SafePaths.RejectLinks(path);
        if (SafePaths.Attributes(path) is null) return null;
        return RetryTransient(path, () =>
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                StreamBufferSize, FileOptions.SequentialScan);
            return Hash(stream, token);
        }, token);
    }

    internal static string Hash(Stream stream, CancellationToken token, HashAlgorithmName? algorithm = null)
    {
        token.ThrowIfCancellationRequested();
        stream.Position = 0;
        if (algorithm is null && !token.CanBeCanceled) return Convert.ToHexString(SHA256.HashData(stream));
        using var hash = IncrementalHash.CreateHash(algorithm ?? HashAlgorithmName.SHA256);
        Pump(stream, (buffer, count) => hash.AppendData(buffer, 0, count), token);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    public static void Copy(string source, string target, CancellationToken token = default, bool flushToDisk = false) =>
        _ = CopyAndHash(source, target, token, flushToDisk);

    public static string CopyAndHash(string source, string target, CancellationToken token = default, bool flushToDisk = false)
    {
        SafePaths.RejectLinks(source);
        SafePaths.RejectLinks(target);
        return RetryTransient(source, () =>
        {
            using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read,
                StreamBufferSize, FileOptions.SequentialScan);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            try
            {
                using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    StreamBufferSize, FileOptions.SequentialScan);
                Pump(input, (buffer, count) =>
                {
                    hash.AppendData(buffer, 0, count);
                    output.Write(buffer, 0, count);
                }, token);
                if (flushToDisk) output.Flush(flushToDisk: true);
            }
            catch
            {
                try { if (File.Exists(target)) File.Delete(target); } catch { }
                throw;
            }
            return Convert.ToHexString(hash.GetHashAndReset());
        }, token);
    }

    internal static void RetryTransient(string path, Action action, CancellationToken token = default) =>
        RetryTransient(path, () => { action(); return 0; }, token);

    internal static T RetryTransient<T>(string path, Func<T> action, CancellationToken token = default)
    {
        for (var attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                return action();
            }
            catch (Exception ex) when (attempt < TransientRetryDelaysMs.Length && IsTransientLock(ex))
            {
                var delay = TransientRetryDelaysMs[attempt];
                Debug.WriteLine($"[DLSSManager.IO] Transient lock on '{path}' (0x{ex.HResult:X8}), retry {attempt + 1}/{TransientRetryDelaysMs.Length} after {delay}ms");
                if (token.CanBeCanceled)
                {
                    if (token.WaitHandle.WaitOne(delay))
                        token.ThrowIfCancellationRequested();
                }
                else
                {
                    Thread.Sleep(delay);
                }
            }
        }
    }

    private static bool IsTransientLock(Exception ex)
    {
        if (ex is IOException)
        {
            var hresult = unchecked((uint)ex.HResult);
            // ERROR_SHARING_VIOLATION (0x80070020) or ERROR_LOCK_VIOLATION (0x80070021)
            return hresult is 0x80070020u or 0x80070021u;
        }
        return false;
    }

    private static void Pump(Stream input, Action<byte[], int> consume, CancellationToken token)
    {
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(StreamBufferSize);
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var count = input.Read(buffer, 0, buffer.Length);
                if (count == 0) break;
                consume(buffer, count);
            }
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
    }

    public static void Json<T>(string path, T value, bool overwrite = false)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Create(temp, stream => JsonSerializer.Serialize(stream, value, Options), flushToDisk: true);
            SafePaths.RejectLinks(path);
            RetryTransient(path, () => File.Move(temp, path, overwrite));
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }

    public static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    private static void Create(string path, Action<FileStream> write, bool flushToDisk = true)
    {
        SafePaths.RejectLinks(path);
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            StreamBufferSize, FileOptions.SequentialScan);
        write(stream);
        if (flushToDisk) stream.Flush(flushToDisk: true);
    }
}
