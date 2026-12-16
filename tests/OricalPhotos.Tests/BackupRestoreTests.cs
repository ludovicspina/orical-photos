using OricalPhotos.Infrastructure.Backup;

namespace OricalPhotos.Tests;

public class BackupRestoreTests
{
    [Fact]
    public void Import_copies_only_the_photos_missing_from_the_library()
    {
        var root = Path.Combine(Path.GetTempPath(), "orical-restore", Guid.NewGuid().ToString("N"));
        var backup = Path.Combine(root, "backup");
        var library = Path.Combine(root, "library");
        Directory.CreateDirectory(Path.Combine(backup, "2024"));
        Directory.CreateDirectory(Path.Combine(backup, ".orical"));
        Directory.CreateDirectory(Path.Combine(library, "2024"));
        File.WriteAllText(Path.Combine(backup, "2024", "deja.jpg"), "meme");
        File.WriteAllText(Path.Combine(library, "2024", "deja.jpg"), "meme");
        File.WriteAllText(Path.Combine(backup, "2024", "perdue.jpg"), "retour");
        File.WriteAllText(Path.Combine(backup, ".orical", "rapport.json"), "{}");

        try
        {
            var report = BackupRestore.ImportMissing(backup, library);

            Assert.Equal(1, report.Copied);
            Assert.Equal(1, report.AlreadyThere);
            Assert.Equal("retour", File.ReadAllText(Path.Combine(library, "2024", "perdue.jpg")));
            Assert.False(File.Exists(Path.Combine(library, ".orical", "rapport.json")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
