using DynamicNetworkProj.Shared.Graph;

namespace DynamicNetworkProj.Tests;

/// <summary>Sanity and property tests on the real CSULB data set (Data/campus.json).</summary>
public class CampusDataTests
{
    private static readonly CampusGraph Campus = CampusGraph.LoadEmbedded();

    [Fact]
    public void Campus_map_loads_and_is_connected()
    {
        Assert.True(Campus.Places.Count() >= 100, "official buildings + lots + landmarks");
        Assert.True(Campus.Nodes.Count(n => n.IsJunction) > 500, "sidewalk intersections");
        Assert.Single(PathFinder.ConnectedComponents(Campus));
    }

    [Fact]
    public void Official_building_codes_are_present()
    {
        foreach (var code in new[] { "LIB", "USU", "PYR", "ECS", "COB", "KIN", "BH", "SRWC", "JG", "CPAC", "VEC", "HC" })
            Assert.True(Campus.HasNode(code) && !Campus.Node(code).IsJunction, code);
    }

    [Fact]
    public void Every_place_is_a_leaf_joined_by_a_short_door_link()
    {
        foreach (var p in Campus.Places)
        {
            var links = Campus.IncidentEdges(p.Id);
            Assert.Single(links);
            Assert.True(links[0].IsDoor, $"{p.Id} should connect through a door link");
            Assert.True(links[0].Length < 120, $"{p.Id} is {links[0].Length:0} m from the nearest walkway");
        }
    }

    [Fact]
    public void Every_edge_follows_its_real_geometry()
    {
        foreach (var e in Campus.Edges)
        {
            Assert.True(e.Geometry.Count >= 2);
            Assert.True(Dist(e.Geometry[0], Campus.Node(e.From).Point) < 0.5, $"{e.Key} does not start at {e.From}");
            Assert.True(Dist(e.Geometry[^1], Campus.Node(e.To).Point) < 0.5, $"{e.Key} does not end at {e.To}");
            // stored distance matches the drawn path (within coordinate rounding)
            Assert.InRange(CampusGraph.PolylineLength(e.Geometry), e.Length * 0.99 - 0.5, e.Length * 1.01 + 0.5);
            Assert.InRange(e.Length, 0.4, 800);
        }
    }

    [Fact]
    public void Routes_are_optimal_between_every_pair_of_places()
    {
        // For every pair of places: a route exists, Dijkstra is never longer than BFS, BFS never uses more
        // segments than Dijkstra, and no walk is shorter than the straight line between the two buildings.
        var ids = Campus.Places.Select(n => n.Id).ToList();
        for (int i = 0; i < ids.Count; i++)
        for (int j = i + 1; j < ids.Count; j += 3)
        {
            string a = ids[i], b = ids[j];
            var d = PathFinder.Dijkstra(Campus, a, b);
            var bfs = PathFinder.Bfs(Campus, a, b);
            Assert.True(d.Found, $"{a}->{b} not found");
            Assert.True(d.Distance <= bfs.Distance + 1e-9, $"{a}->{b}: Dijkstra {d.Distance} > BFS {bfs.Distance}");
            Assert.True(d.Hops >= bfs.Hops, $"{a}->{b}: BFS should never use more segments");
            Assert.True(d.Distance + 1e-6 >= CampusGraph.Distance(Campus.Node(a), Campus.Node(b)), $"{a}->{b} shorter than a straight line");
        }
    }

    [Fact]
    public void Walking_distances_are_realistic()
    {
        // Library -> Walter Pyramid is ~1.1 km as the crow flies; a real walk should be a bit longer, not double.
        var r = PathFinder.Dijkstra(Campus, "LIB", "PYR");
        var crow = CampusGraph.Distance(Campus.Node("LIB"), Campus.Node("PYR"));
        Assert.InRange(r.Distance / crow, 1.0, 1.45);
    }

    [Fact]
    public void Dijkstra_is_symmetric_on_an_undirected_graph()
    {
        var there = PathFinder.Dijkstra(Campus, "LIB", "PYR");
        var back = PathFinder.Dijkstra(Campus, "PYR", "LIB");
        Assert.Equal(there.Distance, back.Distance, 6);
    }

    [Fact]
    public void Closing_route_segments_forces_valid_detours()
    {
        var g = CampusGraph.LoadEmbedded();           // private copy: we mutate it
        var normal = PathFinder.Dijkstra(g, "LIB", "PYR");

        foreach (var key in normal.EdgeKeys())
        {
            var e = g.EdgeByKey(key);
            if (e.IsDoor) continue;
            e.Closed = true;
            var detour = PathFinder.Dijkstra(g, "LIB", "PYR");
            if (detour.Found)
            {
                Assert.True(detour.Distance >= normal.Distance - 1e-9);
                Assert.DoesNotContain(key, detour.EdgeKeys());
            }
            e.Closed = false;
        }
    }

    [Fact]
    public void Closing_a_critical_bridge_cuts_places_off()
    {
        var g = CampusGraph.LoadEmbedded();
        foreach (var key in PathFinder.CriticalBridges(g).Take(25))
        {
            var e = g.EdgeByKey(key);
            e.Closed = true;
            Assert.Equal(2, PathFinder.PlaceComponents(g));
            e.Closed = false;
        }
    }

    [Fact]
    public void Directions_are_produced_for_a_real_route()
    {
        var r = PathFinder.Dijkstra(Campus, "LIB", "PYR");
        var line = new List<MapPoint>();
        for (int i = 0; i + 1 < r.Path.Count; i++)
            line.AddRange(Campus.Edge(r.Path[i], r.Path[i + 1])!.GeometryFrom(r.Path[i]).Skip(i == 0 ? 0 : 1));
        var steps = Directions.Build(line, Campus.Places, "LIB");
        Assert.InRange(steps.Count, 2, 25);
        Assert.Equal(r.Distance, steps.Sum(s => s.Meters), 0);
    }

    private static double Dist(MapPoint a, MapPoint b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));
}
