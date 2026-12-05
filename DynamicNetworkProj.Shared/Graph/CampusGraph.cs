using System.Text.Json;

namespace DynamicNetworkProj.Shared.Graph;

/// <summary>A position on the map in metres (x = east, y = south) relative to the campus origin.</summary>
public readonly record struct MapPoint(double X, double Y);

/// <summary>A point of interest on campus (building, food spot, parking lot, landmark...).</summary>
public sealed class CampusNode
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Type { get; init; }
    public double Lat { get; init; }
    public double Lon { get; init; }

    /// <summary>Projected position in metres (x = east, y = south) relative to the campus origin.</summary>
    public double X { get; internal set; }
    public double Y { get; internal set; }
    public MapPoint Point => new(X, Y);

    /// <summary>
    /// Sidewalk intersections are nodes too (so routes follow real paths and closures are physical),
    /// but they are hidden in the UI: only places can be picked as start or destination.
    /// </summary>
    public bool IsJunction => Type == "junction";
}

/// <summary>
/// An undirected walkway between two nodes. Its weight is the real walking distance in metres,
/// and <see cref="Geometry"/> is the actual sidewalk route it follows (from <see cref="From"/> to <see cref="To"/>).
/// </summary>
public sealed class CampusEdge
{
    public required string From { get; init; }
    public required string To { get; init; }
    public double Length { get; internal set; }

    /// <summary>OSM path type: footway, service, steps, ... or "door" for the short link from a building to its sidewalk.</summary>
    public string Kind { get; internal set; } = "footway";
    public bool IsDoor => Kind == "door";

    public IReadOnlyList<MapPoint> Geometry { get; internal set; } = Array.Empty<MapPoint>();

    /// <summary>True when the path is closed (construction, event, ...). Closed edges are ignored by routing.</summary>
    public bool Closed { get; set; }

    public string Key => EdgeKey(From, To);
    public string Other(string id) => id == From ? To : From;

    /// <summary>The route geometry oriented so it starts at <paramref name="startId"/>.</summary>
    public IEnumerable<MapPoint> GeometryFrom(string startId) => startId == From ? Geometry : Geometry.Reverse();

    /// <summary>The point halfway along the walkway (by distance, not by vertex count).</summary>
    public MapPoint Midpoint()
    {
        var g = Geometry;
        if (g.Count == 0) return default;
        double half = CampusGraph.PolylineLength(g) / 2, run = 0;
        for (int i = 0; i + 1 < g.Count; i++)
        {
            double seg = Math.Sqrt(Math.Pow(g[i + 1].X - g[i].X, 2) + Math.Pow(g[i + 1].Y - g[i].Y, 2));
            if (run + seg >= half && seg > 0)
            {
                double t = (half - run) / seg;
                return new MapPoint(g[i].X + (g[i + 1].X - g[i].X) * t, g[i].Y + (g[i + 1].Y - g[i].Y) * t);
            }
            run += seg;
        }
        return g[0];
    }

    public static string EdgeKey(string a, string b) => string.CompareOrdinal(a, b) < 0 ? $"{a}|{b}" : $"{b}|{a}";
}

/// <summary>
/// Weighted, undirected campus network G = (V, E).
/// V = places (buildings, food, parking, landmarks) + hidden sidewalk junctions,
/// E = sidewalk segments, w(e) = walking distance in metres.
/// </summary>
public sealed class CampusGraph
{
    private readonly Dictionary<string, CampusNode> _nodes = new();
    private readonly Dictionary<string, CampusEdge> _edges = new();
    private readonly Dictionary<string, List<CampusEdge>> _adjacency = new();

    public string Name { get; private set; } = "Campus";
    public double WalkingSpeedMetersPerMinute { get; private set; } = 80;
    public double OriginLat { get; private set; }
    public double OriginLon { get; private set; }

    public IReadOnlyCollection<CampusNode> Nodes => _nodes.Values;
    /// <summary>Points of interest only (no hidden sidewalk junctions).</summary>
    public IEnumerable<CampusNode> Places => _nodes.Values.Where(n => !n.IsJunction);
    public IReadOnlyCollection<CampusEdge> Edges => _edges.Values;
    public int ClosedCount => _edges.Values.Count(e => e.Closed);

    public CampusNode Node(string id) => _nodes[id];
    public bool HasNode(string id) => _nodes.ContainsKey(id);
    public CampusEdge? Edge(string a, string b) => _edges.GetValueOrDefault(CampusEdge.EdgeKey(a, b));
    public CampusEdge EdgeByKey(string key) => _edges[key];

    /// <summary>All edges touching <paramref name="id"/>, including closed ones.</summary>
    public IReadOnlyList<CampusEdge> IncidentEdges(string id) => _adjacency[id];

    /// <summary>Edges touching <paramref name="id"/> that are currently open.</summary>
    public IEnumerable<CampusEdge> OpenEdges(string id) => _adjacency[id].Where(e => !e.Closed);

    public void AddNode(CampusNode node)
    {
        _nodes.Add(node.Id, node);
        _adjacency[node.Id] = new List<CampusEdge>();
    }

    /// <summary>
    /// Adds an undirected edge. If <paramref name="length"/> is null the length of the geometry
    /// (or the straight-line distance when there is no geometry) is used.
    /// </summary>
    public CampusEdge AddEdge(string from, string to, double? length = null, IReadOnlyList<MapPoint>? geometry = null)
    {
        if (!_nodes.ContainsKey(from) || !_nodes.ContainsKey(to))
            throw new ArgumentException($"Edge {from}-{to} references an unknown node.");
        if (from == to)
            throw new ArgumentException($"Self-loop on {from} is not allowed.");

        var geo = geometry is { Count: >= 2 } ? geometry : new[] { _nodes[from].Point, _nodes[to].Point };
        var edge = new CampusEdge { From = from, To = to, Geometry = geo, Length = length ?? PolylineLength(geo) };
        if (!_edges.TryAdd(edge.Key, edge))
            throw new ArgumentException($"Duplicate edge {from}-{to}.");
        _adjacency[from].Add(edge);
        _adjacency[to].Add(edge);
        return edge;
    }

    public void SetClosed(string a, string b, bool closed)
    {
        var e = Edge(a, b) ?? throw new ArgumentException($"No edge {a}-{b}.");
        e.Closed = closed;
    }

    public void OpenAll()
    {
        foreach (var e in _edges.Values) e.Closed = false;
    }

    public static double Distance(CampusNode a, CampusNode b)
    {
        double dx = a.X - b.X, dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    public static double PolylineLength(IReadOnlyList<MapPoint> pts)
    {
        double d = 0;
        for (int i = 0; i + 1 < pts.Count; i++)
            d += Math.Sqrt(Math.Pow(pts[i + 1].X - pts[i].X, 2) + Math.Pow(pts[i + 1].Y - pts[i].Y, 2));
        return d;
    }

    // ------------------------------------------------------------------ projection

    private const double MetersPerDegLat = 110_574;

    /// <summary>
    /// Equirectangular projection around the origin (accurate to well under 1% at campus scale).
    /// Must match <c>xy()</c> in tools/build_campus_data.py so the map layers line up.
    /// </summary>
    public MapPoint Project(double lat, double lon) => new(
        (lon - OriginLon) * Math.Cos(OriginLat * Math.PI / 180) * 111_320,
        (OriginLat - lat) * MetersPerDegLat);

    // ------------------------------------------------------------------ loading

    /// <summary>Loads the CSULB network that is embedded in this assembly (Data/campus.json).</summary>
    public static CampusGraph LoadEmbedded()
    {
        using var stream = typeof(CampusGraph).Assembly.GetManifestResourceStream("campus.json")
            ?? throw new InvalidOperationException("Embedded resource campus.json not found.");
        return LoadJson(stream);
    }

    public static CampusGraph LoadJson(Stream json) =>
        FromDto(JsonSerializer.Deserialize<CampusDto>(json, JsonOptions) ?? throw new InvalidDataException("campus.json is empty."));

    public static CampusGraph LoadJson(string json) =>
        FromDto(JsonSerializer.Deserialize<CampusDto>(json, JsonOptions) ?? throw new InvalidDataException("campus JSON is empty."));

    private static CampusGraph FromDto(CampusDto dto)
    {
        var nodes = dto.Nodes ?? new();
        var g = new CampusGraph
        {
            Name = dto.Name ?? "Campus",
            WalkingSpeedMetersPerMinute = dto.WalkingSpeedMetersPerMinute > 0 ? dto.WalkingSpeedMetersPerMinute : 80,
            OriginLat = dto.Origin?.Lat ?? (nodes.Count > 0 ? nodes.Average(n => n.Lat) : 0),
            OriginLon = dto.Origin?.Lon ?? (nodes.Count > 0 ? nodes.Average(n => n.Lon) : 0),
        };

        foreach (var n in nodes)
        {
            var p = g.Project(n.Lat, n.Lon);
            g.AddNode(new CampusNode
            {
                Id = n.Id, Name = n.Name ?? n.Id, Type = n.Type ?? "other", Lat = n.Lat, Lon = n.Lon, X = p.X, Y = p.Y,
            });
        }

        foreach (var e in dto.Edges ?? new())
        {
            List<MapPoint>? geo = null;
            if (e.Path is { Count: >= 2 })
                geo = e.Path.Where(p => p.Length >= 2).Select(p => g.Project(p[0], p[1])).ToList();
            var edge = g.AddEdge(e.From, e.To, e.Distance, geo);
            edge.Closed = e.Closed;
            edge.Kind = string.IsNullOrEmpty(e.Kind) ? "footway" : e.Kind;
        }
        return g;
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private sealed class CampusDto
    {
        public string? Name { get; set; }
        public double WalkingSpeedMetersPerMinute { get; set; }
        public LatLonDto? Origin { get; set; }
        public List<NodeDto>? Nodes { get; set; }
        public List<EdgeDto>? Edges { get; set; }
    }

    private sealed class LatLonDto
    {
        public double Lat { get; set; }
        public double Lon { get; set; }
    }

    private sealed class NodeDto
    {
        public string Id { get; set; } = "";
        public string? Name { get; set; }
        public string? Type { get; set; }
        public double Lat { get; set; }
        public double Lon { get; set; }
    }

    private sealed class EdgeDto
    {
        public string From { get; set; } = "";
        public string To { get; set; } = "";
        public double? Distance { get; set; }
        public bool Closed { get; set; }
        public string? Kind { get; set; }
        /// <summary>The walkway route as [lat, lon] pairs from <see cref="From"/> to <see cref="To"/>.</summary>
        public List<double[]>? Path { get; set; }
    }
}
