using CosmicWin.Core;

namespace CosmicWin.Core.Tests;

public class SavedLayoutsTests
{
    [Fact]
    public void Layouts_survive_the_file_and_damage_is_ignored()
    {
        string path = Path.Combine(Path.GetTempPath(), $"cosmicwin-layouts-{Guid.NewGuid():N}.json");
        try
        {
            Assert.Null(SavedLayouts.Read(path));

            var saved = new SavedLayouts { AutoTiling = false };
            saved.Workspaces.Add(new(Guid.NewGuid(), @"\\.\DISPLAY1", true, "H[0.5:1 0.5:2]",
                new() { new(1, 10, "notepad", false), new(2, 11, "explorer", true) }));
            SavedLayouts.Write(path, saved.ToJson());
            Assert.Equal(saved.ToJson(), SavedLayouts.Read(path)!.ToJson());

            SavedLayouts.Write(path, "{\"Workspaces\":[{}]}");
            Assert.Null(SavedLayouts.Read(path));
            SavedLayouts.Write(path, "not json");
            Assert.Null(SavedLayouts.Read(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
