using Blackglass.Trace.Core;

namespace Blackglass.Trace.Core.Tests;

public class RowAlignerTests
{
    private const long Gap = RowAligner.Gap;

    private static long[] Side(RowAligner aligner, int side)
    {
        ChunkedList<long> rows = aligner.Rows(side);
        var result = new long[rows.Count];
        for (int i = 0; i < result.Length; i++)
        {
            result[i] = rows[i];
        }

        return result;
    }

    [Fact]
    public void Entries_within_the_tolerance_share_a_row()
    {
        var aligner = new RowAligner(align: true, toleranceTicks: 10);
        aligner.Add(0, 100, time: 1000);
        aligner.Add(1, 200, time: 1005);

        Assert.Equal([100L], Side(aligner, 0));
        Assert.Equal([200L], Side(aligner, 1));
        Assert.Equal(-1, aligner.OpenGapSide);
    }

    [Fact]
    public void An_entry_with_nothing_beside_it_gets_a_gap_on_the_other_side()
    {
        var aligner = new RowAligner(align: true, toleranceTicks: 10);
        aligner.Add(0, 100, time: 1000);
        aligner.Add(0, 101, time: 1002);
        aligner.Add(1, 200, time: 5000);
        aligner.Add(0, 102, time: 9000);

        Assert.Equal([100L, 101L, Gap, 102L], Side(aligner, 0));
        Assert.Equal([Gap, Gap, 200L, Gap], Side(aligner, 1));
    }

    [Fact]
    public void Both_sides_always_have_the_same_number_of_rows_and_keep_their_order()
    {
        var aligner = new RowAligner(align: true, toleranceTicks: 5);
        var random = new Random(7);
        var expected = new List<long>[] { [], [] };
        long time = 0;
        for (int i = 0; i < 5000; i++)
        {
            int side = random.Next(2);
            time += random.Next(0, 12);
            aligner.Add(side, i, time);
            expected[side].Add(i);
        }

        long[] left = Side(aligner, 0);
        long[] right = Side(aligner, 1);
        Assert.Equal(left.Length, right.Length);
        Assert.Equal(expected[0], left.Where(v => v != Gap));
        Assert.Equal(expected[1], right.Where(v => v != Gap));

        // No row is empty on both sides.
        Assert.DoesNotContain(Enumerable.Range(0, left.Length), i => left[i] == Gap && right[i] == Gap);
    }

    [Fact]
    public void A_row_is_shared_by_two_entries_at_most()
    {
        var aligner = new RowAligner(align: true, toleranceTicks: 10);
        aligner.Add(0, 100, time: 1000);
        aligner.Add(1, 200, time: 1001);
        aligner.Add(1, 201, time: 1002);

        Assert.Equal([100L, Gap], Side(aligner, 0));
        Assert.Equal([200L, 201L], Side(aligner, 1));
    }

    [Fact]
    public void Says_which_side_has_a_gap_that_may_still_be_filled()
    {
        var aligner = new RowAligner(align: true, toleranceTicks: 10);
        Assert.Equal(-1, aligner.OpenGapSide);

        aligner.Add(0, 100, time: 1000);
        Assert.Equal(1, aligner.OpenGapSide);

        aligner.Add(1, 200, time: 1003);
        Assert.Equal(-1, aligner.OpenGapSide);

        aligner.Add(1, 201, time: 1004);
        Assert.Equal(0, aligner.OpenGapSide);
    }

    [Fact]
    public void With_alignment_off_each_side_lists_only_its_own_entries()
    {
        var aligner = new RowAligner(align: false, toleranceTicks: 10);
        aligner.Add(0, 100, time: 1000);
        aligner.Add(1, 200, time: 1001);
        aligner.Add(0, 101, time: 9000);

        Assert.Equal([100L, 101L], Side(aligner, 0));
        Assert.Equal([200L], Side(aligner, 1));
        Assert.Equal(-1, aligner.OpenGapSide);
    }
}
