namespace BD.WTTS.Helpers;

/// <summary>
/// 描点助手类（Visual Studio App Center 已于 2025-03-31 停服，保留空实现避免无效磁盘与网络开销）
/// </summary>
static partial class TracepointHelper
{
    /// <param name="name">事件名称</param>
    /// <param name="properties">可选属性</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void TrackEvent(string name, IDictionary<string, string>? properties = null)
    {
    }
}
