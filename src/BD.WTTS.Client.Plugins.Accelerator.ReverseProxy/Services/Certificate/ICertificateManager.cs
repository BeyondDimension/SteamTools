using dotnetCampus.Ipc.CompilerServices.Attributes;

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services;

/// <summary>
/// 证书管理(安装/卸载)
/// </summary>
[IpcPublic(Timeout = AssemblyInfo.IpcTimeout, IgnoresIpcException = false)]
public interface ICertificateManager
{
    static class Constants
    {
        public static ICertificateManager Instance => Ioc.Get<ICertificateManager>(); // 因为 Ipc 服务接口的原因，不能将此属性放在非嵌套类上
    }

    /// <summary>
    /// 证书密码的 Utf8String
    /// </summary>
    byte[]? PfxPassword { get; }

    #region Path

    /// <summary>
    /// PFX 证书文件路径
    /// </summary>
    string PfxFilePath => CertificateConstants.DefaultPfxFilePath;

    /// <summary>
    /// CER 证书文件路径
    /// </summary>
    string CerFilePath => CertificateConstants.DefaultCerFilePath;

    #endregion

    /// <summary>
    /// 获取当前公开的根证书，<see cref="X509CertificatePackable"/> 类型可隐式转换为 <see cref="X509Certificate2"/>
    /// </summary>
    byte[]? RootCertificatePackable { get; }

    /// <summary>
    /// 获取 Cer 证书路径，当不存在时生成文件后返回路径
    /// </summary>
    /// <returns></returns>
    string? GetCerFilePathGeneratedWhenNoFileExists();

    /// <summary>
    /// 通过平台证书存储信任根证书。
    /// </summary>
    [IpcMethod(Timeout = AssemblyInfo.CertificateSetupIpcTimeout)]
    void TrustRootCertificate();

    /// <summary>Trust the root certificate and return a recoverable failure code.</summary>
    [IpcMethod(Timeout = AssemblyInfo.CertificateSetupIpcTimeout)]
    StartProxyResultCode TrustRootCertificateWithResult();

    /// <summary>
    /// 安装根证书，如果没有证书将生成一个新的
    /// </summary>
    /// <returns>返回根证书是否受信任</returns>
    [IpcMethod(Timeout = AssemblyInfo.CertificateSetupIpcTimeout)]
    bool SetupRootCertificate();

    /// <summary>Install the root certificate and return a recoverable failure code.</summary>
    [IpcMethod(Timeout = AssemblyInfo.CertificateSetupIpcTimeout)]
    StartProxyResultCode SetupRootCertificateWithResult();

    /// <summary>
    /// 删除根证书，如果没有证书将返回 <see langword="true"/>
    /// </summary>
    /// <returns></returns>
    [IpcMethod(Timeout = AssemblyInfo.CertificateSetupIpcTimeout)]
    bool DeleteRootCertificate();

    /// <summary>Delete the root certificate and return a recoverable result code.</summary>
    [IpcMethod(Timeout = AssemblyInfo.CertificateSetupIpcTimeout)]
    StartProxyResultCode DeleteRootCertificateWithResult();

    /// <summary>
    /// 当前根证书是否已安装并信任
    /// </summary>
    [Obsolete("use IsRootCertificateInstalled2")]
    bool IsRootCertificateInstalled { get; }

    /// <summary>
    /// 当前根证书是否已安装并信任
    /// </summary>
    bool? IsRootCertificateInstalled2 { get; }

    /// <summary>
    /// (✔️🔒)生成 Root 证书
    /// </summary>
    /// <param name="filePath"></param>
    /// <returns></returns>
    bool? GenerateCertificate();

    /// <summary>
    /// 获取证书信息
    /// </summary>
    /// <returns></returns>
    string GetCertificateInfo();
}
