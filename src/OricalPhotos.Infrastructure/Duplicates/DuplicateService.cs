using OricalPhotos.Core.Abstractions;
using OricalPhotos.Core.Models;
using OricalPhotos.Core.Text;

namespace OricalPhotos.Infrastructure.Duplicates;

/// <summary>
/// Doublons exacts par SHA-256, et proches par dHash.
/// Le rapprochement perceptuel est un clustering single-link : deux photos sont
/// dans le même groupe si une chaîne de voisins (distance de Hamming sous le seuil)
/// les relie. Chaque photo n'est comparée qu'à une fenêtre de candidats par bande
/// de 16 bits, ce qui reste raisonnable au-delà de 100 000 fichiers.
/// </summary>
internal sealed class DuplicateService : IDuplicateService
{
    private const int CandidateWindow = 300;
    private readonly IPhotoRepository _repository;

    public DuplicateService(IPhotoRepository repository) => _repository = repository;

    public Task<IReadOnlyList<DuplicateGroup>> GetGroupsAsync(DuplicateKind? kind, CancellationToken cancellationToken)
        => _repository.GetDuplicateGroupsAsync(kind, cancellationToken);

    public async Task<int> RebuildExactAsync(CancellationToken cancellationToken)
    {
        var hashes = await _repository.GetContentHashesAsync(cancellationToken).ConfigureAwait(false);
        var groups = new List<DuplicateGroupDraft>();
        List<DuplicateMemberRef>? current = null;
        string? key = null;
        foreach (var entry in hashes)
        {
            if (!string.Equals(key, entry.Hash, StringComparison.Ordinal))
            {
                Flush(groups, key, current);
                key = entry.Hash;
                current = [];
            }

            current!.Add(new DuplicateMemberRef(entry.Id, 0));
        }

        Flush(groups, key, current);
        await _repository.ReplaceDuplicateGroupsAsync(DuplicateKind.Exact, groups, cancellationToken).ConfigureAwait(false);
        return groups.Count;
    }

    public async Task<int> RebuildPerceptualAsync(int threshold, IProgress<IndexProgress>? progress, CancellationToken cancellationToken)
    {
        var limit = Math.Clamp(threshold, 0, 32);
        var entries = await _repository.GetPerceptualHashesAsync(cancellationToken).ConfigureAwait(false);
        var parents = new Dictionary<long, long>(entries.Count);
        var buckets = new Dictionary<(int Band, int Value), List<int>>();

        for (var index = 0; index < entries.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = entries[index];
            var candidates = new HashSet<int>();
            foreach (var band in PerceptualHashMath.Bands(entry.Hash))
            {
                if (!buckets.TryGetValue(band, out var list))
                    continue;
                var start = Math.Max(0, list.Count - CandidateWindow);
                for (var cursor = start; cursor < list.Count; cursor++)
                    candidates.Add(list[cursor]);
            }

            foreach (var candidate in candidates)
            {
                var other = entries[candidate];
                var distance = PerceptualHashMath.Hamming(entry.Hash, other.Hash);
                if (distance <= limit)
                    Union(parents, entry.Id, other.Id);
            }

            foreach (var band in PerceptualHashMath.Bands(entry.Hash))
            {
                if (!buckets.TryGetValue(band, out var list))
                {
                    list = [];
                    buckets[band] = list;
                }

                list.Add(index);
            }

            if (index % 500 == 0)
            {
                progress?.Report(new IndexProgress("analyze", entries.Count, index, 0, 0, null, false));
            }
        }

        var byId = new Dictionary<long, ulong>(entries.Count);
        foreach (var entry in entries)
            byId[entry.Id] = entry.Hash;

        var components = new Dictionary<long, List<(long Id, int Distance)>>();
        foreach (var entry in entries)
        {
            var root = Find(parents, entry.Id);
            if (!components.TryGetValue(root, out var members))
            {
                members = [];
                components[root] = members;
            }

            var distance = PerceptualHashMath.Hamming(entry.Hash, byId[root]);
            members.Add((entry.Id, distance));
        }

        var groups = components.Values
            .Where(static members => members.Count > 1)
            .Select(members => new DuplicateGroupDraft(
                "phash",
                members.Select(member => new DuplicateMemberRef(member.Id, member.Distance)).ToList()))
            .ToList();

        await _repository.ReplaceDuplicateGroupsAsync(DuplicateKind.Perceptual, groups, cancellationToken).ConfigureAwait(false);
        progress?.Report(new IndexProgress("done", entries.Count, entries.Count, 0, 0, null, true));
        return groups.Count;
    }

    private static void Flush(List<DuplicateGroupDraft> groups, string? key, List<DuplicateMemberRef>? members)
    {
        if (key is null || members is null || members.Count < 2)
            return;
        groups.Add(new DuplicateGroupDraft(key, members));
    }

    private static long Find(Dictionary<long, long> parents, long id)
    {
        if (!parents.TryGetValue(id, out var parent))
        {
            parents[id] = id;
            return id;
        }

        if (parent == id)
            return id;

        var root = Find(parents, parent);
        parents[id] = root;
        return root;
    }

    private static void Union(Dictionary<long, long> parents, long left, long right)
    {
        var leftRoot = Find(parents, left);
        var rightRoot = Find(parents, right);
        if (leftRoot != rightRoot)
            parents[rightRoot] = leftRoot;
    }
}
