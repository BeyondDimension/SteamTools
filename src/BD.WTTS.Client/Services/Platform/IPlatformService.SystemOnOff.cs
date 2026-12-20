// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services;

partial interface IPlatformService
{
    /// <summary>
    /// 设置系统关闭时任务
    /// </summary>
    void SetSystemSessionEnding(Action action) { }

    /// <summary>
    /// 设置开机自启动
    /// </summary>
    /// <param name="isAutoStart">开启<see langword="true"/>、关闭<see langword="false"/></param>
    /// <param name="name"></param>
    void SetBootAutoStart(bool isAutoStart, string name) { }

    /// <summary>
    /// 设置跳过 UAC 提示（Windows 非商店版通过计划任务实现）
    /// </summary>
    /// <param name="isEnabled">开启<see langword="true"/>、关闭<see langword="false"/></param>
    /// <param name="name"></param>
    Task<bool> SetSkipUacAsync(bool isEnabled, string name) => Task.FromResult(false);
}