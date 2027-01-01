using Ynhuit.ListKit; using Xunit;
namespace Ynhuit.ListKit.Tests;
public class Group5AsyncUpdateTests
{
    [Fact] public void SnapshotDuringDrag_AnchorStays()
    {
        var e = H.Engine(); e.StateMachine.JumpTo(1000);
        e.BeginDrag();
        var rows = H.Rows(5, prefix: "new").Concat(H.Rows(100)).ToList();
        e.SubmitSnapshot(rows); // 顶部插入 5 行
        e.Tick(1.0 / 60);
        Assert.Equal("r10", e.CaptureAnchor()!.Value.Key.Value);
    }
    [Fact] public void StaleGeneration_DiscardedWholeBatch()
    {
        var e = H.Engine(10);
        long gen = e.BeginSnapshot();
        e.SubmitSnapshot(H.Rows(20)); // 新 generation
        Assert.False(e.SubmitPlanned(gen, H.Rows(30)));
        Assert.Equal(20, e.Rows.Count);
    }
    [Fact] public void TopInsert_VisualUnchanged()
    {
        var e = H.Engine(); e.StateMachine.JumpTo(1000);
        e.ApplyEdits([new RowEdit.Insert(0, new RowSnapshot("x", 1, 0))]);
        // 新行估高=模板均高 100，Offset 同增，锚行 r10 仍在视口顶
        Assert.Equal(1100, e.Offset);
        Assert.Equal("r10", e.CaptureAnchor()!.Value.Key.Value);
    }
    [Fact] public void ContentShrinks_ClampsImmediately()
    {
        var e = H.Engine(); e.StateMachine.JumpTo(9000);
        e.SubmitSnapshot(H.Rows(5));
        Assert.Equal(0, e.Offset);
    }
}
