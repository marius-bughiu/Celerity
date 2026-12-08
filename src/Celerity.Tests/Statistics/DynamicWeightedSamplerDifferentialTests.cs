using Celerity.Statistics;
using CsCheck;

namespace Celerity.Tests.Statistics;

/// <summary>
/// Differential coverage for <see cref="DynamicWeightedSampler"/> over random sequences of weight updates. Two
/// oracles: a plain <see cref="double"/> array holding the weights the sequence assigned, which the sampler's
/// indexer and draw frequencies must match; and a sampler built in one pass from that array's final contents,
/// which the updated sampler must match <em>bit for bit</em> — its total and every slice boundary — because the
/// tree recomputes each node from its children rather than patching it by a delta.
/// </summary>
/// <remarks>
/// Weights are drawn with frequent zeros, frequent ties and magnitudes spread over sixty orders, and outcome
/// counts that are and are not powers of two, so updates land on padded trees and on subtrees that empty out
/// and refill.
/// </remarks>
public class DynamicWeightedSamplerDifferentialTests
{
    private static readonly Gen<double> Weight = Gen.OneOf(
        Gen.Const(0d),
        Gen.Const(1d),
        Gen.Int[1, 5].Select(i => (double)i),
        Gen.Double[0d, 1d],
        Gen.Int[-30, 30].Select(e => Math.Pow(10d, e)));

    private static readonly Gen<(int Count, (int Index, double Weight)[] Updates)> Scenario =
        Gen.Int[1, 40].SelectMany(n =>
            Gen.Select(Gen.Int[0, n - 1], Weight).Array[0, 200].Select(updates => (n, updates)));

    [Fact]
    public void Updates_ShouldMatchAOnePassRebuild_BitForBit()
    {
        Scenario.Sample(
            scenario =>
            {
                var (sampler, weights) = Apply(scenario);

                for (int i = 0; i < weights.Length; i++)
                {
                    Assert.Equal(weights[i], sampler[i]);
                }

                var rebuilt = new DynamicWeightedSampler(weights);
                Assert.Equal(rebuilt.TotalWeight, sampler.TotalWeight);
                if (rebuilt.TotalWeight == 0d)
                    return;

                for (int k = 0; k < 512; k++)
                {
                    double position = rebuilt.TotalWeight * k / 512d;
                    int selected = sampler.Select(position);
                    Assert.Equal(rebuilt.Select(position), selected);
                    Assert.True(weights[selected] > 0d, $"selected zero-weight outcome {selected}");
                }
            },
            iter: 300);
    }

    [Fact]
    public void Sample_ShouldMatchTheWeights_AfterAnyUpdateSequence()
    {
        Scenario.Sample(
            scenario =>
            {
                var (sampler, weights) = Apply(scenario);
                if (sampler.TotalWeight > 0d)
                    DynamicWeightedSamplerOracle.AssertSweepMatchesWeights(sampler, weights);
            },
            iter: 8);
    }

    private static (DynamicWeightedSampler Sampler, double[] Weights) Apply(
        (int Count, (int Index, double Weight)[] Updates) scenario)
    {
        var sampler = new DynamicWeightedSampler(scenario.Count);
        var weights = new double[scenario.Count];
        foreach (var (index, weight) in scenario.Updates)
        {
            sampler[index] = weight;
            weights[index] = weight;
        }

        return (sampler, weights);
    }
}
