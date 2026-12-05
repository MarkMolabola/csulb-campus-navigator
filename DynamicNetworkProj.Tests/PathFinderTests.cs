using DynamicNetworkProj.Shared.Graph;

namespace DynamicNetworkProj.Tests;

/// <summary>
/// Tests on a small hand-made graph whose answers can be checked by hand:
///
///        1       1
///    A ----- B ----- C ----- D ----- E
///     \_____________/   1       1
///            5
///
/// Shortest A→C is A-B-C (2), fewest hops A→C is A-C (1 hop, 5 m).
/// C-D and D-E are bridges: closing either one disconnects E.
/// </summary>
public class PathFinderTests
{
    private const string SmallGraph = """
    {
      "name": "Test",
      "nodes": [
        { "id": "A", "lat": 0, "lon": 0 }, { "id": "B", "lat": 0, "lon": 0 }, { "id": "C", "lat": 0, "lon": 0 },
        { "id": "D", "lat": 0, "lon": 0 }, { "id": "E", "lat": 0, "lon": 0 }
      ],
      "edges": [
        { "from": "A", "to": "B", "distance": 1 },
        { "from": "B", "to": "C", "distance": 1 },
        { "from": "A", "to": "C", "distance": 5 },
        { "from": "C", "to": "D", "distance": 1 },
        { "from": "D", "to": "E", "distance": 1 }
      ]
    }
    """;

    private static CampusGraph Small() => CampusGraph.LoadJson(SmallGraph);

    [Fact]
    public void Dijkstra_prefers_shorter_distance_over_fewer_hops()
    {
        var r = PathFinder.Dijkstra(Small(), "A", "C");
        Assert.True(r.Found);
        Assert.Equal(new[] { "A", "B", "C" }, r.Path);
        Assert.Equal(2, r.Distance, 6);
    }

    [Fact]
    public void Bfs_prefers_fewer_hops()
    {
        var r = PathFinder.Bfs(Small(), "A", "C");
        Assert.Equal(new[] { "A", "C" }, r.Path);
        Assert.Equal(1, r.Hops);
        Assert.Equal(5, r.Distance, 6);
    }

    [Fact]
    public void Closing_a_path_forces_a_detour()
    {
        var g = Small();
        g.SetClosed("B", "C", true);
        var r = PathFinder.Dijkstra(g, "A", "E");
        Assert.Equal(new[] { "A", "C", "D", "E" }, r.Path);
        Assert.Equal(7, r.Distance, 6);
    }

    [Fact]
    public void Reopening_restores_the_original_route()
    {
        var g = Small();
        g.SetClosed("B", "C", true);
        g.OpenAll();
        Assert.Equal(new[] { "A", "B", "C", "D", "E" }, PathFinder.Dijkstra(g, "A", "E").Path);
    }

    [Fact]
    public void Closing_a_bridge_disconnects_the_graph()
    {
        var g = Small();
        g.SetClosed("C", "D", true);
        var r = PathFinder.Dijkstra(g, "A", "E");
        Assert.False(r.Found);
        Assert.Empty(r.Path);
        Assert.Equal(2, PathFinder.ConnectedComponents(g).Count);
        Assert.False(PathFinder.Bfs(g, "A", "E").Found);
    }

    [Fact]
    public void Same_start_and_end_is_a_zero_length_route()
    {
        var r = PathFinder.Dijkstra(Small(), "B", "B");
        Assert.True(r.Found);
        Assert.Equal(new[] { "B" }, r.Path);
        Assert.Equal(0, r.Distance);
    }

    [Fact]
    public void Bridges_are_detected()
    {
        var g = Small();
        Assert.Equal(new HashSet<string> { "C|D", "D|E" }, PathFinder.Bridges(g));

        // Removing A-B breaks the triangle, so every remaining edge becomes a bridge.
        g.SetClosed("A", "B", true);
        Assert.Equal(new HashSet<string> { "A|C", "B|C", "C|D", "D|E" }, PathFinder.Bridges(g));
    }

    [Fact]
    public void Door_links_are_not_reported_as_critical_bridges()
    {
        // Two places (P, Q) each hang off a junction by a door link; the junctions are joined by one walkway.
        var g = CampusGraph.LoadJson("""
        {
          "nodes": [
            { "id": "P", "type": "academic" }, { "id": "Q", "type": "food" },
            { "id": "j1", "type": "junction" }, { "id": "j2", "type": "junction" }
          ],
          "edges": [
            { "from": "P", "to": "j1", "distance": 5, "kind": "door" },
            { "from": "Q", "to": "j2", "distance": 5, "kind": "door" },
            { "from": "j1", "to": "j2", "distance": 50 }
          ]
        }
        """);
        Assert.Equal(3, PathFinder.Bridges(g).Count);                        // every edge is a bridge...
        Assert.Equal(new HashSet<string> { "j1|j2" }, PathFinder.CriticalBridges(g));   // ...but only the walkway matters
        Assert.Equal(2, g.Places.Count());
    }

    [Fact]
    public void Directions_merge_straight_stretches_and_split_at_turns()
    {
        // 100 m north (in two pieces), then 50 m east: two legs.
        var line = new List<MapPoint> { new(0, 0), new(0, -60), new(1, -100), new(51, -100) };
        var steps = Directions.Build(line, Array.Empty<CampusNode>());
        Assert.Equal(2, steps.Count);
        Assert.Equal("north", steps[0].Heading);
        Assert.Equal("east", steps[1].Heading);
        Assert.Equal(150, steps.Sum(s => s.Meters), 0);
    }

    [Fact]
    public void Unknown_nodes_are_rejected()
    {
        Assert.Throws<ArgumentException>(() => PathFinder.Dijkstra(Small(), "A", "Z"));
        Assert.Throws<ArgumentException>(() => CampusGraph.LoadJson(
            """{ "nodes": [ { "id": "A" } ], "edges": [ { "from": "A", "to": "Q" } ] }"""));
    }

    [Fact]
    public void Duplicate_edges_are_rejected()
    {
        Assert.Throws<ArgumentException>(() => CampusGraph.LoadJson(
            """{ "nodes": [ { "id": "A" }, { "id": "B" } ], "edges": [ { "from": "A", "to": "B" }, { "from": "B", "to": "A" } ] }"""));
    }
}
