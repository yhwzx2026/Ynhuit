using System;
using Avalonia.Controls.Primitives;

namespace Duxiva.Controls;

/// <summary>
/// Duxiva 风格开关：开启时浅色轨道 + 深色圆钮（带对勾），关闭时深色描边轨道 + 灰色小圆钮。
/// 用自定义 ToggleButton 而非 Fluent ToggleSwitch，避免其模板部件与拖拽逻辑的约束。
/// </summary>
public class DxSwitch : ToggleButton
{
    protected override Type StyleKeyOverride => typeof(DxSwitch);
}
