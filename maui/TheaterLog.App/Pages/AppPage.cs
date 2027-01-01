using Microsoft.Maui.Controls.Shapes;
using TheaterLog.App.Design;
using TheaterLog.App.Services;
using TheaterLog.Client;

namespace TheaterLog.App.Pages;

public static class Routes
{
    public const string Movie = "movie";
    public const string Log = "log";
    public const string Editor = "editor";
    public const string Settings = "settings";
    public const string ManageCircles = "managecircles";
    public const string CircleDetails = "circledetails";
    public const string GroupSetup = "groupsetup";
    public const string Conflicts = "conflicts";
    public const string Recover = "recover";
    public const string RecoveryCode = "recoverycode";
    public const string Licenses = "licenses";
    public const string Favorites = "favorites";
    public const string Wrapped = "wrapped";
}

/// <summary>Shell navigation helpers. Repeated taps while a push is in flight are ignored.</summary>
public static class Nav
{
    private static bool navigating;

    public static Task OpenMovie(Movie movie) => Go(Routes.Movie, new ShellNavigationQueryParameters { ["movie"] = movie });

    public static Task OpenLog() => Go(Routes.Log);

    public static Task OpenWrapped(WrappedKind kind) => Go(Routes.Wrapped, new ShellNavigationQueryParameters { ["kind"] = kind });

    public static Task OpenEditor(Movie movie, string? viewingId = null)
    {
        var parameters = new ShellNavigationQueryParameters { ["movie"] = movie };
        if (viewingId is not null) parameters["viewingId"] = viewingId;
        return Go(Routes.Editor, parameters);
    }

    public static async Task Go(string route, ShellNavigationQueryParameters? parameters = null)
    {
        if (navigating || Shell.Current is null) return;
        navigating = true;
        try
        {
            if (parameters is null) await Shell.Current.GoToAsync(route);
            else await Shell.Current.GoToAsync(route, parameters);
        }
        finally
        {
            navigating = false;
        }
    }

    public static Task Back() => Shell.Current?.GoToAsync("..") ?? Task.CompletedTask;
}

/// <summary>
/// Base page: the app-wide status strip, a snackbar, error reporting and a render callback that runs while the page
/// is visible and whenever committed session state changes.
/// </summary>
public abstract class AppPage : ContentPage
{
    private readonly Grid root;
    private readonly ContentView strip = new() { IsVisible = false };
    private readonly Snackbar snackbar = new();
    private readonly bool showStatus;
    private readonly Starfield? sky;
    private StatusBanner? banner;
    private View? body;
    private bool busy;

    protected AppPage(SessionHost host, string? title = null, bool showStatus = true)
    {
        Host = host;
        Title = title;
        this.showStatus = showStatus;
        root = new Grid { RowDefinitions = [new(GridLength.Auto), new(GridLength.Star)] };
        if (Themes.Current.Starfield)
        {
            sky = new Starfield();
            root.Add(sky, 0, 0);
            Grid.SetRowSpan(sky, 2);
        }
        root.Add(strip, 0, 0);
        root.Add(snackbar, 0, 0);
        Grid.SetRowSpan(snackbar, 2);
        Content = root;
    }

    protected SessionHost Host { get; }

    protected ClientSession Session => Host.Session;

    protected SessionState State => Host.State;

    /// <summary>When false the status strip is informational only (for example on the screens it would open).</summary>
    protected virtual bool StripNavigates => true;

    protected View Body
    {
        get => body!;
        set
        {
            if (body is not null) root.Remove(body);
            body = value;
            root.Insert(sky is null ? 0 : 1, value);
            Grid.SetRow(value, 1);
        }
    }

    /// <summary>Lets edge-to-edge pages place content under the status strip row.</summary>
    protected Grid Root => root;

    protected override void OnAppearing()
    {
        base.OnAppearing();
        Host.Changed -= OnHostChanged;
        Host.Changed += OnHostChanged;
        OnHostChanged(Host.State);
    }

    protected override void OnDisappearing()
    {
        Host.Changed -= OnHostChanged;
        base.OnDisappearing();
    }

    protected virtual void Render(SessionState state) { }

    protected void Refresh() => OnHostChanged(Host.State);

    public void Toast(string message) => snackbar.Show(message);

    protected Task ShowError(Exception error) => DisplayAlertAsync("TheaterLog", ClientSession.Describe(error), "OK");

    protected Task<bool> Confirm(string title, string message, string accept) => DisplayAlertAsync(title, message, accept, "Cancel");

    /// <summary>Runs one user action at a time, shows progress on <paramref name="button"/> and reports failures.</summary>
    protected async Task<bool> Run(Func<Task> work, Button? button = null, string? busyText = null)
    {
        if (busy) return false;
        busy = true;
        var text = button?.Text;
        if (button is not null)
        {
            button.IsEnabled = false;
            if (busyText is not null) button.Text = busyText;
        }
        try
        {
            await work();
            return true;
        }
        catch (OperationCanceledException error) when (error is not TaskCanceledException) { return false; }
        catch (Exception error)
        {
            await ShowError(error);
            return false;
        }
        finally
        {
            busy = false;
            if (button is not null)
            {
                button.Text = text;
                button.IsEnabled = true;
            }
            Refresh();
        }
    }

    private void OnHostChanged(SessionState state)
    {
        if (showStatus) UpdateStrip(StatusBanner.For(state));
        Render(state);
    }

    private void UpdateStrip(StatusBanner? next)
    {
        if (next == banner) return;
        banner = next;
        strip.IsVisible = next is not null;
        if (next is null)
        {
            strip.Content = null;
            return;
        }
        var (glyph, background, foreground) = next.Kind switch
        {
            StatusKind.Demo => (Icons.Slideshow, Palette.GoldContainer, Palette.OnGoldContainer),
            StatusKind.Revoked => (Icons.KeyOff, Palette.ErrorContainer, Palette.OnErrorContainer),
            StatusKind.MissingCredential => (Icons.KeyOff, Palette.ErrorContainer, Palette.OnErrorContainer),
            StatusKind.Offline => (Icons.CloudOff, Palette.SurfaceHigh, Palette.OnSurface),
            StatusKind.Attention => (Icons.Warning, Palette.GoldContainer, Palette.OnGoldContainer),
            StatusKind.Syncing => (Icons.Sync, Palette.SurfaceHigh, Palette.OnSurface),
            _ => (Icons.Schedule, Palette.SurfaceHigh, Palette.OnSurface)
        };
        var route = next.Kind switch
        {
            StatusKind.Revoked or StatusKind.MissingCredential => Routes.Recover,
            StatusKind.Attention => Routes.Conflicts,
            _ => null
        };
        var row = new Grid
        {
            ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)],
            ColumnSpacing = 12,
            Padding = new Thickness(16, 10),
            BackgroundColor = background,
            MinimumHeightRequest = route is null ? 0 : 48
        };
        row.Add(Icons.Glyph(glyph, foreground, 18), 0);
        row.Add(Ui.Text(next.Text, TextRole.LabelLarge, foreground), 1);
        if (route is not null && StripNavigates)
        {
            row.Add(Icons.Glyph(Icons.ChevronRight, foreground, 20), 2);
            var hint = route == Routes.Recover ? "Opens identity recovery" : "Opens the changes that need a decision";
            strip.Content = Ui.Pressable(row, next.Text, async (_, _) => await Nav.Go(route), hint: hint);
        }
        else
        {
            SemanticProperties.SetDescription(row, next.Text);
            strip.Content = row;
        }
    }
}

/// <summary>A tab destination: no toolbar, an in-content headline and trailing actions.</summary>
public abstract class DestinationPage : AppPage
{
    protected DestinationPage(SessionHost host, string title) : base(host, title)
    {
        Shell.SetNavBarIsVisible(this, false);
    }

    protected static View Header(string title, params View[] actions)
    {
        var grid = new Grid
        {
            ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)],
            Padding = new Thickness(Theme.PagePadding, 8, 8, 0),
            MinimumHeightRequest = 56
        };
        var label = Ui.Heading(title, TextRole.TitleLarge);
        label.VerticalOptions = LayoutOptions.Center;
        grid.Add(label, 0);
        var row = new HorizontalStackLayout { Spacing = 0 };
        foreach (var action in actions) row.Add(action);
        grid.Add(row, 1);
        return grid;
    }
}

/// <summary>Simple centered status screens shown before the session is ready.</summary>
public sealed class LaunchPage : ContentPage
{
    public LaunchPage()
    {
        NavigationPage.SetHasNavigationBar(this, false);
        Content = new VerticalStackLayout
        {
            Spacing = 24,
            VerticalOptions = LayoutOptions.Center,
            HorizontalOptions = LayoutOptions.Center,
            Children =
            {
                Icons.Glyph(Icons.Ticket, Palette.Gold, 72, filled: true),
                new ActivityIndicator { IsRunning = true, WidthRequest = 32, HeightRequest = 32 }
            }
        };
        SemanticProperties.SetDescription(Content, "Opening your log");
    }
}

public sealed class StoreFailurePage : ContentPage
{
    public StoreFailurePage(SessionHost host, AppNavigator navigator)
    {
        var retry = Ui.Button("Try again", ButtonKind.Filled, Icons.Refresh, async (_, _) => await navigator.RetryAsync());
        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(28, 64),
                Spacing = 16,
                Children =
                {
                    Badge(Icons.Error),
                    Ui.Heading("Your log is safe", TextRole.HeadlineMedium),
                    Ui.Secondary("The local store could not open. No data was reset. Restart the app or contact support.", TextRole.BodyLarge),
                    Ui.Secondary(host.StartError, TextRole.BodyMedium),
                    retry
                }
            }
        };
    }

    internal static View Badge(string glyph) => new Border
    {
        WidthRequest = 72,
        HeightRequest = 72,
        HorizontalOptions = LayoutOptions.Start,
        BackgroundColor = Palette.GoldContainer,
        StrokeThickness = 0,
        StrokeShape = new RoundRectangle { CornerRadius = Themes.Radius(36) },
        Content = Icons.Glyph(glyph, Palette.Gold, 36)
    };
}

public sealed class EndpointPage : ContentPage
{
    public EndpointPage(SessionHost host, AppNavigator navigator)
    {
        var input = new Entry { Text = AppConfig.Endpoint, Keyboard = Keyboard.Url, AutomationId = "ApiEndpoint", ReturnType = ReturnType.Go };
        var field = new Field("API URL", input, "Your deployed HTTPS API, ending in /api/v1.") { Support = host.StartError };
        async void Save(object? sender, EventArgs e)
        {
            try
            {
                _ = new ApiClient(new HttpClient(), input.Text?.Trim() ?? "");
            }
            catch (ArgumentException error)
            {
                field.Support = error.Message;
                return;
            }
            AppConfig.Endpoint = input.Text!.Trim();
            await navigator.RetryAsync();
        }
        input.Completed += Save;
        var save = Ui.Button("Use this API", ButtonKind.Filled, Icons.Check, Save);
        save.AutomationId = "SaveEndpoint";
        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(28, 64),
                Spacing = 20,
                Children =
                {
                    StoreFailurePage.Badge(Icons.LinkOff),
                    Ui.Heading("Connect TheaterLog", TextRole.HeadlineMedium),
                    Ui.Secondary("Enter your deployed HTTPS API URL, including /api/v1. No TMDB token belongs in this app.", TextRole.BodyLarge),
                    field,
                    save
                }
            }
        };
    }
}
