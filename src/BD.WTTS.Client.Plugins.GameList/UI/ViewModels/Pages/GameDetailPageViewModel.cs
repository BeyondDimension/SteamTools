using BD.SteamClient.Constants;

namespace BD.WTTS.UI.ViewModels;

public sealed partial class GameDetailPageViewModel : WindowViewModel
{
    public enum PendingDetailAction
    {
        None,
        EditAppInfo,
        UnlockAchievement,
    }

    public SteamApp App { get; }

    public PendingDetailAction PendingAction { get; private set; }

    public string AppTypeText => App.Type.ToString();

    public string InstallStatusText => App.IsInstalled
        ? Strings.GameList_Saves_Installed
        : Strings.GameList_Saves_NotInstalled;

    public string CloudStatusText => App.IsCloudArchive
        ? Strings.GameList_CloudArchiveSupported
        : Strings.GameList_CloudArchiveUnsupported;

    public bool HasOriginalName => !string.IsNullOrWhiteSpace(App.BaseName)
        && !string.Equals(App.BaseName, App.DisplayName, StringComparison.Ordinal);

    public bool HasSortAs => !string.IsNullOrWhiteSpace(App.SortAs)
        && !string.Equals(App.SortAs, App.DisplayName, StringComparison.Ordinal);

    public bool HasDeveloper => !string.IsNullOrWhiteSpace(App.Developer);

    public bool HasPublisher => !string.IsNullOrWhiteSpace(App.Publisher);

    public bool HasOSList => !string.IsNullOrWhiteSpace(App.OSList);

    public string FormattedOSList => FormatOSList(App.OSList);

    public bool HasInstalledDrive => !string.IsNullOrWhiteSpace(App.InstalledDrive);

    public bool HasInstalledDir => !string.IsNullOrWhiteSpace(App.InstalledDir);

    public bool HasLastUpdated => App.LastUpdated > DateTime.MinValue;

    public bool HasParentId => App.ParentId > 0;

    public int ChildAppCount => App.ChildApp?.Count ?? 0;

    public bool HasChildApps => ChildAppCount > 0;

    public bool HasLaunchItems => App.LaunchItems.Any_Nullable();

    public bool HasSaveFiles => App.SaveFiles.Any_Nullable();

    public IReadOnlyList<SteamAppLocalizedNameItem> LocalizedNameItems { get; }

    public bool HasLocalizedNames => LocalizedNameItems.Count > 0;

    public ICommand InstallOrStartAppCommand { get; }

    public ICommand EditAppInfoCommand { get; }

    public ICommand UnlockAchievementCommand { get; }

    public ICommand ManageCloudArchiveCommand { get; }

    public ICommand OpenFolderCommand { get; }

    public ICommand NavAppToSteamViewCommand { get; }

    public ICommand NavAppScreenshotToSteamViewCommand { get; }

    public ICommand CopyAppIdCommand { get; }

    public ICommand CopyTextCommand { get; }

    public ICommand CopyAllLocalizedNamesCommand { get; }

    public ICommand OpenStoreUrlCommand { get; }

    public ICommand OpenSteamDbUrlCommand { get; }

    public ICommand OpenSteamCardUrlCommand { get; }

    public GameDetailPageViewModel(SteamApp app)
    {
        App = app;
        LocalizedNameItems = GameListDisplayHelper.BuildLocalizedNameItems(
            app,
            ResourceService.GetCurrentCultureSteamLanguageName(),
            Strings.GameList_DefaultName);

        InstallOrStartAppCommand = ReactiveCommand.Create(() => GameListPageViewModel.InstallOrStartApp(App));
        EditAppInfoCommand = ReactiveCommand.Create(() =>
        {
            PendingAction = PendingDetailAction.EditAppInfo;
            Close?.Invoke(false);
        });
        UnlockAchievementCommand = ReactiveCommand.Create(() =>
        {
            PendingAction = PendingDetailAction.UnlockAchievement;
            Close?.Invoke(false);
        });
        ManageCloudArchiveCommand = ReactiveCommand.Create(() => GameListPageViewModel.ManageCloudArchive_Click(App));
        OpenFolderCommand = ReactiveCommand.Create(() => GameListPageViewModel.OpenFolder(App));
        NavAppToSteamViewCommand = ReactiveCommand.Create(() => GameListPageViewModel.NavAppToSteamView(App));
        NavAppScreenshotToSteamViewCommand = ReactiveCommand.Create(() => GameListPageViewModel.NavAppScreenshotToSteamView(App));
        CopyAppIdCommand = ReactiveCommand.CreateFromTask(async () =>
        {
            await Clipboard2.SetTextAsync(App.AppId.ToString());
            Toast.Show(ToastIcon.Success, Strings.CopyToClipboard);
        });
        CopyTextCommand = ReactiveCommand.CreateFromTask<string?>(async text =>
        {
            if (string.IsNullOrEmpty(text))
                return;
            await Clipboard2.SetTextAsync(text);
            Toast.Show(ToastIcon.Success, Strings.CopyToClipboard);
        });
        CopyAllLocalizedNamesCommand = ReactiveCommand.CreateFromTask(async () =>
        {
            if (LocalizedNameItems.Count == 0)
                return;
            var all = string.Join(Environment.NewLine, LocalizedNameItems.Select(static x => $"{x.LanguageLabel}: {x.Name}"));
            await Clipboard2.SetTextAsync(all);
            Toast.Show(ToastIcon.Success, Strings.CopyToClipboard);
        });
        OpenStoreUrlCommand = ReactiveCommand.CreateFromTask(() => Browser2.OpenAsync(string.Format(SteamApiUrls.STEAMSTORE_APP_URL, App.AppId)));
        OpenSteamDbUrlCommand = ReactiveCommand.CreateFromTask(() => Browser2.OpenAsync(string.Format(SteamApiUrls.STEAMDBINFO_APP_URL, App.AppId)));
        OpenSteamCardUrlCommand = ReactiveCommand.CreateFromTask(() => Browser2.OpenAsync(string.Format(SteamApiUrls.STEAMCARDEXCHANGE_APP_URL, App.AppId)));
    }

    public static string FormatOSList(string? osList) =>
        GameListDisplayHelper.FormatOSList(osList);
}
