using Celerity.Collections;

namespace Celerity.Tests.Collections;

/// <summary>
/// Runs the <see cref="IncrementalTopologicalOrder"/> usage examples published in <c>docs/api/collections.md</c>,
/// <c>docs/collections.md</c> and the type's own XML documentation, and asserts the outputs those pages print in
/// their comments.
///
/// <para>
/// Which of several valid orders the type holds depends on how each insertion reassigned positions, which is a
/// property of the implementation rather than of the graph — exactly the kind of value worked out by hand and
/// gotten wrong. These assertions stop the pages and the code drifting apart.
/// </para>
/// </summary>
public class IncrementalTopologicalOrderDocumentationExampleTests
{
    [Fact]
    public void Example_ShouldPrintWhatTheDocumentedCommentsClaim()
    {
        // Verbatim from docs/api/collections.md, docs/collections.md and the XML <example>.
        var steps = new IncrementalTopologicalOrder(4);
        Assert.True(steps.TryAddEdge(2, 0));   // true: 2 moves ahead of 0
        Assert.True(steps.TryAddEdge(0, 3));   // true: already in order, O(1)
        Assert.False(steps.TryAddEdge(3, 2));  // false: 3 -> 2 -> 0 -> 3 would be a cycle

        Assert.Equal("2 1 0 3", string.Join(" ", steps.Order.ToArray()));
        Assert.Equal(2, steps.PositionOf(0));

        Assert.True(steps.RemoveEdge(0, 3));
        Assert.True(steps.TryAddEdge(3, 2));   // true now: the cycle is gone
        Assert.Equal("3 1 2 0", string.Join(" ", steps.Order.ToArray()));
    }
}
