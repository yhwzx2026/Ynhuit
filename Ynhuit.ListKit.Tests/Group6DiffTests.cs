using System.Diagnostics; using Ynhuit.ListKit; using Xunit;
namespace Ynhuit.ListKit.Tests;
public class Group6DiffTests
{
    [Fact] public void Diff_InsertRemoveReplace()
    {
        var plan = KeyedDiff.Diff(H.Rows(5), H.Rows(4).Concat([new RowSnapshot("r9", 1, 0)]).ToList());
        Assert.Single(plan.Inserts); Assert.Single(plan.Removes);
        var plan2 = KeyedDiff.Diff(H.Rows(5), H.Rows(5, rev: 2));
        Assert.Equal(5, plan2.Replaces.Count);
    }
    [Fact] public void Diff_LisMinimalMoves()
    {
        var oldRows = H.Rows(5);
        var newRows = new List<RowSnapshot> { oldRows[4], oldRows[0], oldRows[1], oldRows[2], oldRows[3] };
        var plan = KeyedDiff.Diff(oldRows, newRows);
        Assert.Single(plan.Moves); // 只移 r4
    }
    [Fact] public void Diff_OverThresholdReset()
    {
        var plan = KeyedDiff.Diff(H.Rows(10), H.Rows(10, prefix: "z"));
        Assert.True(plan.IsReset);
    }
    [Fact] public void Diff_TenThousandRows_FastEnough()
    {
        var oldRows = H.Rows(10000);
        var newRows = H.Rows(10000); newRows[5000] = new RowSnapshot("r5000", 2, 0);
        var sw = Stopwatch.StartNew();
        var plan = KeyedDiff.Diff(oldRows, newRows);
        sw.Stop();
        Assert.Single(plan.Replaces);
        Assert.True(sw.ElapsedMilliseconds < 2000, $"diff took {sw.ElapsedMilliseconds}ms");
    }
}
