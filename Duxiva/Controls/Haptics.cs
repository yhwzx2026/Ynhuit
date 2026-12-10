using System;

namespace Duxiva.Controls;

/// <summary>
/// 轻震动（物理按压反馈）的平台抽象。两档就够：
/// <list type="bullet">
/// <item><see cref="IHapticFeedback.Tick"/>：轻点——按下那一下的短促轻震，是全 App 唯一的实时按压震动。</item>
/// <item><see cref="IHapticFeedback.Confirm"/>：确认——比 Tick 稍重一档，留给以后需要「确认」语义的动作。</item>
/// </list>
/// 桌面端默认空实现（<see cref="NoOpHapticFeedback"/>）；Android 由 Duxiva.Android 在启动时提供
/// 系统 Vibrator 实现（见 Duxiva.Android/Application.cs），App.Initialize 在加载 XAML 前注册。
///
/// 调用规矩（各反馈的按下路径都要遵守）：
/// - 只在「按下」时触发一次（PointerPressed / :pressed 出现时），不要等 Click，松手再震就晚了；
/// - 同一按压只震一次：<see cref="Haptics.Tick"/> 内部有 50ms 合并窗口，同一按压经 BreathFeedback + Jelly
///   两条路径触发时第二记会被丢弃；松手、拖动、滚动、拉伸不补震；
/// - 震动不跟随 <see cref="Motion.MotionPrefs.Reduced"/>：玻璃 Off 时 Reduced 恒为真、Jelly 形变已退化，
///   但按压的触感仍要给——震动不是视觉动效；
/// - 所有调用都包 try/catch：无马达、缺 VIBRATE 权限、厂商 ROM 异常时静默跳过，绝不影响 UI。
/// </summary>
public interface IHapticFeedback
{
    /// <summary>轻点：按下确认，一次短促轻震（Android：EffectClick / 低版本 10ms）。</summary>
    void Tick();

    /// <summary>确认：比 Tick 稍重一档（Android：EffectHeavyClick / 低版本 25ms）。
    /// 目前没有已接线的实时触发点——所有实时按压都已在按下时 Tick，再在 Click 时 Confirm 会一次按压震两次；
    /// 预留给以后需要「确认」语义的动作（如长按确认、重要操作落定）。</summary>
    void Confirm();
}

/// <summary>桌面 / 无马达设备的空实现：什么都不做。</summary>
public sealed class NoOpHapticFeedback : IHapticFeedback
{
    public void Tick() { }
    public void Confirm() { }
}

/// <summary>
/// 轻震动的静态入口。各按压反馈（BreathFeedback / Jelly / PopScale）都在按下时调
/// <see cref="Tick"/>，不要自己去调 <see cref="Current"/>。
/// </summary>
public static class Haptics
{
    private static readonly IHapticFeedback _none = new NoOpHapticFeedback();
    private static IHapticFeedback _current = _none;

    /// <summary>平台实现是否已确定（注册过，或懒解析已试过）。</summary>
    private static bool _resolved;

    /// <summary>最后一次实际触发的时刻（Environment.TickCount64，毫秒）。</summary>
    private static long _lastMs;

    /// <summary>同一按压经多条路径触发时的合并窗口（ms）：窗口内的重复震动丢弃。
    /// 人两次点按的间隔通常 &gt;100ms，50ms 只会合并同一按压的重复触发。</summary>
    public const int CoalesceMs = 50;

    /// <summary>当前实现（默认空实现）。平台启动时由 <see cref="Register"/> 替换。</summary>
    public static IHapticFeedback Current => _current;

    /// <summary>
    /// 平台实现工厂：Android 在 CustomizeAppBuilder 里赋值；App.Initialize 在加载 XAML 前调一次
    /// <see cref="Register"/>。若启动顺序导致赋值晚于首次按压，首次 <see cref="Tick"/> /
    /// <see cref="Confirm"/> 时再懒解析一次，所以工厂晚到也不会漏震。
    /// </summary>
    public static Func<IHapticFeedback?>? PlatformFactory { get; set; }

    /// <summary>
    /// 注册平台实现。首个真实实现胜出，之后不再替换（MainActivity 与 App.Initialize 各调一次，
    /// 都是同一个工厂造出来的实现，重复注册是无操作）。
    /// </summary>
    public static void Register(IHapticFeedback? impl)
    {
        if (impl is null || _current is not NoOpHapticFeedback) return;
        _current = impl;
        _resolved = true;
    }

    /// <summary>按下轻点：各反馈都在按下时调这个；松手、拖动、滚动不要调。</summary>
    public static void Tick() => Fire(static h => h.Tick());

    /// <summary>确认一档（比 Tick 稍重）。见 <see cref="IHapticFeedback.Confirm"/>：目前预留，未接线。</summary>
    public static void Confirm() => Fire(static h => h.Confirm());

    private static void Fire(Action<IHapticFeedback> fire)
    {
        try
        {
            var now = Environment.TickCount64;
            if (now - _lastMs < CoalesceMs) return;   // 同一按压多路径合并
            _lastMs = now;
            if (!_resolved)
            {
                _resolved = true;
                try { if (PlatformFactory?.Invoke() is { } p) _current = p; }
                catch { /* 工厂失败就保持空实现 */ }
            }
            fire(_current);
        }
        catch { /* 震动绝不能炸 UI */ }
    }
}
