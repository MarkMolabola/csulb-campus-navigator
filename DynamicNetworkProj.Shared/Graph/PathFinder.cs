namespace DynamicNetworkProj.Shared.Graph;

public enum RouteAlgorithm
{
    /// <summary>Dijkstra's algorithm: minimises total walking distance (weighted shortest path).</summary>
    Dijkstra,
    /// <summary>Breadth-first search: minimises the number of hops (unweighted shortest path).</summary>
    Bfs,
}

/// <summary>Result of a route query.</summary>
public sealed class RouteResult
{
    public static readonly RouteResult NotFound = new() { Found = false };

    public bool Found { get; init; }
    /// <summary>Node ids from start to end (inclusive).</summary>
    public IReadOnlyList<string> Path { get; init; } = Array.Empty<string>();
    /// <summary>Total length in metres.</summary>
    public double Distance { get; init; }
    public int Hops => Math.Max(0, Path.Count - 1);
    /// <summary>Nodes the algorithm settled/dequeued, in order. Shows how much of the graph was explored.</summary>
    public IReadOnlyList<string> Explored { get; init; } = Array.Empty<string>();

    public IEnumerable<string> EdgeKeys()
    {
        for (int i = 0; i + 1 < Path.Count; i++)
            yield return CampusEdge.EdgeKey(Path[i], Path[i + 1]);
    }
}

/// <summary>Routing and connectivity algorithms over a <see cref="CampusGraph"/>. Closed edges are always skipped.</summary>
public static class PathFinder
{
    public static RouteResult FindRoute(CampusGraph g, string start, string end, RouteAlgorithm algorithm) =>
        algorithm == RouteAlgorithm.Bfs ? Bfs(g, start, end) : Dijkstra(g, start, end);

    /// <summary>
    /// Dijkstra's shortest-path algorithm with a binary-heap priority queue: O((V + E) log V).
    /// dist[s] = 0; repeatedly settle the unsettled node u with the smallest dist[u] and relax
    /// every open edge (u, v): if dist[u] + w(u, v) &lt; dist[v] then dist[v] = dist[u] + w(u, v), prev[v] = u.
    /// </summary>
    public static RouteResult Dijkstra(CampusGraph g, string start, string end)
    {
        Validate(g, start, end);

        var dist = new Dictionary<string, double> { [start] = 0 };
        var prev = new Dictionary<string, string>();
        var settled = new HashSet<string>();
        var explored = new List<string>();
        var pq = new PriorityQueue<string, double>();
        pq.Enqueue(start, 0);

        while (pq.TryDequeue(out var u, out var du))
        {
            if (!settled.Add(u)) continue;          // stale queue entry (lazy deletion)
            explored.Add(u);
            if (u == end) break;                    // the target's distance is final once it is settled

            foreach (var e in g.OpenEdges(u))
            {
                var v = e.Other(u);
                if (settled.Contains(v)) continue;
                double alt = du + e.Length;
                if (alt < dist.GetValueOrDefault(v, double.PositiveInfinity))
                {
                    dist[v] = alt;
                    prev[v] = u;
                    pq.Enqueue(v, alt);
                }
            }
        }

        if (!dist.ContainsKey(end)) return new RouteResult { Found = false, Explored = explored };
        return new RouteResult { Found = true, Path = Rebuild(prev, start, end), Distance = dist[end], Explored = explored };
    }

    /// <summary>Breadth-first search: finds the route with the fewest edges (ignores distances). O(V + E).</summary>
    public static RouteResult Bfs(CampusGraph g, string start, string end)
    {
        Validate(g, start, end);

        var prev = new Dictionary<string, string>();
        var seen = new HashSet<string> { start };
        var explored = new List<string>();
        var queue = new Queue<string>();
        queue.Enqueue(start);

        while (queue.Count > 0)
        {
            var u = queue.Dequeue();
            explored.Add(u);
            if (u == end) break;
            // Visit neighbours closest-first so ties between equal-hop routes favour shorter walks.
            foreach (var e in g.OpenEdges(u).OrderBy(e => e.Length))
            {
                var v = e.Other(u);
                if (seen.Add(v))
                {
                    prev[v] = u;
                    queue.Enqueue(v);
                }
            }
        }

        if (!seen.Contains(end)) return new RouteResult { Found = false, Explored = explored };
        var path = Rebuild(prev, start, end);
        double d = 0;
        for (int i = 0; i + 1 < path.Count; i++) d += g.Edge(path[i], path[i + 1])!.Length;
        return new RouteResult { Found = true, Path = path, Distance = d, Explored = explored };
    }

    /// <summary>Connected components over open edges (each component is a list of node ids).</summary>
    public static List<List<string>> ConnectedComponents(CampusGraph g)
    {
        var seen = new HashSet<string>();
        var components = new List<List<string>>();
        foreach (var n in g.Nodes)
        {
            if (!seen.Add(n.Id)) continue;
            var comp = new List<string>();
            var stack = new Stack<string>();
            stack.Push(n.Id);
            while (stack.Count > 0)
            {
                var u = stack.Pop();
                comp.Add(u);
                foreach (var e in g.OpenEdges(u))
                    if (seen.Add(e.Other(u))) stack.Push(e.Other(u));
            }
            components.Add(comp);
        }
        return components;
    }

    /// <summary>
    /// Bridges: open edges whose removal would disconnect part of the campus (Tarjan's low-link algorithm, O(V + E)).
    /// These are the critical walkways — closing one of them cuts some buildings off entirely.
    /// </summary>
    public static HashSet<string> Bridges(CampusGraph g)
    {
        var disc = new Dictionary<string, int>();
        var low = new Dictionary<string, int>();
        var bridges = new HashSet<string>();
        int time = 0;

        foreach (var root in g.Nodes.Select(n => n.Id))
        {
            if (disc.ContainsKey(root)) continue;
            // Iterative DFS to avoid deep recursion. Frame = (node, edge used to enter it, next incident-edge index).
            var stack = new Stack<(string Node, CampusEdge? Via, int Index)>();
            disc[root] = low[root] = time++;
            stack.Push((root, null, 0));

            while (stack.Count > 0)
            {
                var (u, via, i) = stack.Pop();
                var incident = g.IncidentEdges(u);
                if (i < incident.Count)
                {
                    stack.Push((u, via, i + 1));
                    var e = incident[i];
                    if (e.Closed || ReferenceEquals(e, via)) continue;
                    var v = e.Other(u);
                    if (!disc.ContainsKey(v))
                    {
                        disc[v] = low[v] = time++;
                        stack.Push((v, e, 0));
                    }
                    else
                    {
                        low[u] = Math.Min(low[u], disc[v]);   // back edge
                    }
                }
                else if (via is not null)
                {
                    // u is finished: propagate low-link to its DFS parent.
                    var parent = via.Other(u);
                    low[parent] = Math.Min(low[parent], low[u]);
                    if (low[u] > disc[parent]) bridges.Add(via.Key);
                }
            }
        }
        return bridges;
    }

    /// <summary>
    /// Bridges that actually cut places off: closing one leaves at least one place on each side.
    /// Door links (a single building's connection to its sidewalk) are excluded to keep the overlay meaningful.
    /// </summary>
    public static HashSet<string> CriticalBridges(CampusGraph g)
    {
        var result = new HashSet<string>();
        var bridges = Bridges(g);
        if (bridges.Count == 0) return result;
        var componentOf = new Dictionary<string, int>();
        var placesIn = new List<int>();
        foreach (var comp in ConnectedComponents(g))
        {
            foreach (var id in comp) componentOf[id] = placesIn.Count;
            placesIn.Add(comp.Count(id => !g.Node(id).IsJunction));
        }
        foreach (var key in bridges)
        {
            var e = g.EdgeByKey(key);
            if (e.IsDoor) continue;
            // places reachable from one end without crossing the bridge
            e.Closed = true;
            int side = 0;
            var seen = new HashSet<string> { e.From };
            var stack = new Stack<string>();
            stack.Push(e.From);
            while (stack.Count > 0)
            {
                var u = stack.Pop();
                if (!g.Node(u).IsJunction) side++;
                foreach (var x in g.OpenEdges(u))
                    if (seen.Add(x.Other(u))) stack.Push(x.Other(u));
            }
            e.Closed = false;
            int total = placesIn[componentOf[e.From]];
            if (side > 0 && side < total) result.Add(key);
        }
        return result;
    }

    /// <summary>Number of connected parts that contain at least one place (junction-only scraps are ignored).</summary>
    public static int PlaceComponents(CampusGraph g) =>
        ConnectedComponents(g).Count(c => c.Any(id => !g.Node(id).IsJunction));

    private static void Validate(CampusGraph g, string start, string end)
    {
        if (!g.HasNode(start)) throw new ArgumentException($"Unknown start node '{start}'.");
        if (!g.HasNode(end)) throw new ArgumentException($"Unknown end node '{end}'.");
    }

    private static List<string> Rebuild(Dictionary<string, string> prev, string start, string end)
    {
        var path = new List<string> { end };
        while (path[^1] != start) path.Add(prev[path[^1]]);
        path.Reverse();
        return path;
    }
}
