using DeepArc.Core.Archives;

namespace DeepArc.App.ViewModels;

/// <summary>Sorted normalized paths let a folder find its entries without scanning unrelated files.</summary>
internal sealed class ArchivePathIndex
{
    private IndexedPath[] _paths = [];

    public void Clear() => _paths = [];

    public void Build(IReadOnlyList<ArchiveEntryInfo> entries)
    {
        _paths = new IndexedPath[entries.Count];
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            _paths[i] = new IndexedPath(entry.Name.Replace('\\', '/'), entry);
        }
        Array.Sort(_paths, static (left, right) =>
        {
            int byName = string.CompareOrdinal(left.Path, right.Path);
            return byName != 0 ? byName : left.Entry.Index.CompareTo(right.Entry.Index);
        });
    }

    public IEnumerable<IndexedPath> Under(string prefix)
    {
        int lower = 0;
        int upper = _paths.Length;
        while (lower < upper)
        {
            int middle = lower + (upper - lower) / 2;
            if (string.CompareOrdinal(_paths[middle].Path, prefix) < 0)
                lower = middle + 1;
            else
                upper = middle;
        }

        for (int i = lower; i < _paths.Length && _paths[i].Path.StartsWith(prefix, StringComparison.Ordinal); i++)
            yield return _paths[i];
    }

    internal readonly record struct IndexedPath(string Path, ArchiveEntryInfo Entry);
}
