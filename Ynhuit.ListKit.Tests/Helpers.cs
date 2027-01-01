using Ynhuit.ListKit;
namespace Ynhuit.ListKit.Tests;
public static class H
{
    public static List<RowSnapshot> Rows(int n, int template = 0, long rev = 1, string prefix = "r") =>
        Enumerable.Range(0, n).Select(i => new RowSnapshot($"{prefix}{i}", rev, template)).ToList();
    public static ListEngine Engine(int n = 100, double viewport = 800, AnchorMode mode = AnchorMode.Top, double rowHeight = 100)
    {
        var e = new ListEngine(mode);
        e.SetViewport(400, viewport);
        e.SubmitSnapshot(Rows(n));
        for (int i = 0; i < n; i++) e.ReportMeasuredHeight($"r{i}", 1, rowHeight);
        return e;
    }
    public static void Settle(ListEngine e, int frames = 200)
    { for (int i = 0; i < frames && e.State != ScrollState.Idle; i++) e.Tick(1.0 / 60); }
}
