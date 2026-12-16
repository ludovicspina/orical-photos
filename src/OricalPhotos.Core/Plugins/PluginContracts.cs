using OricalPhotos.Core.Models;

namespace OricalPhotos.Core.Plugins;

/// <summary>
/// Capacités qu'une extension pourra déclarer. Le socle gratuit n'embarque pas
/// d'extension payante : il expose seulement ces contrats.
/// </summary>
[Flags]
public enum PluginCapability
{
    None = 0,
    Analysis = 1,
    Embedding = 2,
    BackupDestination = 4,
    Search = 8
}

public interface IPhotoPlugin
{
    string Id { get; }
    string DisplayName { get; }
    string Description { get; }
    PluginCapability Capabilities { get; }
}

/// <summary>Produit des tags ou des annotations à partir d'une photo déjà lue.</summary>
public interface IAnalysisPlugin : IPhotoPlugin
{
    IReadOnlyList<string> Analyze(AnalysisRequest request);
}

/// <summary>
/// Prépare la recherche visuelle. Aucune implémentation n'est fournie dans le socle :
/// un module ultérieur pourra enregistrer un fournisseur et remplir photo_embeddings.
/// </summary>
public interface IEmbeddingProvider : IPhotoPlugin
{
    int Dimensions { get; }
    ValueTask<float[]?> ComputeAsync(AnalysisRequest request, CancellationToken cancellationToken);
}

/// <summary>Destination de sauvegarde alternative (cloud, disque chiffré, etc.).</summary>
public interface IBackupDestination : IPhotoPlugin
{
    ValueTask CopyAsync(string sourcePath, string relativePath, CancellationToken cancellationToken);
}
