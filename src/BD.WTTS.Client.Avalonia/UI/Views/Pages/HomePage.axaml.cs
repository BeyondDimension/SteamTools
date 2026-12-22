namespace BD.WTTS.UI.Views.Pages;

public partial class HomePage : ReactiveUserControl<HomePageViewModel>
{
    public HomePage()
    {
        InitializeComponent();
        this.SetViewModel<HomePageViewModel>(useCache: true);
    }
}
