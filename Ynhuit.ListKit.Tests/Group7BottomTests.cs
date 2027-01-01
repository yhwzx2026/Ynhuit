using Ynhuit.ListKit; using Xunit;
namespace Ynhuit.ListKit.Tests;
public class Group7BottomTests
{
    [Fact] public void Bottom_InitialSticksToEnd()
    {
        var e = H.Engine(50, mode: AnchorMode.Bottom);
        Assert.True(e.IsNearBottom);
    }
    [Fact] public void Bottom_PrependAnchorZeroShift()
    {
        var e = H.Engine(50, mode: AnchorMode.Bottom);
        e.StateMachine.JumpTo(1000);
        var before = e.CaptureAnchor()!.Value;
        var rows = H.Rows(10, prefix: "hist").Concat(H.Rows(50)).ToList();
        e.SubmitSnapshot(rows);
        var after = e.CaptureAnchor()!.Value;
        Assert.Equal(before.Key, after.Key);
        Assert.Equal(before.RelativeY, after.RelativeY, 3);
    }
    [Fact] public void Bottom_ScrolledUpAppend_NoStealCountsEvent()
    {
        var e = H.Engine(50, mode: AnchorMode.Bottom);
        e.StateMachine.JumpTo(0);
        int? count = null; e.NewItemsBelow += c => count = c;
        e.SubmitSnapshot(H.Rows(53));
        Assert.Equal(0, e.Offset);
        Assert.Equal(3, count);
    }
    [Fact] public void Bottom_OwnSendForcesStick()
    {
        var e = H.Engine(50, mode: AnchorMode.Bottom);
        e.StateMachine.JumpTo(0);
        e.ScrollToEnd(ownMessage: true); H.Settle(e);
        Assert.True(e.IsNearBottom);
    }
    [Fact] public void KeyboardViewport_BottomSticks_TopAnchors()
    {
        var b = H.Engine(50, mode: AnchorMode.Bottom);
        b.SetViewport(400, 400); Assert.True(b.IsNearBottom);
        var t = H.Engine(50); t.StateMachine.JumpTo(1000);
        t.SetViewport(400, 400);
        Assert.Equal("r10", t.CaptureAnchor()!.Value.Key.Value);
    }
    [Fact] public void HeterogeneousTemplates_PoolCapsPerTemplate()
    {
        var pool = new PoolPolicy(perTemplateCap: 2, totalCap: 5);
        Assert.True(pool.TryReturn(1)); Assert.True(pool.TryReturn(1));
        Assert.False(pool.TryReturn(1)); // 稀有类型上限
        Assert.True(pool.TryReturn(2));
    }
}
