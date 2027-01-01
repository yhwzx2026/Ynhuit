using Ynhuit.ListKit; using Xunit;
namespace Ynhuit.ListKit.Tests;
public class Group2WindowTests
{
    [Fact] public void Window_ExactIntervalAndY()
    {
        var e = H.Engine(100); e.StateMachine.JumpTo(1000);
        var w = e.ComputeWindow(overscan: 0);
        Assert.Equal(10, w.Items[0].Index); Assert.Equal(1000, w.Items[0].Y);
        Assert.Equal(8, w.Items.Count);
    }
    [Fact] public void Window_UnequalHeights()
    {
        var l = new HeightLedger(); l.Rebuild(H.Rows(3));
        l.ReportMeasured("r0", 1, 50, out _); l.ReportMeasured("r1", 1, 300, out _); l.ReportMeasured("r2", 1, 50, out _);
        var w = WindowCalculator.Compute(l, 0, 200, 0, AnchorMode.Top);
        Assert.Equal(2, w.Items.Count); Assert.Equal(50, w.Items[1].Y);
    }
    [Fact] public void Window_EmptyAndSingle()
    {
        var l = new HeightLedger(); l.Rebuild([]);
        Assert.Empty(WindowCalculator.Compute(l, 0, 800, 0, AnchorMode.Top).Items);
        l.Rebuild(H.Rows(1));
        Assert.Single(WindowCalculator.Compute(l, 0, 800, 0, AnchorMode.Top).Items);
    }
    [Fact] public void Window_ShortContent_TopAlignsTop_BottomAlignsBottom()
    {
        var l = new HeightLedger(); l.Rebuild(H.Rows(2));
        l.ReportMeasured("r0", 1, 100, out _); l.ReportMeasured("r1", 1, 100, out _);
        Assert.Equal(0, WindowCalculator.Compute(l, 0, 800, 0, AnchorMode.Top).TopPad);
        Assert.Equal(600, WindowCalculator.Compute(l, 0, 800, 0, AnchorMode.Bottom).TopPad);
    }
}
