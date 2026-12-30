using System.Security.Cryptography;

namespace EmuDOS.Core.Library;

/// <summary>Finds games that show the very same cover image under different titles: a sign that a
/// sequel was given the cover of another game in its series.</summary>
public static class SharedCovers
{
    /// <summary>The items whose cover file is identical to that of an item with another title.</summary>
    public static IReadOnlyList<T> Find<T>(IEnumerable<T> items, Func<T, string> title, Func<T, string> coverPath)
    {
        ArgumentNullException.ThrowIfNull(items);
        return items
            .Select(item => (Item: item, Hash: HashOf(coverPath(item))))
            .Where(x => x.Hash is not null)
            .GroupBy(x => x.Hash, x => x.Item)
            .Where(g => g.Select(title).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
            .SelectMany(g => g)
            .ToList();
    }

    private static string? HashOf(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(file));
        }
        catch (IOException)
        {
            return null; // no cover, or not readable right now
        }
    }
}
