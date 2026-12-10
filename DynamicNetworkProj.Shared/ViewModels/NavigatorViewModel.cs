using DynamicNetworkProj.Shared.Graph;

namespace DynamicNetworkProj.Shared.ViewModels;

/// <summary>
/// ViewModel for the navigator page. Holds everything the screen shows (start, destination, route,
/// closures, network stats) and the actions the user can take. It knows nothing about Razor, SVG or
/// JavaScript, so it can be unit-tested without a browser.
/// <para>Model: <see cref="CampusGraph"/>, <see cref="PathFinder"/>, <see cref="Directions"/>.
/// View: Pages/Home.razor.</para>
/// </summary>
public sealed class NavigatorViewModel : ViewModelBase
{
    public static readonly string[] TypeOrder = { "academic", "services", "food", "landmark", "housing", "athletics", "parking" };

    private readonly Random _rng;
    private readonly Dictionary<string, string> _edgeLabels;

    private string? _startId;
    private string? _endId;
    private RouteAlgorithm _algorithm = RouteAlgorithm.Dijkstra;
    private string _layer = "retro";
    private bool _showExplored;
    private bool _showBridges;
    private bool _showLabels = true;

    public NavigatorViewModel(CampusGraph graph, CampusMap map, Random? rng = null)
    {
        Graph = graph;
        Map = map;
        _rng = rng ?? new Random();

        PlaceGroups = graph.Places
            .OrderBy(n => Array.IndexOf(TypeOrder, n.Type)).ThenBy(n => n.Name)
            .GroupBy(n => n.Type).ToList();
        PlaceCount = graph.Places.Count();
        _edgeLabels = BuildEdgeLabels(graph);
        Recalculate(frame: false);
    }

    // ------------------------------------------------------------ model access (read-only for the view)

    public CampusGraph Graph { get; }
    public CampusMap Map { get; }

    /// <summary>Places grouped by type, for the From/To pickers.</summary>
    public IReadOnlyList<IGrouping<string, CampusNode>> PlaceGroups { get; }
    public int PlaceCount { get; }
    public int JunctionCount => Graph.Nodes.Count - PlaceCount;

    // ------------------------------------------------------------ user selections

    public string? StartId
    {
        get => _startId;
        set { if (SetProperty(ref _startId, string.IsNullOrEmpty(value) ? null : value)) Recalculate(frame: true); }
    }

    public string? EndId
    {
        get => _endId;
        set { if (SetProperty(ref _endId, string.IsNullOrEmpty(value) ? null : value)) Recalculate(frame: true); }
    }

    public RouteAlgorithm Algorithm
    {
        get => _algorithm;
        set { if (SetProperty(ref _algorithm, value)) Recalculate(frame: false); }
    }

    /// <summary>Map background: "retro" or "official".</summary>
    public string Layer { get => _layer; set => SetProperty(ref _layer, value); }
    public bool ShowExplored { get => _showExplored; set => SetProperty(ref _showExplored, value); }
    public bool ShowBridges { get => _showBridges; set => SetProperty(ref _showBridges, value); }
    public bool ShowLabels { get => _showLabels; set => SetProperty(ref _showLabels, value); }

    public CampusNode? Start => _startId is null ? null : Graph.Node(_startId);
    public CampusNode? End => _endId is null ? null : Graph.Node(_endId);
    public string AlgorithmName => _algorithm == RouteAlgorithm.Dijkstra ? "Dijkstra" : "BFS";

    // ------------------------------------------------------------ results (recomputed by Recalculate)

    public RouteResult? Route { get; private set; }
    /// <summary>The same query with every path open, to measure the detour caused by closures.</summary>
    public RouteResult? Baseline { get; private set; }
    public IReadOnlyList<MapPoint> RouteLine { get; private set; } = Array.Empty<MapPoint>();
    public IReadOnlyList<DirectionStep> Steps { get; private set; } = Array.Empty<DirectionStep>();
    public IReadOnlySet<string> RouteEdges { get; private set; } = new HashSet<string>();
    public IReadOnlySet<string> RouteNodes { get; private set; } = new HashSet<string>();
    public IReadOnlySet<string> ExploredNodes { get; private set; } = new HashSet<string>();
    public IReadOnlySet<string> CriticalBridges { get; private set; } = new HashSet<string>();
    public int PlaceParts { get; private set; } = 1;

    /// <summary>Places in drawing order: A and B last so they sit on top.</summary>
    public IReadOnlyList<CampusNode> PlacesInDrawOrder { get; private set; } = Array.Empty<CampusNode>();

    public bool HasQuery => _startId is not null && _endId is not null;
    public bool RouteFound => Route is { Found: true };
    public int ClosedCount => Graph.ClosedCount;
    public int OpenSegmentCount => Graph.Edges.Count - Graph.ClosedCount;
    public IEnumerable<CampusEdge> ClosedEdges => Graph.Edges.Where(e => e.Closed).OrderBy(e => e.Key);

    /// <summary>Extra metres walked because of closures, or null when nothing is closed or there is no route.</summary>
    public double? DetourMeters =>
        RouteFound && Baseline is { Found: true } && Graph.ClosedCount > 0 ? Route!.Distance - Baseline.Distance : null;

    /// <summary>Changes of direction along the route (what a walker notices).</summary>
    public int TurnCount => Math.Max(0, Steps.Count - 1);
    /// <summary>Edges on the route (what BFS minimises). Shown for both algorithms so they can be compared.</summary>
    public int SegmentCount => Route?.Hops ?? 0;

    public bool CanSwap => _startId is not null || _endId is not null;
    public bool CanCloseOnRoute => RouteFound && Route!.Hops > 0;
    public bool CanReopen => Graph.ClosedCount > 0;

    /// <summary>
    /// Raised when the view should zoom to the new route (after picking a start or destination).
    /// Arguments are the route's bounding box: min corner, max corner.
    /// </summary>
    public event Action<MapPoint, MapPoint>? FrameRouteRequested;

    // ------------------------------------------------------------ commands

    /// <summary>Tap on a place: the first tap sets A, the second sets B, a third starts over.</summary>
    public void SelectPlace(string id)
    {
        if (_startId is null) _startId = id;
        else if (_endId is null && id != _startId) _endId = id;
        else { _startId = id; _endId = null; }
        Recalculate(frame: true);
    }

    public void Swap()
    {
        (_startId, _endId) = (_endId, _startId);
        Recalculate(frame: false);
    }

    /// <summary>Closes an open walkway or reopens a closed one.</summary>
    public void ToggleEdge(CampusEdge edge)
    {
        edge.Closed = !edge.Closed;
        Recalculate(frame: false);
    }

    public void ReopenAll()
    {
        Graph.OpenAll();
        Recalculate(frame: false);
    }

    /// <summary>Closes the longest segment of the current route, forcing the router to find an alternative.</summary>
    public CampusEdge? CloseLongestOnRoute()
    {
        if (!CanCloseOnRoute) return null;
        var victim = Route!.EdgeKeys().Select(Graph.EdgeByKey).Where(e => !e.IsDoor)
            .OrderByDescending(e => e.Length).FirstOrDefault();
        if (victim is null) return null;
        victim.Closed = true;
        Recalculate(frame: false);
        return victim;
    }

    /// <summary>Closes <paramref name="count"/> random walkways longer than 25 m (never a building's door link).</summary>
    public void CloseRandom(int count)
    {
        var open = Graph.Edges.Where(e => !e.Closed && !e.IsDoor && e.Length > 25).ToList();
        for (int i = 0; i < count && open.Count > 0; i++)
        {
            var idx = _rng.Next(open.Count);
            open[idx].Closed = true;
            open.RemoveAt(idx);
        }
        Recalculate(frame: false);
    }

    // ------------------------------------------------------------ display helpers

    public string EdgeLabel(CampusEdge e) => _edgeLabels.GetValueOrDefault(e.Key, "Walkway");

    public static string FormatDistance(double m) => m >= 1000 ? $"{m / 1000:0.00} km" : $"{m:0} m";

    public string FormatTime(double m)
    {
        var min = m / Graph.WalkingSpeedMetersPerMinute;
        return min < 1 ? "<1 min" : $"{Math.Round(min):0} min";
    }

    public static string TypeLabel(string type) => type switch
    {
        "academic" => "Academic",
        "services" => "Services",
        "food" => "Food",
        "landmark" => "Landmarks",
        "housing" => "Housing",
        "athletics" => "Athletics",
        "parking" => "Parking",
        _ => "Other",
    };

    // ------------------------------------------------------------ routing

    private void Recalculate(bool frame)
    {
        Route = Baseline = null;
        if (_startId is not null && _endId is not null)
        {
            Route = PathFinder.FindRoute(Graph, _startId, _endId, _algorithm);
            Baseline = WithAllPathsOpen(() => PathFinder.FindRoute(Graph, _startId, _endId, _algorithm));
        }

        RouteEdges = RouteFound ? Route!.EdgeKeys().ToHashSet() : new HashSet<string>();
        RouteNodes = RouteFound ? Route!.Path.ToHashSet() : new HashSet<string>();
        RouteLine = RouteFound ? BuildRouteLine(Route!).ToList() : Array.Empty<MapPoint>();
        Steps = Route is { Found: true, Hops: > 0 } ? Directions.Build(RouteLine, Graph.Places, _startId) : Array.Empty<DirectionStep>();
        ExploredNodes = Route?.Explored.ToHashSet() ?? new HashSet<string>();
        PlaceParts = PathFinder.PlaceComponents(Graph);
        CriticalBridges = PathFinder.CriticalBridges(Graph);
        PlacesInDrawOrder = Graph.Places.OrderBy(n => n.Id == _startId || n.Id == _endId ? 1 : 0).ToList();

        OnPropertyChanged(string.Empty);   // everything derived may have changed

        if (frame && Route is { Found: true, Hops: > 0 } && RouteLine.Count > 0)
        {
            FrameRouteRequested?.Invoke(
                new MapPoint(RouteLine.Min(p => p.X), RouteLine.Min(p => p.Y)),
                new MapPoint(RouteLine.Max(p => p.X), RouteLine.Max(p => p.Y)));
        }
    }

    private T WithAllPathsOpen<T>(Func<T> query)
    {
        var closed = Graph.Edges.Where(e => e.Closed).ToList();
        if (closed.Count == 0) return query();
        foreach (var e in closed) e.Closed = false;
        try { return query(); }
        finally { foreach (var e in closed) e.Closed = true; }
    }

    /// <summary>The full walking line of a route: each edge's sidewalk geometry, oriented in travel direction.</summary>
    private IEnumerable<MapPoint> BuildRouteLine(RouteResult route)
    {
        if (route.Path.Count == 1) { yield return Graph.Node(route.Path[0]).Point; yield break; }
        for (int i = 0; i + 1 < route.Path.Count; i++)
        {
            var pts = Graph.Edge(route.Path[i], route.Path[i + 1])!.GeometryFrom(route.Path[i]);
            foreach (var p in i == 0 ? pts : pts.Skip(1)) yield return p;
        }
    }

    /// <summary>Names each sidewalk segment after the closest place, e.g. "Walkway near Brotman Hall".</summary>
    private static Dictionary<string, string> BuildEdgeLabels(CampusGraph graph)
    {
        var places = graph.Places.ToList();
        return graph.Edges.ToDictionary(e => e.Key, e =>
        {
            if (e.IsDoor) return $"Entrance path to {graph.Node(graph.Node(e.From).IsJunction ? e.To : e.From).Name}";
            var m = e.Midpoint();
            var near = places.MinBy(p => (p.X - m.X) * (p.X - m.X) + (p.Y - m.Y) * (p.Y - m.Y))!;
            var kind = e.Kind is "service" or "residential" or "unclassified" or "tertiary" or "secondary" ? "Road"
                     : e.Kind == "steps" ? "Steps" : "Walkway";
            return $"{kind} near {near.Name}";
        });
    }
}
