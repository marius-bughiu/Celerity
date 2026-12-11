namespace Celerity.Collections;

/// <summary>
/// The axis-aligned candidate box of a radius query, made wide enough that it never excludes a point the
/// inclusive squared-distance test accepts.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="SpatialGrid{TValue}"/> and <see cref="KdTree{TValue}"/> prune a radius query by the box
/// <c>[x - r, x + r] &#215; [y - r, y + r]</c> and then decide membership with
/// <c>dx * dx + dy * dy &lt;= r * r</c>. Computed naively, the two round independently, and a box edge can land
/// one rounding step inside a point the squared test accepts. The query then dropped that point while
/// <c>TryFindNearest</c> with the same distance — which applies only the squared test — found it (issue #710).
/// </para>
/// <para>
/// The squared test is the documented rule, so the box is what gives way. When the test accepts a point, every
/// rounding in it (two squares, a sum, and <c>r * r</c>) loosens the bound on <c>|dx|</c> by at most a few
/// units in the last place of <c>r</c>, and the subtraction that produced <c>dx</c> by one more. Padding the
/// radius by <c>2^-50</c> of itself (eight units in the last place) covers all of them with room to spare, and
/// stepping each computed edge one representable value outward covers the rounding of <c>x - r</c> itself. The
/// box only grows, so no point that matched before is lost; the extra candidates it admits are rejected by the
/// squared test, which stays the sole authority on membership. Below the <c>1e-162</c> separation where a
/// square underflows the documented floor already applies, and nothing here changes it.
/// </para>
/// </remarks>
internal static class CircleBounds
{
    private const double Slack = 1.0 / (1L << 50);

    internal static double PadRadius(double radius) => radius + (radius * Slack);

    internal static double Low(double centre, double paddedRadius) => Math.BitDecrement(centre - paddedRadius);

    internal static double High(double centre, double paddedRadius) => Math.BitIncrement(centre + paddedRadius);
}
