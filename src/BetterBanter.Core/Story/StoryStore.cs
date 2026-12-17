using System.Text.Encodings.Web;
using System.Text.Json;

namespace BetterBanter.Core.Story;

/// <summary>
/// Reads and writes the story director's state for one save. It lives in its own folder beside
/// the villagers' memories, as one JSON file that can be opened and read, or deleted to start
/// the season's plan afresh.
/// </summary>
public static class StoryStore
{
    /// <summary>The folder inside a save's memory folder that holds the story state.</summary>
    public const string FolderName = "story";

    /// <summary>The file inside that folder.</summary>
    public const string FileName = "season.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        // keep apostrophes and accented letters readable in the file instead of \u escapes
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    /// <summary>The full path of the story file for a save's memory folder.</summary>
    public static string PathIn(string memoryFolder)
    {
        return Path.Combine(memoryFolder, FolderName, FileName);
    }

    /// <summary>Read a save's story state. A missing or unreadable file gives null, which starts afresh.</summary>
    /// <param name="memoryFolder">The save's memory folder.</param>
    /// <param name="onError">Called with a message if the file is there but can't be read.</param>
    public static StoryState? Load(string memoryFolder, Action<string>? onError = null)
    {
        string path = PathIn(memoryFolder);
        if (!File.Exists(path))
            return null;

        try
        {
            return JsonSerializer.Deserialize<StoryState>(File.ReadAllText(path), JsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            onError?.Invoke($"Couldn't read the story plan ('{path}'), so this season starts without one: {ex.Message}");
            return null;
        }
    }

    /// <summary>Write a save's story state, replacing the file in one step so a crash can't leave half of one.</summary>
    public static void Save(string memoryFolder, StoryState state)
    {
        string path = PathIn(memoryFolder);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(state, JsonOptions));
        File.Move(temp, path, overwrite: true);
    }
}
