using Ynhuit.ListKit; using Xunit;
namespace Ynhuit.ListKit.Tests;
public class Group3AnchorTests
{
    [Fact] public void CaptureRestore_RoundTrip()
    {
        var e = H.Engine(); e.StateMachine.JumpTo(1234);
        var a = e.CaptureAnchor()!.Value;
        e.StateMachine.JumpTo(0); e.RestoreAnchor(a);
        Assert.Equal(1234, e.Offset, 3);
    }
    [Fact] public void AnchorDeleted_FallsToNextThenPrevThenSilent()
    {
        var e = H.Engine(50); e.StateMachine.JumpTo(500);
        var a = e.CaptureAnchor()!.Value; // r5
        e.ApplyEdits([new RowEdit.Remove("r5")]);
        Assert.Equal("r6", e.CaptureAnchor()!.Value.Key.Value);
        e.SubmitSnapshot([]);
        e.RestoreAnchor(a); // 全删静默放弃不抛
        Assert.Equal(0, e.Offset);
    }
    [Fact] public void UserDrag_CancelsPendingRestore()
    {
        var e = H.Engine(); e.StateMachine.JumpTo(2000);
        var a = e.CaptureAnchor()!.Value;
        e.BeginDrag(); e.RestoreAnchor(a); // 拖动中挂起
        e.BeginDrag(); e.DragBy(-300); e.Tick(1.0/60); // 用户意图作废并拖走
        e.EndDrag(0); H.Settle(e);
        Assert.NotEqual(2000, e.Offset);
    }
}
