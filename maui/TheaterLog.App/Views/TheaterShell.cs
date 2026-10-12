namespace TheaterLog.App;

internal sealed class TheaterShell : Shell
{
    public TheaterShell(ClientUi ui)
    {
        FlyoutBehavior = FlyoutBehavior.Disabled;
        BackgroundColor = Ui.Surface;
        Shell.SetBackgroundColor(this, Ui.Surface);
        Shell.SetTitleColor(this, Colors.White);
        Shell.SetForegroundColor(this, Colors.White);
        Shell.SetTabBarBackgroundColor(this, Ui.Surface);
        Shell.SetTabBarForegroundColor(this, Ui.Gold);
        Shell.SetTabBarUnselectedColor(this, Color.FromArgb("#BABCC7"));
        var log = new LogPage(ui);
        var tabs = new TabBar();
        AddTab(tabs, "Circle", "circle", new CirclePage(ui));
        AddTab(tabs, "Discover", "discover", new DiscoverPage(ui, log, () => GoToAsync("//log")));
        AddTab(tabs, "Log", "log", log);
        AddTab(tabs, "Diary", "diary", new DiaryPage(ui));
        Items.Add(tabs);
        ToolbarItems.Add(new ToolbarItem("Settings", null, async () =>
            await Navigation.PushAsync(new SettingsPage(ui))));
    }

    private static void AddTab(TabBar tabs, string title, string route, ContentPage page) =>
        tabs.Items.Add(new ShellContent { Title = title, Route = route, Content = page });

    public Task RefreshCurrentAsync() => CurrentPage is ClientPage page ? page.RefreshAsync() : Task.CompletedTask;
}
