using TheaterLog.App.Design;
using TheaterLog.App.Pages;

namespace TheaterLog.App;

/// <summary>The four-destination Material navigation bar. Selected destinations use filled icons.</summary>
public sealed class MainShell : Shell
{
    private readonly List<(Tab Tab, string Glyph)> tabs = [];

    public MainShell(IServiceProvider services)
    {
        FlyoutBehavior = FlyoutBehavior.Disabled;
        SetBackgroundColor(this, Palette.Canvas);
        SetForegroundColor(this, Palette.OnSurface);
        SetTitleColor(this, Palette.OnSurface);
        SetTabBarBackgroundColor(this, Palette.Surface);
        SetTabBarForegroundColor(this, Palette.OnSurface);
        SetTabBarTitleColor(this, Palette.OnSurface);
        SetTabBarUnselectedColor(this, Palette.OnSurfaceVariant);

        var bar = new TabBar
        {
            Items =
            {
                Destination<CirclePage>(services, "Circle", "circle", Icons.Groups),
                Destination<DiscoverPage>(services, "Discover", "discover", Icons.Search),
                Destination<LogPage>(services, "Log", "log", Icons.AddCircle),
                Destination<DiaryPage>(services, "My Log", "diary", Icons.Ticket)
            }
        };
        Items.Add(bar);
        UpdateIcons();
    }

    internal Task FlushEditorsAsync() =>
        Task.WhenAll(tabs.SelectMany(entry => entry.Tab.Stack).OfType<EditorPage>()
            .Distinct().Select(editor => editor.FlushAndDetachAsync()));

    protected override void OnNavigated(ShellNavigatedEventArgs args)
    {
        base.OnNavigated(args);
        UpdateIcons();
    }

    internal bool CanOpenAlert => Navigation.ModalStack.Count == 0 &&
        CurrentPage is not (EditorPage or GroupSetupPage or RecoverPage or RecoveryCodePage) &&
        !tabs.Any(entry => entry.Tab.Stack.Any(p => p is EditorPage or GroupSetupPage or RecoverPage));

    internal bool CanOpenInvite => CanOpenAlert && CurrentPage is DestinationPage;

    protected override async void OnNavigating(ShellNavigatingEventArgs args)
    {
        base.OnNavigating(args);
        if (args.Source != ShellNavigationSource.Pop || CurrentPage is not EditorPage { CanLeave: false } editor) return;
        var deferral = args.GetDeferral();
        try
        {
            if (!await editor.ConfirmDiscardAsync()) args.Cancel();
        }
        finally
        {
            deferral.Complete();
        }
    }

    private Tab Destination<T>(IServiceProvider services, string title, string route, string glyph) where T : Page
    {
        var tab = new Tab
        {
            Title = title,
            Route = route,
            Items = { new ShellContent { Route = route + "root", ContentTemplate = new DataTemplate(() => services.GetRequiredService<T>()) } }
        };
        tabs.Add((tab, glyph));
        return tab;
    }

    private void UpdateIcons()
    {
        var current = CurrentItem?.CurrentItem;
        foreach (var (tab, glyph) in tabs)
        {
            var selected = tab == current;
            if (tab.Icon is FontImageSource icon && icon.FontFamily == (selected ? Fonts.SymbolsFilled : Fonts.Symbols)) continue;
            tab.Icon = Icons.Source(glyph, Palette.OnSurface, 24, selected);
        }
    }
}
