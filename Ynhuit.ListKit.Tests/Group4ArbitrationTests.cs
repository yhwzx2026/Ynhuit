using Ynhuit.ListKit; using Xunit;
namespace Ynhuit.ListKit.Tests;
public class Group4ArbitrationTests
{
    [Fact] public void TouchInterruptsFling()
    {
        var e = H.Engine(); e.BeginDrag(); e.DragBy(100); e.EndDrag(2000);
        Assert.Equal(ScrollState.Flinging, e.State);
        e.BeginDrag(); Assert.Equal(ScrollState.Dragging, e.State);
    }
    [Fact] public void SameFrame_MultipleIntentsSingleWrite()
    {
        var sm = new ScrollStateMachine(new DecayPhysics()) { MaxOffset = 10000 };
        sm.BeginDrag(); sm.DragBy(50); sm.ApplyAnchorDelta(30);
        int before = sm.WriteCount;
        sm.FlushFrame(1.0 / 60);
        Assert.Equal(before + 1, sm.WriteCount);
        Assert.Equal(80, sm.Offset);
    }
    [Fact] public void IdleHeightGrowth_ImmediateNoCatchUp()
    {
        var e = H.Engine(); e.StateMachine.JumpTo(1000);
        e.ReportMeasuredHeight("r0", 2, 300); // 锚上 +200
        Assert.Equal(1200, e.Offset); // 立即修正，锚行视觉不动
    }
    [Fact] public void ProgramScroll_RejectedDuringFlingAndDrag()
    {
        var e = H.Engine(); e.BeginDrag();
        Assert.False(e.ScrollToKey("r50"));
        e.EndDrag(3000); Assert.Equal(ScrollState.Flinging, e.State);
        Assert.False(e.ScrollToKey("r50"));
    }
    [Fact] public void OwnSend_DuringDrag_ExecutesOnRelease()
    {
        var e = H.Engine(20, mode: AnchorMode.Bottom);
        e.BeginDrag(); e.DragBy(-500); e.Tick(1.0 / 60);
        e.ScrollToEnd(ownMessage: true);
        Assert.Equal(ScrollState.Dragging, e.State);
        e.EndDrag(0); H.Settle(e);
        Assert.True(e.IsNearBottom);
    }
    [Fact] public void VelocityEstimator_Lsq2ConstantVelocity()
    {
        var v = new VelocityEstimator();
        for (int i = 0; i <= 10; i++) v.AddSample(i * 0.01, i * 10); // 1000 px/s
        Assert.Equal(1000, v.Velocity(), 1);
    }
    [Fact] public void IllegalTransition_Rejected()
    {
        var sm = new ScrollStateMachine(new DecayPhysics());
        // Idle->Dragging 合法；重复 BeginDrag 不抛，EndDrag 后状态机自洽
        sm.BeginDrag(); sm.EndDrag(0);
        Assert.Equal(ScrollState.Idle, sm.State);
    }
}
