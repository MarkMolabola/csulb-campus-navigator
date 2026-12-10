using System.ComponentModel;
using DynamicNetworkProj.Shared.Graph;
using DynamicNetworkProj.Shared.ViewModels;

namespace DynamicNetworkProj.Tests;

/// <summary>
/// Screen behaviour tested through the ViewModel, with no browser involved.
/// Each test gets a fresh graph because closures change it.
/// </summary>
public class NavigatorViewModelTests
{
    private static readonly CampusMap Map = CampusMap.LoadEmbedded();

    private static NavigatorViewModel NewViewModel(int seed = 427) =>
        new(CampusGraph.LoadEmbedded(), Map, new Random(seed));

    [Fact]
    public void Starts_with_no_route_and_an_intact_campus()
    {
        var vm = NewViewModel();
        Assert.False(vm.HasQuery);
        Assert.Null(vm.Route);
        Assert.Equal(0, vm.ClosedCount);
        Assert.Equal(1, vm.PlaceParts);
        Assert.False(vm.CanSwap);
        Assert.False(vm.CanReopen);
    }

    [Fact]
    public void Tapping_places_sets_A_then_B_then_starts_over()
    {
        var vm = NewViewModel();
        vm.SelectPlace("LIB");
        Assert.Equal("LIB", vm.StartId);
        Assert.Null(vm.EndId);

        vm.SelectPlace("PYR");
        Assert.Equal("PYR", vm.EndId);
        Assert.True(vm.RouteFound);
        Assert.NotEmpty(vm.Steps);

        vm.SelectPlace("USU");
        Assert.Equal("USU", vm.StartId);
        Assert.Null(vm.EndId);
        Assert.Null(vm.Route);
    }

    [Fact]
    public void Route_line_and_directions_match_the_route_distance()
    {
        var vm = NewViewModel();
        vm.StartId = "LIB";
        vm.EndId = "PYR";
        Assert.Equal(vm.Route!.Distance, CampusGraph.PolylineLength(vm.RouteLine), 0);
        Assert.Equal(vm.Route.Distance, vm.Steps.Sum(s => s.Meters), 0);
        Assert.Contains("LIB", vm.RouteNodes);
        Assert.Contains("PYR", vm.RouteNodes);
    }

    [Fact]
    public void Swap_reverses_the_trip_with_the_same_distance()
    {
        var vm = NewViewModel();
        vm.StartId = "ECS";
        vm.EndId = "USU";
        var there = vm.Route!.Distance;
        vm.Swap();
        Assert.Equal("USU", vm.StartId);
        Assert.Equal("ECS", vm.EndId);
        Assert.Equal(there, vm.Route!.Distance, 6);
    }

    [Fact]
    public void Closing_a_path_on_the_route_reports_a_detour()
    {
        var vm = NewViewModel();
        vm.StartId = "LIB";
        vm.EndId = "PYR";
        Assert.Null(vm.DetourMeters);           // nothing closed yet
        var normal = vm.Route!.Distance;

        var closed = vm.CloseLongestOnRoute();

        Assert.NotNull(closed);
        Assert.True(closed!.Closed);
        Assert.Equal(1, vm.ClosedCount);
        Assert.DoesNotContain(closed.Key, vm.RouteEdges);
        Assert.Equal(normal, vm.Baseline!.Distance, 6);
        Assert.True(vm.DetourMeters > 0);
    }

    [Fact]
    public void Reopen_all_restores_the_original_route()
    {
        var vm = NewViewModel();
        vm.StartId = "LIB";
        vm.EndId = "PYR";
        var normal = vm.Route!.Distance;
        vm.CloseLongestOnRoute();
        vm.CloseRandom(6);
        Assert.True(vm.CanReopen);

        vm.ReopenAll();

        Assert.Equal(0, vm.ClosedCount);
        Assert.Null(vm.DetourMeters);
        Assert.Equal(normal, vm.Route!.Distance, 6);
    }

    [Fact]
    public void Random_closures_never_close_a_building_entrance()
    {
        var vm = NewViewModel(seed: 1);
        vm.CloseRandom(20);
        Assert.Equal(20, vm.ClosedCount);
        Assert.All(vm.ClosedEdges, e => Assert.False(e.IsDoor));
    }

    [Fact]
    public void Toggling_a_walkway_twice_leaves_it_open()
    {
        var vm = NewViewModel();
        var edge = vm.Graph.Edges.First(e => !e.IsDoor);
        vm.ToggleEdge(edge);
        Assert.True(edge.Closed);
        vm.ToggleEdge(edge);
        Assert.False(edge.Closed);
        Assert.Equal(0, vm.ClosedCount);
    }

    [Fact]
    public void Cutting_off_a_destination_reports_no_route()
    {
        var vm = NewViewModel();
        vm.StartId = "LIB";
        vm.EndId = "PYR";
        vm.ToggleEdge(vm.Graph.IncidentEdges("PYR")[0]);   // close the Pyramid's only entrance

        Assert.True(vm.HasQuery);
        Assert.False(vm.RouteFound);
        Assert.True(vm.PlaceParts >= 2);
    }

    [Fact]
    public void BFS_minimises_segments_and_Dijkstra_minimises_distance()
    {
        var vm = NewViewModel();
        vm.StartId = "LIB";
        vm.EndId = "PYR";
        var dijkstra = vm.Route!;
        vm.Algorithm = RouteAlgorithm.Bfs;
        var bfs = vm.Route!;

        Assert.True(bfs.Hops <= dijkstra.Hops);
        Assert.True(dijkstra.Distance <= bfs.Distance + 1e-6);
    }

    [Fact]
    public void Turns_and_segments_are_reported_for_both_algorithms()
    {
        var vm = NewViewModel();
        Assert.Equal(0, vm.TurnCount);
        Assert.Equal(0, vm.SegmentCount);

        vm.StartId = "HC";
        vm.EndId = "ECS";
        foreach (var algorithm in new[] { RouteAlgorithm.Dijkstra, RouteAlgorithm.Bfs })
        {
            vm.Algorithm = algorithm;
            Assert.Equal(vm.Route!.Hops, vm.SegmentCount);
            Assert.Equal(vm.Steps.Count - 1, vm.TurnCount);
        }
    }

    [Fact]
    public void Horn_Center_to_ECS_shows_the_algorithms_trading_distance_for_segments()
    {
        var vm = NewViewModel();
        vm.StartId = "HC";
        vm.EndId = "ECS";
        var (walk, segments) = (vm.Route!.Distance, vm.SegmentCount);
        vm.Algorithm = RouteAlgorithm.Bfs;

        Assert.True(vm.SegmentCount < segments);
        Assert.True(vm.Route!.Distance > walk);
    }

    [Fact]
    public void Changes_notify_the_view_and_request_a_zoom_to_the_route()
    {
        var vm = NewViewModel();
        var changes = new List<string?>();
        (MapPoint Min, MapPoint Max)? frame = null;
        vm.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        vm.FrameRouteRequested += (min, max) => frame = (min, max);

        vm.StartId = "LIB";
        vm.EndId = "PYR";

        Assert.Contains(nameof(NavigatorViewModel.EndId), changes);
        Assert.NotNull(frame);
        Assert.True(frame!.Value.Min.X < frame.Value.Max.X);

        changes.Clear();
        vm.ShowBridges = true;
        Assert.Equal(new[] { nameof(NavigatorViewModel.ShowBridges) }, changes);
    }
}
