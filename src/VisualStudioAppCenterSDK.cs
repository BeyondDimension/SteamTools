/// <summary>
/// Visual Studio App Center
/// <list type="bullet">
/// <item>已于 2025-03-31 永久停服，保留兼容占位入口以彻底消除后台 SQLite 读写与无效网络重试。</item>
/// </list>
/// </summary>
static partial class VisualStudioAppCenterSDK
{
    // Visual Studio App Center 已于 2025-03-31 永久停服；
    // 禁用无效遥测上报可消除后台 SQLite (AppCenter.db) 读写、失败网络重试线程，
    // 并在 NativeAOT 中彻底裁剪 BD.AppCenter / Newtonsoft.Json.JsonSerializer / System.Data.Common 等冗余依赖。
    internal static void Init()
    {
    }

    internal sealed class UtilsImpl
    {
        private UtilsImpl() { }

        public static UtilsImpl Instance { get; } = new();

        public Action<object?, Exception>? InvokeUnhandledExceptionOccurred { get; set; }

        internal void OnExit(object? sender, EventArgs e) { }
    }
}
