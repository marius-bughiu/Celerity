using CsCheck;

namespace Celerity.Tests.Collections;

/// <summary>
/// Generates radius queries whose points sit on the circle's edge to within a few units in the last place —
/// the inputs <see cref="SpatialGridDifferentialTests"/> and <see cref="KdTreeDifferentialTests"/> otherwise
/// avoid on purpose by drawing integer coordinates, which keeps every squared distance exact.
/// </summary>
/// <remarks>
/// Here the opposite is wanted (issue #710). Coordinates are multiples of <c>0.1</c>, which no
/// <see cref="double"/> represents exactly, and each point is placed straight across the circle from the
/// query along an axis, at the radius, then nudged by up to three ulps per coordinate. That is precisely where
/// a candidate box computed as <c>x - r</c> in floating point can round a hair inside a point the
/// squared-distance test still accepts. The oracle is that same test, evaluated the same way the collections
/// evaluate it, so the property pins agreement with the documented membership rule rather than with exact
/// arithmetic.
/// </remarks>
internal static class RadiusBoundaryCases
{
    internal static readonly Gen<(double X, double Y, double Radius, (double X, double Y)[] Points)> Gen = Scaled(1);

    /// <summary>
    /// The same cases with every coordinate and the radius multiplied by <paramref name="scale"/> before the
    /// nudges. At a scale around <c>1e-158</c> the squares are subnormal, where the squared test's rounding is
    /// absolute rather than relative — the regime the review of #711 found a purely relative padding missed.
    /// </summary>
    internal static Gen<(double X, double Y, double Radius, (double X, double Y)[] Points)> Scaled(double scale) =>
        CsCheck.Gen.Select(
            CsCheck.Gen.Int[10, 50],
            CsCheck.Gen.Int[10, 50],
            CsCheck.Gen.Int[1, 30],
            CsCheck.Gen.Select(CsCheck.Gen.Int[0, 3], CsCheck.Gen.Int[-3, 3], CsCheck.Gen.Int[-3, 3], CsCheck.Gen.Int[-3, 3]).Array[1, 12])
        .Select(spec =>
        {
            double x = Nudge(spec.Item1 * 0.1 * scale, spec.Item3 % 3);
            double y = Nudge(spec.Item2 * 0.1 * scale, -(spec.Item3 % 2));
            double radius = spec.Item3 * 0.1 * scale;

            var points = new (double X, double Y)[spec.Item4.Length];
            for (int i = 0; i < points.Length; i++)
            {
                (int direction, int along, int nudgeX, int nudgeY) = spec.Item4[i];
                double px = direction switch
                {
                    0 => x + radius,
                    1 => x - radius,
                    _ => x + (along * 1e-17 * scale),
                };
                double py = direction switch
                {
                    2 => y + radius,
                    3 => y - radius,
                    _ => y + (along * 1e-17 * scale),
                };

                points[i] = (Nudge(px, nudgeX), Nudge(py, nudgeY));
            }

            return (x, y, radius, points);
        });

    /// <summary>The membership test the collections document: the inclusive squared-distance comparison.</summary>
    internal static bool Accepts(double px, double py, double x, double y, double radius)
    {
        double dx = px - x;
        double dy = py - y;
        return (dx * dx) + (dy * dy) <= radius * radius;
    }

    private static double Nudge(double value, int ulps)
    {
        for (; ulps > 0; ulps--)
            value = Math.BitIncrement(value);

        for (; ulps < 0; ulps++)
            value = Math.BitDecrement(value);

        return value;
    }
}
