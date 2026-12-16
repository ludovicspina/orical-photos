using OricalPhotos.Core.Text;

namespace OricalPhotos.Tests;

public class PhoneMediaTests
{
    [Theory]
    [InlineData("DCIM/IMG_0001.HEIC", true)]
    [InlineData(@"\\phone\card\photo.CR2", true)]
    [InlineData("clip.MOV", true)]
    [InlineData("notes.txt", false)]
    public void Phone_media_is_a_photo_or_a_video(string path, bool expected)
    {
        Assert.Equal(expected, PhotoFormats.IsPhoneMedia(path));
    }
}
