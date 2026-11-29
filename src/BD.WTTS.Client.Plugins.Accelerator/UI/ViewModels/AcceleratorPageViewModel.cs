using BD.WTTS.UI.Views.Pages;
using AppResources = BD.WTTS.Client.Resources.Strings;

namespace BD.WTTS.UI.ViewModels;

public sealed partial class AcceleratorPageViewModel
{
    public NetworkCheckControlViewModel NetworkCheckControlViewModel { get; } = new();

    DateTime _initializeTime;
    readonly IHostsFileService? hostsFileService;
    readonly IPlatformService platformService = IPlatformService.Instance;
    readonly IReverseProxyService reverseProxyService = IReverseProxyService.Constants.Instance;
    readonly ICertificateManager certificateManager = ICertificateManager.Constants.Instance;

    public AcceleratorPageViewModel()
    {
        ProxyService.Current.ObserveValue(nameof(ProxyService.ProxyStatus), static x => x.ProxyStatus)
            .Where(x => x == true)
            .Subscribe(_ =>
            {
                // Create new ProxyEnableDomain for 加速服务 page
                var enableGroupDomain = ProxyService.Current.ProxyDomainsList
                    .Where(list => list.ThreeStateEnable != false)
                    .Select(list => new ProxyDomainGroupViewModel
                    {
                        Name = list.Name,
                        IconUrl = list.IconUrl ?? string.Empty,
                        EnableProxyDomainVMs = new(
                            list.Items!
                                .Where(i => i.ThreeStateEnable != false)
                                .Select(i => new ProxyDomainViewModel(i.Name, i.ProxyType, "https://" + i.ListenDomainNames.Split(";")[0],
                                                                    i.Items?
                                                                        .Where(x => x.ThreeStateEnable != false)
                                                                        .Select(c => new ProxyDomainViewModel(c.Name, c.ProxyType, "https://" + c.ListenDomainNames.Split(';')[0]))
                                                                        .ToList()))
                                .ToList()),
                    })
                    .ToList();

                EnableProxyDomainGroupVMs = enableGroupDomain.AsReadOnly();
            });

        StartProxyCommand = ReactiveCommand.Create(() =>
        {
            _ = StartOrStopProxyAsync();
        });

        RefreshCommand = ReactiveCommand.Create(async () =>
        {
            if (_initializeTime > DateTime.Now.AddSeconds(-2))
            {
                Toast.Show(ToastIcon.Warning, Strings.Warning_DoNotOperateFrequently);

                return;
            }

            _initializeTime = DateTime.Now;

            if (ProxyService.Current.ProxyStatus == false)
                await ProxyService.Current.InitializeAccelerateAsync();
            else
                Toast.Show(ToastIcon.Warning, AppResources.Warning_PleaseStopAccelerate);

            // 刷新时重新加载迅游游戏数据
            GameAcceleratorService.Current.LoadGames();
        });

        ProxySettingsCommand = ReactiveCommand.Create(() =>
        {
            var vm = new ProxySettingsWindowViewModel();
            _ = IWindowManager.Instance.ShowTaskDialogAsync(vm, vm.Title, pageContent: new ProxySettingsPage(), isOkButton: false);
        });

        if (IApplication.IsDesktop())
        {
            hostsFileService = IHostsFileService.Constants.Instance;
            SetupCertificateCommand = ReactiveCommand.CreateFromTask(() => InstallCertificateAsync(showSuccess: true));
            DeleteCertificateCommand = ReactiveCommand.CreateFromTask(DeleteCertificateAsync);
            EditHostsFileCommand = ReactiveCommand.Create(hostsFileService.OpenFile);
            OpenHostsDirCommand = ReactiveCommand.Create(hostsFileService.OpenFileDir);
            ResetHostsFileCommand = ReactiveCommand.CreateFromTask(hostsFileService.ResetFile);
            NetworkFixCommand = ReactiveCommand.Create(ProxyService.Current.FixNetwork);
            TrustCerCommand = ReactiveCommand.CreateFromTask(() => InstallCertificateAsync(showSuccess: false));
            ShowCertificateCommand = ReactiveCommand.CreateFromTask(ShowCertificateAsync);
            OpenCertificateDirCommand = ReactiveCommand.CreateFromTask(OpenCertificateDirectoryAsync);
            OpenLogFileCommand = ReactiveCommand.Create(() =>
            {
                platformService.OpenFolder(IPCSubProcessFileSystem.GetLogDirPath(Plugin.Instance.UniqueEnglishName));
            });
        }
    }

    async Task StartOrStopProxyAsync()
    {
        try
        {
            var service = ProxyService.Current;
            await service.StartOrStopProxyService(!service.ProxyStatus);
        }
        catch (Exception ex)
        {
            ex.LogAndShowT(nameof(ProxyService));
        }
    }

    async Task InstallCertificateAsync(bool showSuccess)
    {
        try
        {
            var result = await Task.Run(certificateManager.SetupRootCertificateWithResult);
            if (result != StartProxyResultCode.Ok)
                await CertificateFailurePresenter.ShowAsync(result);
            else if (showSuccess)
                Toast.Show(ToastIcon.Success, Strings.CommunityFix_SetupCertificate_Success);
        }
        catch (Exception ex)
        {
            ex.LogAndShowT();
        }
    }

    async Task DeleteCertificateAsync()
    {
        var proxy = ProxyService.Current;
        if (proxy.ProxyStatus || proxy.ProxyStarting)
        {
            Toast.Show(ToastIcon.Warning, AppResources.Warning_PleaseStopAccelerate);
            return;
        }

        try
        {
            var result = await Task.Run(certificateManager.DeleteRootCertificateWithResult);
            if (result == StartProxyResultCode.Ok)
                Toast.Show(ToastIcon.Success, Strings.CommunityFix_DeleteCertificate_Success);
            else if (result != StartProxyResultCode.TrustRootCertificateCanceled)
                Toast.Show(ToastIcon.Error, Strings.CommunityFix_DeleteCertificate_Fail);
        }
        catch (Exception ex)
        {
            ex.LogAndShowT();
        }
    }

    async Task ShowCertificateAsync()
    {
        try
        {
            var certInfo = await Task.Run(certificateManager.GetCertificateInfo);
            MessageBox.Show(certInfo, Strings.L10nAccel_126);
        }
        catch (Exception ex)
        {
            ex.LogAndShowT();
        }
    }

    async Task OpenCertificateDirectoryAsync()
    {
        try
        {
            if (await Task.Run(certificateManager.GetCerFilePathGeneratedWhenNoFileExists) is { } path)
                platformService.OpenFolder(path);
        }
        catch (Exception ex)
        {
            ex.LogAndShowT();
        }
    }
}
