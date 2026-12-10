namespace Duxiva.Services;

/// <summary>页面自己处理返回（如多步向导先回到上一步）。返回 true 表示已处理。</summary>
public interface IBackHandler
{
    bool HandleBack();
}
