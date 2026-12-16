using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using OricalPhotos.Core.Abstractions;
using OricalPhotos.Core.Models;
using OricalPhotos.Core.Text;

namespace OricalPhotos.Infrastructure.Imaging;

internal sealed class Sha256ContentHasher : IContentHasher
{
    public async Task<string> HashAsync(string filePath, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 128 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash);
    }
}

/// <summary>
/// Vignette JPEG et dHash. Les RAW passent par l'aperçu embarqué, le reste par WIC.
/// </summary>
internal sealed class ThumbnailService : IThumbnailService
{
    private readonly IAppPaths _paths;
    private readonly ILogger<ThumbnailService> _logger;

    public ThumbnailService(IAppPaths paths, ILogger<ThumbnailService> logger)
    {
        _paths = paths;
        _logger = logger;
        DropStripedCache();
    }

    /// <summary>Les vignettes BGRA rayées sont jetées une fois. L'index les recrée.</summary>
    private void DropStripedCache()
    {
        const string stampName = "bgr24";
        Directory.CreateDirectory(_paths.ThumbnailDirectory);
        var stampPath = Path.Combine(_paths.ThumbnailDirectory, "codec.txt");
        if (File.Exists(stampPath) && File.ReadAllText(stampPath).Trim() == stampName)
            return;

        var failed = false;
        foreach (var file in Directory.EnumerateFiles(_paths.ThumbnailDirectory, "*.jpg", SearchOption.AllDirectories))
        {
            try
            {
                File.Delete(file);
            }
            catch (IOException)
            {
                failed = true;
            }
        }

        if (!failed)
            File.WriteAllText(stampPath, stampName);
    }

    public Task<ThumbnailResult> CreateAsync(string filePath, string contentHash, int size, int? orientation, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var bounded = Math.Clamp(size, 96, 512);
        try
        {
            var decoded = Decode(filePath, bounded, orientation ?? 1);
            if (decoded is null)
                return Task.FromResult<ThumbnailResult>(default);

            var bitmap = decoded.Value;
            var hash = WicCodec.DifferenceHash(bitmap);
            var thumbPath = _paths.ThumbnailPathFor(contentHash);
            if (!File.Exists(thumbPath))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(thumbPath)!);
                WicCodec.SaveJpeg(bitmap, thumbPath);
            }

            return Task.FromResult(new ThumbnailResult(thumbPath, hash, bitmap.SourceWidth, bitmap.SourceHeight));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or COMException or ArgumentException)
        {
            _logger.LogDebug(exception, "Vignette ignorée pour {Path}", filePath);
            return Task.FromResult<ThumbnailResult>(default);
        }
    }

    private static WicCodec.Bitmap? Decode(string filePath, int size, int orientation)
    {
        if (PhotoFormats.IsRaw(filePath))
        {
            var preview = EmbeddedJpeg.ExtractLargest(filePath);
            if (preview is null || !WicCodec.TryDecodeBytes(preview, size, out var rawBitmap))
                return null;
            return rawBitmap;
        }

        return WicCodec.TryDecodeFile(filePath, size, orientation, out var bitmap) ? bitmap : null;
    }
}
