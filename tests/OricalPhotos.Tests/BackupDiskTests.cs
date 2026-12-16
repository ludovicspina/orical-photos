using OricalPhotos.Infrastructure.Backup;

namespace OricalPhotos.Tests;

public class BackupDiskTests
{
    [Fact]
    public void Locate_follows_the_disk_when_its_letter_changes()
    {
        VolumeInfo[] volumes = [new(@"F:\", "A1B2-C3D4", "KINGSTON")];

        var path = BackupDisk.Locate("A1B2-C3D4", "Photos", @"E:\Photos", volumes);

        Assert.Equal(@"F:\Photos", path);
    }

    [Fact]
    public void Locate_refuses_another_disk_on_the_same_letter()
    {
        VolumeInfo[] volumes = [new(@"E:\", "FFFF-0000", "AUTRE")];

        Assert.Null(BackupDisk.Locate("A1B2-C3D4", "Photos", @"E:\Photos", volumes));
    }

    [Fact]
    public void Overlaps_library_when_the_folder_is_inside_it()
    {
        Assert.True(BackupDisk.OverlapsLibrary(@"C:\Images\Sauvegarde", @"C:\Images"));
        Assert.False(BackupDisk.OverlapsLibrary(@"D:\Sauvegarde", @"C:\Images"));
    }
}
