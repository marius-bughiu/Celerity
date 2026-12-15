using Celerity.Collections;
using Celerity.Hashing;
using CsCheck;

namespace Celerity.Tests.Collections;

/// <summary>
/// Property-based differential coverage for <see cref="TopKSketch{T, THasher}"/> against an exact reference
/// model, rather than only Space-Saving's error bounds (which <c>TopKSketchAccuracyTests</c> checks).
///
/// <para>
/// The model is Space-Saving written out plainly, in the layout the sketch itself used before its monitors
/// moved behind stable numbers: elements, counts and errors in heap order, and a
/// <see cref="Dictionary{TKey, TValue}"/> from element to heap position, repointed on every swap. It sifts
/// with the same comparisons, so it evicts the same monitor when counts tie, and ranks with the same sort.
/// So the two must agree exactly: on <c>TotalCount</c>, <c>Count</c>, <c>GetTopK</c> entry for entry, and
/// every element's count and error.
/// </para>
///
/// <para>
/// CsCheck generates the capacity and a stream of weighted adds over a universe several times that size,
/// which includes the default element <c>0</c>, with an occasional <c>Clear</c>. Most adds past the first
/// few evict, and counts tie often. The script runs once with a well-spread hasher and once with one that
/// puts every element in one chain of the element index, so evictions unlink monitors from mid-chain.
/// </para>
/// </summary>
public class TopKSketchDifferentialTests
{
    private const int Universe = 30;

    // Most adds count 1, so counts tie; the rest count 2 to 5. One draw in 200 clears the sketch instead.
    private static readonly Gen<(int Element, int Count, bool Clear)> GenOp = Gen.Select(
        Gen.Int[0, Universe - 1],
        Gen.Int[0, 9].Select(n => n < 6 ? 1 : n - 4),
        Gen.Int[0, 199].Select(n => n == 199));

    private static readonly Gen<(int Capacity, List<(int Element, int Count, bool Clear)> Ops)> GenScript =
        Gen.Select(Gen.Int[1, 12], GenOp.List[0, 500]);

    [Fact]
    public void TopKSketch_ShouldMatch_AnExactSpaceSavingModel() => Run<Int32WangHasher>();

    [Fact]
    public void TopKSketch_ShouldMatch_AnExactSpaceSavingModel_WhenEveryElementCollides() =>
        Run<CacheCollidingHasher>();

    private static void Run<THasher>() where THasher : struct, IHashProvider<int>
    {
        GenScript.Sample(script =>
        {
            var sketch = new TopKSketch<int, THasher>(script.Capacity);
            var model = new SpaceSavingModel(script.Capacity);

            foreach (var (element, count, clear) in script.Ops)
            {
                if (clear)
                {
                    sketch.Clear();
                    model.Clear();
                }
                else
                {
                    sketch.Add(element, count);
                    model.Add(element, count);
                }

                Assert.Equal(model.TotalCount, sketch.TotalCount);
                Assert.Equal(model.Count, sketch.Count);

                var expected = model.GetTopK();
                var actual = sketch.GetTopK();
                Assert.Equal(expected.Length, actual.Length);
                for (int i = 0; i < expected.Length; i++)
                    Assert.Equal(expected[i], (actual[i].Element, actual[i].Count, actual[i].Error));

                for (int e = 0; e < Universe; e++)
                {
                    bool monitored = model.TryGetCount(e, out long expectedCount, out long expectedError);
                    Assert.Equal(monitored, sketch.TryGetCount(e, out long actualCount, out long actualError));
                    Assert.Equal(expectedCount, actualCount);
                    Assert.Equal(expectedError, actualError);
                }
            }
        }, iter: 60);
    }

    // Space-Saving in the sketch's former layout. Its sifts and its sort are copied comparison for comparison,
    // because the monitor a tie evicts, and the order GetTopK gives equal counts, both depend on them.
    private sealed class SpaceSavingModel
    {
        private readonly int _capacity;
        private readonly int[] _elements;
        private readonly long[] _counts;
        private readonly long[] _errors;
        private readonly Dictionary<int, int> _positions = new();
        private int _size;

        public SpaceSavingModel(int capacity)
        {
            _capacity = capacity;
            _elements = new int[capacity];
            _counts = new long[capacity];
            _errors = new long[capacity];
        }

        public long TotalCount { get; private set; }

        public int Count => _size;

        public void Add(int element, long count)
        {
            TotalCount += count;

            if (_positions.TryGetValue(element, out int position))
            {
                _counts[position] += count;
                SiftDown(position);
            }
            else if (_size < _capacity)
            {
                int fresh = _size++;
                _elements[fresh] = element;
                _counts[fresh] = count;
                _errors[fresh] = 0;
                _positions[element] = fresh;
                SiftUp(fresh);
            }
            else
            {
                // Evict the minimum at the root; the newcomer inherits its count as the error floor.
                long min = _counts[0];
                _positions.Remove(_elements[0]);
                _elements[0] = element;
                _errors[0] = min;
                _counts[0] = min + count;
                _positions[element] = 0;
                SiftDown(0);
            }
        }

        public void Clear()
        {
            _positions.Clear();
            _size = 0;
            TotalCount = 0;
        }

        public bool TryGetCount(int element, out long count, out long error)
        {
            if (_positions.TryGetValue(element, out int position))
            {
                count = _counts[position];
                error = _errors[position];
                return true;
            }

            count = 0;
            error = 0;
            return false;
        }

        public (int Element, long Count, long Error)[] GetTopK()
        {
            var all = new (int Element, long Count, long Error)[_size];
            for (int i = 0; i < _size; i++)
                all[i] = (_elements[i], _counts[i], _errors[i]);

            Array.Sort(all, static (x, y) => y.Count.CompareTo(x.Count));
            return all;
        }

        private void SiftDown(int i)
        {
            while (true)
            {
                int left = 2 * i + 1;
                int right = left + 1;
                int smallest = i;
                if (left < _size && _counts[left] < _counts[smallest])
                    smallest = left;
                if (right < _size && _counts[right] < _counts[smallest])
                    smallest = right;
                if (smallest == i)
                    return;

                Swap(i, smallest);
                i = smallest;
            }
        }

        private void SiftUp(int i)
        {
            while (i > 0)
            {
                int parent = (i - 1) >> 1;
                if (_counts[parent] <= _counts[i])
                    return;

                Swap(i, parent);
                i = parent;
            }
        }

        private void Swap(int a, int b)
        {
            (_elements[a], _elements[b]) = (_elements[b], _elements[a]);
            (_counts[a], _counts[b]) = (_counts[b], _counts[a]);
            (_errors[a], _errors[b]) = (_errors[b], _errors[a]);
            _positions[_elements[a]] = a;
            _positions[_elements[b]] = b;
        }
    }
}
