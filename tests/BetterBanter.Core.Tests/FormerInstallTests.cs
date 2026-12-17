using BetterBanter.Core.Memory;

namespace BetterBanter.Core.Tests;

public class FormerInstallTests : IDisposable
{
    private readonly string mods = Path.Combine(Path.GetTempPath(), "betterbanter-mods-" + Guid.NewGuid().ToString("N"));

    private string Former => Path.Combine(this.mods, "TownTalk");

    private string Current => Path.Combine(this.mods, "BetterBanter");

    public FormerInstallTests()
    {
        Directory.CreateDirectory(this.Former);
        Directory.CreateDirectory(this.Current);
    }

    public void Dispose()
    {
        if (Directory.Exists(this.mods))
            Directory.Delete(this.mods, recursive: true);
    }

    private static void Write(string path, string text, DateTime? writtenUtc = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        if (writtenUtc != null)
            File.SetLastWriteTimeUtc(path, writtenUtc.Value);
    }

    [Fact]
    public void The_old_folder_is_found_beside_the_new_one()
    {
        Assert.Equal(this.Former, FormerInstall.FindBeside(this.Current));
        Assert.Equal(this.Former, FormerInstall.FindBeside(this.Current + Path.DirectorySeparatorChar));
    }

    [Fact]
    public void A_mod_still_sitting_in_the_old_folder_has_nothing_to_bring_over()
    {
        Assert.Null(FormerInstall.FindBeside(this.Former));
    }

    [Fact]
    public void Nothing_is_found_when_the_mod_was_never_installed_under_the_old_name()
    {
        Directory.Delete(this.Former);

        Assert.Null(FormerInstall.FindBeside(this.Current));
    }

    [Fact]
    public void Settings_and_memories_come_across_and_the_old_folder_is_left_as_it_was()
    {
        Write(Path.Combine(this.Former, "config.json"), """{ "ApiKey": "kept" }""");
        Write(Path.Combine(this.Former, "memories", "Farm_123", "Abigail.json"), "abigail");
        Write(Path.Combine(this.Former, "memories", "Farm_123", "story.json"), "story");
        Write(Path.Combine(this.Former, "memories", "Other_456", "Sam.json"), "sam");
        Write(Path.Combine(this.Former, "TownTalk.dll"), "the old mod itself, which is not wanted");

        CarryOverResult result = FormerInstall.CarryOver(this.Former, this.Current, refresh: false);

        Assert.True(result.Settings);
        Assert.Equal(3, result.MemoryFiles);
        Assert.Empty(result.Problems);
        Assert.Equal("""{ "ApiKey": "kept" }""", File.ReadAllText(Path.Combine(this.Current, "config.json")));
        Assert.Equal("abigail", File.ReadAllText(Path.Combine(this.Current, "memories", "Farm_123", "Abigail.json")));
        Assert.Equal("story", File.ReadAllText(Path.Combine(this.Current, "memories", "Farm_123", "story.json")));
        Assert.Equal("sam", File.ReadAllText(Path.Combine(this.Current, "memories", "Other_456", "Sam.json")));
        Assert.False(File.Exists(Path.Combine(this.Current, "TownTalk.dll")));

        Assert.True(File.Exists(Path.Combine(this.Former, "config.json")));
        Assert.True(File.Exists(Path.Combine(this.Former, "memories", "Farm_123", "Abigail.json")));
    }

    [Fact]
    public void Settings_already_in_the_new_folder_are_never_replaced()
    {
        Write(Path.Combine(this.Former, "config.json"), "old", DateTime.UtcNow);
        Write(Path.Combine(this.Current, "config.json"), "new", DateTime.UtcNow.AddDays(-30));

        CarryOverResult result = FormerInstall.CarryOver(this.Former, this.Current, refresh: true);

        Assert.False(result.Settings);
        Assert.Equal("new", File.ReadAllText(Path.Combine(this.Current, "config.json")));
    }

    [Fact]
    public void Once_this_mod_has_taken_over_its_own_memories_are_never_replaced()
    {
        Write(Path.Combine(this.Former, "memories", "Farm_123", "Abigail.json"), "old", DateTime.UtcNow);
        Write(Path.Combine(this.Former, "memories", "Farm_123", "Sam.json"), "sam");
        Write(Path.Combine(this.Current, "memories", "Farm_123", "Abigail.json"), "new", DateTime.UtcNow.AddDays(-30));

        CarryOverResult result = FormerInstall.CarryOver(this.Former, this.Current, refresh: false);

        Assert.Equal(1, result.MemoryFiles);
        Assert.Equal("new", File.ReadAllText(Path.Combine(this.Current, "memories", "Farm_123", "Abigail.json")));
        Assert.Equal("sam", File.ReadAllText(Path.Combine(this.Current, "memories", "Farm_123", "Sam.json")));
    }

    [Fact]
    public void While_the_old_mod_is_still_the_one_writing_its_newer_memories_win()
    {
        DateTime now = DateTime.UtcNow;
        Write(Path.Combine(this.Former, "memories", "Farm_123", "Abigail.json"), "written today by the old mod", now);
        Write(Path.Combine(this.Current, "memories", "Farm_123", "Abigail.json"), "copied last week", now.AddDays(-7));
        Write(Path.Combine(this.Former, "memories", "Farm_123", "Sam.json"), "unchanged", now.AddDays(-7));
        Write(Path.Combine(this.Current, "memories", "Farm_123", "Sam.json"), "unchanged", now.AddDays(-7));

        CarryOverResult result = FormerInstall.CarryOver(this.Former, this.Current, refresh: true);

        Assert.Equal(1, result.MemoryFiles);
        Assert.Equal("written today by the old mod", File.ReadAllText(Path.Combine(this.Current, "memories", "Farm_123", "Abigail.json")));

        // and a second pass finds nothing left to do
        Assert.Equal(0, FormerInstall.CarryOver(this.Former, this.Current, refresh: true).MemoryFiles);
    }

    [Fact]
    public void An_old_folder_with_nothing_in_it_brings_nothing()
    {
        CarryOverResult result = FormerInstall.CarryOver(this.Former, this.Current, refresh: false);

        Assert.False(result.Any);
        Assert.False(File.Exists(Path.Combine(this.Current, "config.json")));
        Assert.False(Directory.Exists(Path.Combine(this.Current, "memories")));
    }
}
