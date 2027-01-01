using Xunit;
namespace Ynhuit.ListKit.Tests;

/// 阶段二补 Core 测试：拖动中自己发送 + 松手进 Flinging → pending 作废不贴底。
public class Stage2CoreTests
{
    [Fact]
    public void OwnSend_DuringDrag_ReleaseIntoFlinging_PendingVoided_NoStickBottom()
    {
        var e = H.Engine(100, mode: AnchorMode.Bottom); // 初始贴底 offset=9200
        e.BeginDrag();
        e.DragBy(-2000); e.Tick(1.0 / 60);              // 上翻看历史
        double before = e.Offset;
        e.ScrollToEnd(ownMessage: true);                // 拖动中自己发送：只挂 pending
        e.Tick(1.0 / 60);
        Assert.Equal(before, e.Offset);                 // 拖动中不抢偏移
        e.EndDrag(600);                                 // 松手速度超阈值 → Flinging，pending 作废
        Assert.Equal(ScrollState.Flinging, e.State);
        H.Settle(e);                                    // Fling 停稳
        Assert.Equal(ScrollState.Idle, e.State);
        Assert.True(e.Offset < 9200, $"停稳后不得补贴底，offset={e.Offset}");
    }

    [Fact]
    public void OwnSend_DuringDrag_ReleaseSlow_ExecutesStickBottom()
    {
        var e = H.Engine(100, mode: AnchorMode.Bottom);
        e.BeginDrag();
        e.DragBy(-2000); e.Tick(1.0 / 60);
        e.ScrollToEnd(ownMessage: true);
        e.EndDrag(0);                                   // 低速松手进 Idle：pending 同帧执行
        H.Settle(e);
        Assert.Equal(9200, e.Offset, 1);
    }
}
