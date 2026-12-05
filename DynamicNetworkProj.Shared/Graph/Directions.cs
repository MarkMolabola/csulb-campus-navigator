namespace DynamicNetworkProj.Shared.Graph;

/// <summary>One instruction in turn-by-turn directions.</summary>
public sealed record DirectionStep(string Heading, double Meters, CampusNode? Landmark, MapPoint End);

/// <summary>
/// Turns a route's sidewalk geometry into human directions: consecutive pieces that keep roughly the
/// same heading are merged into one leg ("Head north 120 m"), and each leg is described by the
/// nearest place at its end ("toward Liberal Arts 5").
/// </summary>
public static class Directions
{
    public static List<DirectionStep> Build(IReadOnlyList<MapPoint> line, IEnumerable<CampusNode> places,
                                            string? exclude = null, double turnDegrees = 40, double minLeg = 18)
    {
        // 1. legs of near-constant bearing
        var legs = new List<(double Bearing, double Len, MapPoint End)>();
        for (int i = 0; i + 1 < line.Count; i++)
        {
            double dx = line[i + 1].X - line[i].X, dy = line[i + 1].Y - line[i].Y;
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 0.01) continue;
            double bearing = Bearing(dx, dy);
            if (legs.Count > 0 && AngleDiff(legs[^1].Bearing, bearing) < turnDegrees)
            {
                var last = legs[^1];
                // length-weighted average heading (on the circle)
                double bx = Math.Sin(Rad(last.Bearing)) * last.Len + Math.Sin(Rad(bearing)) * len;
                double by = Math.Cos(Rad(last.Bearing)) * last.Len + Math.Cos(Rad(bearing)) * len;
                legs[^1] = ((Math.Atan2(bx, by) * 180 / Math.PI + 360) % 360, last.Len + len, line[i + 1]);
            }
            else
            {
                legs.Add((bearing, len, line[i + 1]));
            }
        }

        // 2. fold tiny jogs (crosswalk offsets, corners) into the previous leg
        var merged = new List<(double Bearing, double Len, MapPoint End)>();
        foreach (var leg in legs)
        {
            if (merged.Count > 0 && (leg.Len < minLeg || AngleDiff(merged[^1].Bearing, leg.Bearing) < turnDegrees))
                merged[^1] = (merged[^1].Len >= leg.Len ? merged[^1].Bearing : leg.Bearing, merged[^1].Len + leg.Len, leg.End);
            else
                merged.Add(leg);
        }

        // 3. describe each leg by the closest place to where it ends
        var candidates = places.Where(p => !p.IsJunction && p.Id != exclude).ToList();
        return merged.Select(l =>
        {
            var near = candidates.MinBy(p => Dist(p.Point, l.End));
            return new DirectionStep(Compass(l.Bearing), l.Len, near is not null && Dist(near.Point, l.End) < 90 ? near : null, l.End);
        }).ToList();
    }

    /// <summary>Bearing in degrees clockwise from north, for a step of (dx east, dy south).</summary>
    public static double Bearing(double dx, double dy) => (Math.Atan2(dx, -dy) * 180 / Math.PI + 360) % 360;

    public static string Compass(double bearing)
    {
        string[] dirs = { "north", "northeast", "east", "southeast", "south", "southwest", "west", "northwest" };
        return dirs[(int)Math.Round(bearing / 45) % 8];
    }

    private static double AngleDiff(double a, double b)
    {
        double d = Math.Abs(a - b) % 360;
        return d > 180 ? 360 - d : d;
    }

    private static double Rad(double deg) => deg * Math.PI / 180;
    private static double Dist(MapPoint a, MapPoint b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));
}
