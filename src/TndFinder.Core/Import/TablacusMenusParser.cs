using TndFinder.Core.Model;

namespace TndFinder.Core.Import;

/// <summary>menus.xml の Favorites 節。Item の Name が表示名、テキストがパス (未加工)。</summary>
public static class TablacusMenusParser
{
    public static IReadOnlyList<Favorite> ParseFavorites(Stream xml)
    {
        var root = TablacusXml.Load(xml).Root;
        var favorites = root?.Element("Favorites");
        if (favorites is null) return Array.Empty<Favorite>();

        var result = new List<Favorite>();
        foreach (var item in favorites.Elements("Item"))
        {
            var path = Paths.PathNormalizer.TrimPath(item.Value);
            if (path.Length == 0) continue;
            result.Add(new Favorite
            {
                Name = TablacusXml.Attr(item, "Name") ?? path,
                Path = path,
            });
        }
        return result;
    }
}
