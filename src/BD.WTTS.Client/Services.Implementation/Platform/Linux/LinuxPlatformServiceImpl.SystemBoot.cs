#if LINUX
// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

partial class LinuxPlatformServiceImpl
{
    async void IPlatformService.SystemShutdown(int waitSecond)
    {
        await Task.Delay(waitSecond);
        RunSudo(nameof(IPlatformService.SystemShutdown), "shutdown -h now", SystemUserPassword);
    }

    async void IPlatformService.SystemSleep(int waitSecond)
    {
        await Task.Delay(waitSecond);
        RunSudo(nameof(IPlatformService.SystemSleep), "sh -c 'echo mem > /sys/pwoer/state'", SystemUserPassword);
    }

    async void IPlatformService.SystemHibernate(int waitSecond)
    {
        await Task.Delay(waitSecond);
        RunSudo(nameof(IPlatformService.SystemHibernate), "sh -c 'echo disk > /sys/pwoer/state'", SystemUserPassword);
    }

    /// <summary>
    /// 以 sudo 执行命令，密码通过 stdin 传递（不进入命令行参数，避免被 ps/procfs 读到）。
    /// </summary>
    static string RunSudo(string shellCallName, string arguments, string password)
    {
        try
        {
            using var p = new Process();
            p.StartInfo.FileName = "sudo";
            p.StartInfo.Arguments = $"-S -p '' {arguments}";
            p.StartInfo.RedirectStandardInput = true;
            p.StartInfo.RedirectStandardOutput = true;
            p.StartInfo.RedirectStandardError = true;
            p.StartInfo.UseShellExecute = false;
            p.Start();
            p.StandardInput.WriteLine(password);
            p.StandardInput.Close();
            var result = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return result;
        }
        catch (Exception e)
        {
            e.LogAndShowT(TAG, msg: $"{shellCallName} fail.");
        }
        return string.Empty;
    }

    static string RunShell(string shellCallName, string shell)
    {
        try
        {
            using var p = new Process();
            p.StartInfo.FileName = Process2.BinBash;
            p.StartInfo.Arguments = "";
            p.StartInfo.RedirectStandardOutput = true;
            p.StartInfo.RedirectStandardInput = true;
            p.StartInfo.UseShellExecute = false;
            p.Start();
            p.StandardInput.WriteLine(shell);
            //p.StandardInput.WriteLine(SystemUserPassword);
            p.StandardInput.Close();
            string result = p.StandardOutput.ReadToEnd();
            p.StandardOutput.Close();
            p.WaitForExit();
            p.Close();
            p.Dispose();
            return result;
        }
        catch (Exception e)
        {
            e.LogAndShowT(TAG, msg: $"{shellCallName} fail.");
        }
        return string.Empty;
    }
}
#endif