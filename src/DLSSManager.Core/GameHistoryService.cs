using System.Text.Json;

namespace DLSSManager.Core;

public sealed record GameHistoryEntry(
    DateTimeOffset TimestampUtc,
    string Category,
    string Action,
    string? Detail = null);

public sealed class GameHistoryService(string storage)
{
    public const int MaxEntriesPerGame = 50;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string path = Path.Combine(SafePaths.Root(storage), "game-history.json");

    public GameHistoryEntry[] GetHistory(string gamePath)
    {
        if (string.IsNullOrWhiteSpace(gamePath)) return [];
        var map = LoadAll();
        return map.TryGetValue(Key(gamePath), out var list) ? [.. list] : [];
    }

    public void Record(string gamePath, string category, string action, string? detail = null)
    {
        if (string.IsNullOrWhiteSpace(gamePath) || string.IsNullOrWhiteSpace(action)) return;
        var map = LoadAll();
        var key = Key(gamePath);
        if (!map.TryGetValue(key, out var list))
        {
            list = [];
            map[key] = list;
        }
        list.Insert(0, new GameHistoryEntry(DateTimeOffset.UtcNow, category, action, detail));
        if (list.Count > MaxEntriesPerGame)
            list.RemoveRange(MaxEntriesPerGame, list.Count - MaxEntriesPerGame);
        SaveAll(map);
    }

    public void ClearHistory(string gamePath)
    {
        if (string.IsNullOrWhiteSpace(gamePath)) return;
        var map = LoadAll();
        if (map.Remove(Key(gamePath)))
            SaveAll(map);
    }

    private Dictionary<string, List<GameHistoryEntry>> LoadAll()
    {
        if (!File.Exists(path)) return new(StringComparer.OrdinalIgnoreCase);
        try
        {
            var raw = JsonSerializer.Deserialize<Dictionary<string, List<GameHistoryEntry>>>(File.ReadAllText(path));
            return raw is null
                ? new(StringComparer.OrdinalIgnoreCase)
                : new(raw, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new(StringComparer.OrdinalIgnoreCase);
        }
    }

    private void SaveAll(Dictionary<string, List<GameHistoryEntry>> map)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(map, Json));
        File.Move(temp, path, overwrite: true);
    }

    private static string Key(string gamePath) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(gamePath));
}
