using BD.WTTS.Client.Resources;
using DynamicData;
using static BD.WTTS.Services.IMicroServiceClient;

namespace BD.WTTS.UI.ViewModels;

public sealed partial class HomePageViewModel : TabItemViewModel
{
    public const string OfficialWebsite_Article = Constants.Urls.OfficialWebsite_Article;
    public const string OfficialWebsite_Article_Detail_ = Constants.Urls.OfficialWebsite_Article_Detail_;

    public override string Name => Strings.Welcome;

    public override string IconKey => "avares://BD.WTTS.Client.Avalonia/UI/Assets/Icons/home.ico";

    [Reactive]
    public partial ObservableCollection<ArticleItemDTO> Articles { get; set; }

    [Reactive]
    public partial ObservableCollection<AdvertisementDTO> NavigationBanners { get; set; }

    [Reactive]
    public partial bool IsArticlesLoading { get; set; } = true;

    [Reactive]
    public partial bool IsBannersLoading { get; set; } = true;

    bool isLoading;

    public ICommand NavgationToMenuPageCommand { get; }

    public HomePageViewModel()
    {
        Articles = new ObservableCollection<ArticleItemDTO>();
        NavigationBanners = new ObservableCollection<AdvertisementDTO>();

        NavgationToMenuPageCommand = ReactiveCommand.Create<TabItemViewModel>(NavgationToMenuPage);
    }

    public async Task GetServerContent()
    {
        if (isLoading)
            return;

        isLoading = true;
        IsArticlesLoading = IsBannersLoading = true;
        try
        {
            await Task.WhenAll(LoadArticles(), LoadBanners());
        }
        finally
        {
            isLoading = false;
        }
    }

    async Task LoadArticles()
    {
        try
        {
            var result = await Instance.Article.Order(null, ArticleOrderBy.DateTime);
            if (result.IsSuccess && result.Content != null)
            {
                Articles = new ObservableCollection<ArticleItemDTO>(result.Content.DataSource.Take(3));
            }
        }
        catch (Exception ex) { ex.LogAndShowT(); }
        finally { IsArticlesLoading = false; }
    }

    async Task LoadBanners()
    {
        try
        {
            var result3 = await Instance.Advertisement.All(AdvertisementType.DeskTopHomeBanner);
            if (result3.IsSuccess && result3.Content != null)
            {
                NavigationBanners.Clear();
                NavigationBanners.Add(result3.Content);
            }
        }
        catch (Exception ex) { ex.LogAndShowT(); }
        finally { IsBannersLoading = false; }
    }

    public void NavgationToMenuPage(TabItemViewModel tabItem)
    {
        INavigationService.Instance.Navigate(tabItem.PageType);
    }
}
