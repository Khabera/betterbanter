namespace BetterBanter.Core.Memory;

/// <summary>What was brought across from the folder the mod lived in under its former name.</summary>
public sealed class CarryOverResult
{
    /// <summary>Whether the settings file was copied.</summary>
    public bool Settings { get; set; }

    /// <summary>How many memory files were copied or brought up to date.</summary>
    public int MemoryFiles { get; set; }

    /// <summary>Anything that could not be copied, in words for the log.</summary>
    public List<string> Problems { get; } = new();

    public bool Any => this.Settings || this.MemoryFiles > 0;
}

/// <summary>
/// The mod was called TownTalk before it was BetterBanter. A player's settings and their
/// villagers' memories live in the mod's own folder, so a build under the new name starts in an
/// empty one. This brings both across from the old folder, once, without changing or removing
/// anything there.
/// </summary>
public static class FormerInstall
{
    /// <summary>The mod's former name, which is also the folder its build was copied into.</summary>
    public const string FormerName = "TownTalk";

    /// <summary>The id SMAPI knew the mod by under that name.</summary>
    public const string FormerUniqueId = "Khabera.TownTalk";

    private const string SettingsFile = "config.json";
    private const string MemoryFolder = "memories";

    /// <summary>
    /// The former mod's folder, if there is one beside this mod's. Null when there is none, or
    /// when this mod sits in that very folder, where its files are already in place.
    /// </summary>
    public static string? FindBeside(string modFolder)
    {
        string? parent = Path.GetDirectoryName(Path.GetFullPath(modFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrEmpty(parent))
            return null;

        string former = Path.Combine(parent, FormerName);
        if (!Directory.Exists(former))
            return null;

        bool same = string.Equals(
            Path.GetFullPath(former).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            Path.GetFullPath(modFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);
        return same ? null : former;
    }

    /// <summary>
    /// Copy the settings file and the villagers' memories from the former folder into this one.
    /// Settings are copied only when this folder has none. A memory file is copied when this
    /// folder doesn't have it.
    /// </summary>
    /// <param name="formerFolder">The folder to copy from. It is only read.</param>
    /// <param name="modFolder">This mod's folder.</param>
    /// <param name="refresh">
    /// Whether a memory file found in both places is replaced when the former folder's copy is
    /// the newer one. That is right while the former mod is still the one doing the writing, and
    /// wrong once this mod has taken over.
    /// </param>
    public static CarryOverResult CarryOver(string formerFolder, string modFolder, bool refresh)
    {
        var result = new CarryOverResult();

        string formerSettings = Path.Combine(formerFolder, SettingsFile);
        string settings = Path.Combine(modFolder, SettingsFile);
        if (File.Exists(formerSettings) && !File.Exists(settings))
        {
            if (TryCopy(formerSettings, settings, result))
                result.Settings = true;
        }

        string formerMemories = Path.Combine(formerFolder, MemoryFolder);
        if (!Directory.Exists(formerMemories))
            return result;

        string[] files;
        try
        {
            files = Directory.GetFiles(formerMemories, "*", SearchOption.AllDirectories);
        }
        catch (Exception ex)
        {
            result.Problems.Add($"couldn't read '{formerMemories}': {ex.Message}");
            return result;
        }

        string memories = Path.Combine(modFolder, MemoryFolder);
        foreach (string source in files)
        {
            string target = Path.Combine(memories, Path.GetRelativePath(formerMemories, source));
            if (File.Exists(target))
            {
                // a second of slack, since some file systems keep times more coarsely than others
                if (!refresh || File.GetLastWriteTimeUtc(source) <= File.GetLastWriteTimeUtc(target).AddSeconds(1))
                    continue;
            }

            if (TryCopy(source, target, result))
                result.MemoryFiles++;
        }

        return result;
    }

    private static bool TryCopy(string source, string target, CarryOverResult result)
    {
        try
        {
            string? folder = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(folder))
                Directory.CreateDirectory(folder);

            File.Copy(source, target, overwrite: true);
            File.SetLastWriteTimeUtc(target, File.GetLastWriteTimeUtc(source));
            return true;
        }
        catch (Exception ex)
        {
            result.Problems.Add($"couldn't copy '{source}': {ex.Message}");
            return false;
        }
    }
}
