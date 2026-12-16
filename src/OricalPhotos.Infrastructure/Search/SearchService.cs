using OricalPhotos.Core.Abstractions;
using OricalPhotos.Core.Models;

namespace OricalPhotos.Infrastructure.Search;

internal sealed class SearchService : ISearchService
{
    private readonly IPhotoRepository _repository;

    public SearchService(IPhotoRepository repository) => _repository = repository;

    public Task<PhotoPage> SearchAsync(PhotoQuery query, CancellationToken cancellationToken)
        => _repository.QueryAsync(query, cancellationToken);
}
