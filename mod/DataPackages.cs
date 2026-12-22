#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SotnArchipelago;

// The item and location names of each game (Archipelago's data package), kept on this PC so the server only has to
// send the ones that changed. In the folder and format Archipelago's own clients use, so they're shared with those:
// Cache/datapackage/<game>/<checksum>.json.
static class DataPackages
{
    public static string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Archipelago", "Cache", "datapackage");

    public static JsonObject? Read(string game, string checksum)
    {
        try
        {
            return FileFor(game, checksum) is { } path && File.Exists(path)
                   && JsonNode.Parse(File.ReadAllText(path)) is JsonObject data
                   && data["checksum"]?.GetValue<string>() == checksum ? data : null;
        }
        catch (Exception ex)
        {
            Log.Info($"names of {game} not read from this PC: {ex.Message}");
            return null;
        }
    }

    public static void Write(string game, JsonObject data)
    {
        try
        {
            if (FileFor(game, data["checksum"]?.GetValue<string>() ?? "") is not { } path) return;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string part = $"{path}.{Environment.ProcessId}.tmp";
            File.WriteAllText(part, data.ToJsonString(), new UTF8Encoding(true));
            File.Move(part, path, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Info($"names of {game} not kept on this PC: {ex.Message}");
        }
    }

    // null for a name or checksum that can't be a file's: they come from the server.
    static string? FileFor(string game, string checksum)
    {
        string folder = Safe(game);
        return checksum.Length == 0 || Safe(checksum) != checksum || folder.Trim('.', ' ').Length == 0
            ? null : Path.Combine(Folder, folder, checksum + ".json");
    }

    static string Safe(string name) => string.Concat(name.Where(ch => !"<>:\"/\\|?*".Contains(ch)));
}
