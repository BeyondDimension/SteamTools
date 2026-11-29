namespace BD.WTTS;

/// <summary>
/// 提供用来获取应用程序信息（如版本号、说明、加载的程序集等）的属性。
/// </summary>
public static partial class AssemblyInfo
{
    const string Version2 = "3.4";

    /// <summary>
    /// 语义化应用程序版本
    /// https://semver.org/lang/zh-CN/
    /// </summary>
    public const string Version = $"{Version2}.{VersionBuild}";

    const string VersionBuild = "0"; // 1~99

    //const string VersionBuild2 = $"{VersionBuild}0"; // VersionBuild为1位时，补0，两位

    ///// <summary>
    ///// 预览版本号，范围 1~9，只增不减
    ///// </summary>
    //const string ver_for_preview = "0";

    ///// <summary>
    ///// RC 版本号，范围 0~9，只增不减
    ///// </summary>
    //const string ver_for_rc = "0";

    //public const string FileVersion = $"{Version2}.{VersionBuild2}{ver_for_rc}0{ver_for_preview}.0"; // msix 需要保持第四位为0
    public const string FileVersion = $"{Version2}.{VersionBuild}.0"; // msix 需要保持第四位为0

    public const string InformationalVersion = Version;
    //public const string InformationalVersion = $"{Version}-preview.{ver_for_preview}";
    //public const string InformationalVersion = $"{Version}-rc.{ver_for_rc}";

#if !APP_HOST
    /// <summary>
    /// 当前应用程序是否为预览版本(Preview)
    /// </summary>
    public static bool IsPreview { get; } = InformationalVersion.Contains("preview", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 当前应用程序是否为候选版本(RC)
    /// </summary>
    public static bool IsReleaseCandidate { get; } = !IsPreview && InformationalVersion.Contains("rc", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 当前应用程序是否为正式版本(GA)
    /// </summary>
    public static bool IsGeneralAvailability { get; } = !IsPreview && !IsReleaseCandidate;
#endif

    /// <summary>
    /// 与应用程序关联的产品名称。
    /// </summary>
    public const string Trademark = "Watt Toolkit";

    public const string Title =
#if DEBUG
        $"[Debug] {Trademark}";
#else
        Trademark;
#endif

    /// <summary>
    /// 与应用程序关联的产品名称。
    /// </summary>
    public const string Product = Trademark;

    public const string Product_APP_REVERSE_PROXY = $"{Product} - Accelerator and script module sub-process";

    /// <summary>
    /// 与该应用程序关联的公司名称。
    /// </summary>
    public const string Description = $"「{Trademark}」是一个开源跨平台的多功能游戏工具箱。";

    /// <summary>
    /// 与该应用程序关联的公司名称。
    /// </summary>
    public const string Company = "江苏蒸汽凡星科技有限公司";

    /// <summary>
    /// 与应用程序关联的版权声明。
    /// </summary>
    public const string Copyright = $"©️ {Company}. All rights reserved.";

    /// <summary>
    /// 简体中文的区域性名称。
    /// </summary>
    public const string CultureName_SimplifiedChinese = "zh-Hans";
    public const string CultureName_PRC = "zh-CN";
    public const string CultureName_TraditionalChinese = "zh-Hant";
    public const string CultureName_English = "en";
    public const string CultureName_Korean = "ko";
    public const string CultureName_Japanese = "ja";
    public const string CultureName_Russian = "ru";
    public const string CultureName_Spanish = "es";
    public const string CultureName_Italian = "it";

    public const bool Debuggable =
#if DEBUG
true
#else
false
#endif
        ;

#if !APP_HOST

    public const string APPLICATION_ID = "net.steampp.app";

    /// <inheritdoc cref="dotnetCampus.Ipc.CompilerServices.Attributes.IpcPublicAttribute.Timeout"/>
    public const int IpcTimeout =
#if DEBUG
        8000000;
#else
        8000;
#endif

    public const int CertificateTrustIpcTimeout = 150_000;
    public const int CertificateSetupIpcTimeout = CertificateTrustIpcTimeout * 2 + 30_000;

#endif

#if !APP_HOST

    #region Modules/Plugins

    public const string Accelerator = "Accelerator";

    public const string GameAccount = "GameAccount";

    public const string GameList = "GameList";

    public const string SteamIdleCard = "SteamIdleCard";

    public const string ArchiSteamFarmPlus = "ArchiSteamFarmPlus";

    public const string Authenticator = "Authenticator";

    public const string GameTools = "GameTools";
    //public const string Update = "Update";

    public const string Plugins = "Plugins";

    public const string AcceleratorId = "00000000-0000-0000-0000-000000000001";
    public const string GameAccountId = "00000000-0000-0000-0000-000000000002";
    public const string GameListId = "00000000-0000-0000-0000-000000000003";
    public const string ArchiSteamFarmPlusId = "00000000-0000-0000-0000-000000000004";
    public const string AuthenticatorId = "00000000-0000-0000-0000-000000000005";
    public const string GameToolsId = "00000000-0000-0000-0000-000000000006";
    public const string SteamIdleCardId = "00000000-0000-0000-0000-000000000007";

    #endregion

#endif

    /// <summary>
    /// 验证程序集是否为合法程序集
    /// </summary>
    /// <param name="assemblyPath"></param>
    /// <returns></returns>
    public static bool ValidateAssembly(string assemblyPath)
    {
        var fvi = FileVersionInfo.GetVersionInfo(assemblyPath);
        if (fvi.Comments != Description)
        {
            return false;
        }
        else if (fvi.CompanyName != Company)
        {
            return false;
        }
        else if (fvi.LegalCopyright != Copyright)
        {
            return false;
        }
        else if (fvi.LegalTrademarks != Trademark)
        {
            return false;
        }
        else if (fvi.ProductName != Product && fvi.ProductName != Product_APP_REVERSE_PROXY)
        {
            return false;
        }

        // TODO: Digital signature verification
        return true;
    }

}
