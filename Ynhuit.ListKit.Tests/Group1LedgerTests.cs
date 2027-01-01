using Ynhuit.ListKit; using Xunit;
namespace Ynhuit.ListKit.Tests;
public class Group1LedgerTests
{
    [Fact] public void ReportHeight_UpdatesTotalAndPrefix()
    {
        var l = new HeightLedger(); l.Rebuild(H.Rows(10));
        Assert.True(l.ReportMeasured("r0", 1, 200, out var d));
        Assert.Equal(80, d); Assert.Equal(200, l.TopOf(1));
    }
    [Fact] public void OldRevision_Discarded()
    {
        var l = new HeightLedger(); l.Rebuild(H.Rows(3, rev: 5));
        Assert.False(l.ReportMeasured("r0", 3, 999, out _));
        Assert.Equal(HeightLedger.DefaultEstimate, l.HeightAt(0));
    }
    [Fact] public void Invalidate_MergesSingleFlight()
    {
        var l = new HeightLedger(); l.Rebuild(H.Rows(3));
        l.ReportMeasured("r1", 1, 150, out _);
        Assert.True(l.Invalidate("r1")); Assert.True(l.Invalidate("r1"));
        Assert.Equal(HeightState.Stale, l.StateAt(1)); Assert.Equal(150, l.HeightAt(1));
    }
    [Fact] public void TemplateEstimate_ConvergesToMean()
    {
        var l = new HeightLedger(); l.Rebuild(H.Rows(10, template: 7));
        l.ReportMeasured("r0", 1, 100, out _); l.ReportMeasured("r1", 1, 200, out _);
        Assert.Equal(150, l.EstimateFor(7));
        l.Rebuild(H.Rows(12, template: 7));
        Assert.Equal(150, l.HeightAt(11)); // 新行用均高估算
    }
    [Fact] public void IndexAtY_BinarySearch()
    {
        var l = new HeightLedger(); l.Rebuild(H.Rows(100));
        for (int i = 0; i < 100; i++) l.ReportMeasured($"r{i}", 1, 100, out _);
        Assert.Equal(0, l.IndexAtY(0)); Assert.Equal(50, l.IndexAtY(5050)); Assert.Equal(99, l.IndexAtY(99999));
    }
}
