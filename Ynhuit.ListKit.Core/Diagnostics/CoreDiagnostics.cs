namespace Ynhuit.ListKit;

/// 诊断批次一（只观测不改行为）：Offset 写入 / FlushFrame 的调用来源。
/// FlushFrame* 为经 FlushFrame 合并写入的来源；JumpTo / ClampToBounds 为帧外直接写入。
public enum CoreDiagnosticSource
{
    /// 外部直接调用 FlushFrame(dt)（未标注来源的调用方）。
    FlushFrameDirect = 0,
    /// ListEngine.Tick 的帧推进。
    FlushFrameTick = 1,
    /// ScrollStateMachine.EndDrag 松手时先行合并。
    FlushFrameEndDrag = 2,
    /// Idle 状态 ApplyAnchorDelta 立即修正。
    FlushFrameAnchorIdle = 3,
    /// ListEngine.ApplyRows（快照/编辑应用）末尾合并。
    FlushFrameApplyRows = 4,
    /// ListEngine.ReportMeasuredHeight 每行测量回馈后合并。
    FlushFrameReportMeasuredHeight = 5,
    /// JumpTo 直接定位写入（不经 FlushFrame）。
    JumpTo = 6,
    /// ClampToBounds 越界钳回写入（不经 FlushFrame）。
    ClampToBounds = 7,
}

/// 一次 Offset 写入尝试。Effective=false 表示钳制后与原值差 &lt;0.0001，
/// 既有 WriteCount 不计数（但 _offset 仍被赋为钳制值，行为与埋点前一致）。
/// FrameId / InFrameCallback 由诊断接收方提供（适配层在 RAF 回调时设置）；
/// Core 本身不知道显示帧，FrameId 只是接收方的回调周期标识，
/// 帧外事件（布局/输入/提交）归属最近一次回调周期且 InFrameCallback=false。
public readonly record struct OffsetWriteDiagnostic(
    long FrameId,
    bool InFrameCallback,
    CoreDiagnosticSource Source,
    double Before,
    double After,
    bool Effective,
    int WriteCountAfter);

/// 一次 FlushFrame 调用（含无写入的空调用）。EffectiveWrites 为本次调用内
/// WriteCount 的增量（FlushFrame 内部至多一次有效写入）。
public readonly record struct FlushFrameDiagnostic(
    long FrameId,
    bool InFrameCallback,
    CoreDiagnosticSource Source,
    double Dt,
    double OffsetBefore,
    double OffsetAfter,
    int EffectiveWrites);

/// 可选诊断接口：Core 正常运行不依赖它。未注入（null）时 Core 只做空检查，
/// 不构造事件、不计数到任何外部结构。注入后每次写入尝试 / FlushFrame 调用
/// 同步回调一次；接收方须自理低开销（预分配缓冲），不得回调用 Core 改状态。
public interface IListKitCoreDiagnostics
{
    /// 接收方当前帧周期标识（适配层 RAF 回调序号；无帧概念时可恒为 -1）。
    long CurrentFrameId { get; }
    /// 当前是否正处于帧回调内部（区分帧内提交与帧外布局/输入提交）。
    bool InFrameCallback { get; }
    void OnOffsetWrite(in OffsetWriteDiagnostic diagnostic);
    void OnFlushFrame(in FlushFrameDiagnostic diagnostic);
}
