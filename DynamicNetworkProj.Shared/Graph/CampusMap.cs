using System.Text.Json;

namespace DynamicNetworkProj.Shared.Graph;

/// <summary>
/// Background map data (Data/campus-map.json): real campus geometry from OpenStreetMap as SVG path data
/// in the same local metre coordinates as <see cref="CampusGraph"/>, plus the placement of the
/// georeferenced official CSULB map image.
/// </summary>
public sealed class CampusMap
{
    public double MinX { get; private init; }
    public double MinY { get; private init; }
    public double MaxX { get; private init; }
    public double MaxY { get; private init; }
    public double Width => MaxX - MinX;
    public double Height => MaxY - MinY;

    /// <summary>Layer name (boundary, buildings, grass, parking, footways, ...) -> SVG path "d" string.</summary>
    public IReadOnlyDictionary<string, string> Layers { get; private init; } = new Dictionary<string, string>();

    public string OfficialHref { get; private init; } = "";
    public double OfficialX { get; private init; }
    public double OfficialY { get; private init; }
    public double OfficialWidth { get; private init; }
    public double OfficialHeight { get; private init; }

    public string Layer(string name) => Layers.GetValueOrDefault(name, "");

    public static CampusMap LoadEmbedded()
    {
        using var stream = typeof(CampusMap).Assembly.GetManifestResourceStream("campus-map.json")
            ?? throw new InvalidOperationException("Embedded resource campus-map.json not found.");
        using var doc = JsonDocument.Parse(stream);
        var root = doc.RootElement;
        var b = root.GetProperty("bounds");
        var o = root.GetProperty("official");
        return new CampusMap
        {
            MinX = b.GetProperty("minX").GetDouble(),
            MinY = b.GetProperty("minY").GetDouble(),
            MaxX = b.GetProperty("maxX").GetDouble(),
            MaxY = b.GetProperty("maxY").GetDouble(),
            Layers = root.GetProperty("layers").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? ""),
            OfficialHref = o.GetProperty("href").GetString() ?? "",
            OfficialX = o.GetProperty("x").GetDouble(),
            OfficialY = o.GetProperty("y").GetDouble(),
            OfficialWidth = o.GetProperty("width").GetDouble(),
            OfficialHeight = o.GetProperty("height").GetDouble(),
        };
    }
}
