using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using OricalPhotos.Core.Abstractions;
using OricalPhotos.Core.Models;
using OricalPhotos.Core.Plugins;
using OricalPhotos.Core.Text;
using OricalPhotos.Infrastructure.DependencyInjection;

namespace OricalPhotos.Tests;

public sealed class TextHelperTests
{
    [Theory]
    [InlineData("été plage", "\"été\"* AND \"plage\"*")]
    [InlineData("  ", null)]
    [InlineData("vacances", "\"vacances\"*")]
    public void FtsQuery_QuotesTokens(string input, string? expected)
        => Assert.Equal(expected, FtsQuery.Build(input));

    [Fact]
    public void RenamePattern_AppliesTokensAndStripsInvalidCharacters()
    {
        var name = RenamePattern.Apply("{date:yyyy}_{camera}_{index:000}", "IMG:1.jpg", "2024-06-01T15:04:05", "Canon EOS/R", 7);
        Assert.Equal("2024_Canon-EOS_R_007.jpg", name);
    }

    [Fact]
    public void Hamming_CountsDifferentBits()
    {
        Assert.Equal(0, PerceptualHashMath.Hamming(0b1010, 0b1010));
        Assert.Equal(2, PerceptualHashMath.Hamming(0b1111, 0b1100));
    }
}

public sealed class LibraryPipelineTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "orical-tests", Guid.NewGuid().ToString("N"));
    private readonly ServiceProvider _services;

    public LibraryPipelineTests()
    {
        Directory.CreateDirectory(_root);
        var services = new ServiceCollection();
        services.AddOricalPhotos(Path.Combine(_root, "data"));
        services.AddSingleton<FakeEmbedding>();
        services.AddSingleton<IEmbeddingProvider>(provider => provider.GetRequiredService<FakeEmbedding>());
        _services = services.BuildServiceProvider();
    }

    [Fact]
    public async Task Index_Search_Duplicates_Backup_AndRecycle()
    {
        var library = Path.Combine(_root, "library");
        var backup = Path.Combine(_root, "backup");
        Directory.CreateDirectory(library);
        var original = Path.Combine(library, "vacances-ete.jpg");
        var copy = Path.Combine(library, "vacances-ete-copie.jpg");
        await CreateJpegAsync(original);
        File.Copy(original, copy);
        await File.WriteAllBytesAsync(Path.Combine(library, "shot.CR2"), new byte[64].Concat(TinyJpeg).ToArray());
        await File.WriteAllTextAsync(Path.Combine(library, "casse.jpg"), "pas une image");

        var indexing = _services.GetRequiredService<IIndexingService>();
        var progress = new List<IndexProgress>();
        await indexing.IndexLibraryAsync(library, new Progress<IndexProgress>(progress.Add), CancellationToken.None);

        Assert.Contains(progress, item => item.IsCompleted);
        Assert.True(progress[^1].Processed >= 2);

        var second = new List<IndexProgress>();
        await indexing.IndexLibraryAsync(library, new Progress<IndexProgress>(second.Add), CancellationToken.None);
        Assert.True(second[^1].Skipped >= 2);

        var search = _services.GetRequiredService<ISearchService>();
        var byName = await search.SearchAsync(new PhotoQuery { SearchText = "vacances", IncludeTotal = true }, CancellationToken.None);
        Assert.Equal(2, byName.TotalCount);
        Assert.True(File.Exists(byName.Items[0].ThumbnailPath));

        var raw = await search.SearchAsync(new PhotoQuery { SearchText = "shot", IncludeTotal = true }, CancellationToken.None);
        Assert.Equal(1, raw.TotalCount);
        Assert.True(File.Exists(raw.Items[0].ThumbnailPath));

        var broken = await search.SearchAsync(new PhotoQuery { OnlyNeedsFix = true }, CancellationToken.None);
        Assert.Contains(broken.Items, item => item.FileName == "casse.jpg");

        var repository = _services.GetRequiredService<IPhotoRepository>();
        var photo = byName.Items[0];
        await repository.SetCurationAsync([photo.Id], 4, 1, "plage", true, CancellationToken.None);
        var sidecar = await File.ReadAllTextAsync(photo.FilePath + ".xmp");
        Assert.Contains("xmp:Rating=\"4\"", sidecar, StringComparison.Ordinal);
        Assert.Contains("plage", sidecar, StringComparison.Ordinal);
        var curated = await repository.GetDetailsAsync(photo.Id, CancellationToken.None);
        Assert.Equal(4, curated!.Rating);
        Assert.Equal(1, curated.Flag);

        var albums = await repository.GetAlbumsAsync(CancellationToken.None);
        Assert.Contains(albums, album => album.Kind == "smart" && album.Name.StartsWith("Dossier", StringComparison.Ordinal));

        await repository.AddManualTagAsync(photo.Id, "été", CancellationToken.None);
        var byTag = await search.SearchAsync(new PhotoQuery { SearchText = "ete" }, CancellationToken.None);
        Assert.Contains(byTag.Items, item => item.Id == photo.Id);

        var embedding = await repository.GetEmbeddingAsync(photo.Id, "test.embed", CancellationToken.None);
        Assert.NotNull(embedding);
        Assert.Equal([1f, 2f, 3f], embedding);

        var duplicates = _services.GetRequiredService<IDuplicateService>();
        var groups = await duplicates.RebuildExactAsync(CancellationToken.None);
        Assert.Equal(1, groups);
        var listed = await duplicates.GetGroupsAsync(DuplicateKind.Exact, CancellationToken.None);
        Assert.Single(listed);
        Assert.Equal(2, listed[0].Members.Count);

        var files = _services.GetRequiredService<IPhotoFileService>();
        var deleted = await files.SoftDeleteManyAsync([photo.Id], CancellationToken.None);
        Assert.Equal(1, deleted.Succeeded);
        var details = await repository.GetDetailsAsync(photo.Id, CancellationToken.None);
        Assert.NotNull(details);
        Assert.True(details!.IsDeleted);
        Assert.False(File.Exists(photo.FilePath));
        Assert.True(File.Exists(details.RecyclePath));

        var restored = await files.RestoreAsync(photo.Id, CancellationToken.None);
        Assert.Equal(1, restored.Succeeded);
        Assert.True(File.Exists(photo.FilePath));

        var backupService = _services.GetRequiredService<IBackupService>();
        var firstBackup = await backupService.RunAsync(library, backup, progress: null, CancellationToken.None);
        Assert.True(firstBackup.Copied >= 1);
        var secondBackup = await backupService.RunAsync(library, backup, progress: null, CancellationToken.None);
        Assert.True(secondBackup.Skipped >= 1);
        Assert.Equal(0, secondBackup.Copied);
    }

    public void Dispose()
    {
        _services.Dispose();
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static readonly byte[] TinyJpeg = Convert.FromBase64String(
        "/9j/4AAQSkZJRgABAQEAYABgAAD/2wBDAAMCAgMCAgMDAwMEAwMEBQgFBQQEBQoHBwYIDAoMDAsKCwsNDhIQDQ4RDgsLEBYQERMUFRUVDA8XGBYUGBIUFRT/2wBDAQMEBAUEBQkFBQkUDQsNFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBT/wAARCAAgADADASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwDl6KKK/qA/kwKKKKACiiigAooooAKKKKACiiigD//Z");

    private static Task CreateJpegAsync(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return File.WriteAllBytesAsync(path, TinyJpeg);
    }

    private sealed class FakeEmbedding : IEmbeddingProvider
    {
        public string Id => "test.embed";
        public string DisplayName => "Test";
        public string Description => "Vecteur factice.";
        public PluginCapability Capabilities => PluginCapability.Embedding;
        public int Dimensions => 3;
        public ValueTask<float[]?> ComputeAsync(AnalysisRequest request, CancellationToken cancellationToken)
            => ValueTask.FromResult<float[]?>([1f, 2f, 3f]);
    }
}
