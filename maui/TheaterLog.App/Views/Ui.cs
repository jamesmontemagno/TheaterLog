using Microsoft.Extensions.Logging;
using TheaterLog.Client;

namespace TheaterLog.App;

internal sealed class ClientUi(ClientSession session, ILogger logger)
{
    public ClientSession Session { get; } = session;
    public SemaphoreSlim Gate { get; } = new(1, 1);
    public void Report(Exception error) =>
        logger.LogWarning("Client operation failed ({ErrorType}).", error.GetType().Name);
}

internal static class Ui
{
    public static readonly Color Canvas = Color.FromArgb("#090A0F");
    public static readonly Color Gold = Color.FromArgb("#FFC25C");
    public static readonly Color Surface = Color.FromArgb("#181A22");
    public static Label Heading(string text) => new()
    {
        Text = text, FontSize = 28, FontAttributes = FontAttributes.Bold, Margin = new Thickness(0, 8)
    };
    public static Label Note(string text) => new() { Text = text, TextColor = Color.FromArgb("#BABCC7") };
    public static Button Action(string title, string id, Func<Task> action, string? icon = null)
    {
        var button = new Button { Text = title, AutomationId = id };
        if (icon is not null)
        {
            var image = AppIcons.Source(icon);
            image.SetBinding(FontImageSource.ColorProperty, new Binding(nameof(Button.TextColor), source: button));
            button.ImageSource = image;
            button.ContentLayout = new Button.ButtonContentLayout(Button.ButtonContentLayout.ImagePosition.Left, 8);
        }
        button.Clicked += async (_, _) => await action();
        return button;
    }
    public static string Details(DateTimeOffset date, int? rating, string? reaction, string? location) =>
        string.Join("  |  ", new[]
        {
            date.ToLocalTime().ToString("d"),
            rating.HasValue ? $"{rating.Value / 2.0:0.0} / 5 stars" : null,
            reaction, location
        }.Where(x => !string.IsNullOrWhiteSpace(x)));

    public static View MovieRow(Movie movie, string subtitle)
    {
        var row = new Grid { ColumnDefinitions = { new(74), new(GridLength.Star) }, ColumnSpacing = 16, Padding = 12 };
        var poster = Poster(movie, 74, 111);
        var copy = new VerticalStackLayout { Spacing = 6, VerticalOptions = LayoutOptions.Center };
        copy.Add(new Label { Text = movie.Title, FontSize = 18, FontAttributes = FontAttributes.Bold });
        copy.Add(Note(subtitle));
        row.Add(poster);
        row.Add(copy, 1);
        return row;
    }

    public static Image Poster(Movie movie, double width, double height)
    {
        var url = movie.PosterUrl();
        var poster = new Image
        {
            Source = url ?? "poster_placeholder.png", Aspect = Aspect.AspectFit,
            WidthRequest = width, HeightRequest = height
        };
        SemanticProperties.SetDescription(poster, url is null
            ? $"Poster unavailable for {movie.Title}" : $"Poster for {movie.Title}");
        return poster;
    }
}

internal static class AppIcons
{
    public const string FontFamily = "FontAwesomeSolid";
    public const string Users = "\uf0c0";
    public const string Search = "\uf002";
    public const string Plus = "\uf067";
    public const string Film = "\uf008";
    public const string Ticket = "\uf145";
    public const string Settings = "\uf013";

    public static FontImageSource Source(string glyph) => new()
    {
        FontFamily = FontFamily, Glyph = glyph, Size = 24, Color = Colors.White
    };
}

internal abstract class ClientPage : ContentPage
{
    protected readonly ClientUi UiContext;
    protected ClientSession Session => UiContext.Session;
    protected readonly Label Error = new() { TextColor = Color.FromArgb("#FFB4AB"), IsVisible = false, AutomationId = "ErrorMessage" };
    private readonly ActivityIndicator activity = new() { Color = Ui.Gold, IsVisible = false };
    protected readonly Grid Body = new();
    private bool busy;

    protected ClientPage(ClientUi ui, string title)
    {
        UiContext = ui;
        Title = title;
        var root = new Grid
        {
            RowDefinitions = { new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star) },
            Padding = new Thickness(20, 8, 20, 0), RowSpacing = 8
        };
        root.Add(Error);
        root.Add(activity, 0, 1);
        root.Add(Body, 0, 2);
        Content = root;
    }

    protected async Task RunAsync(Func<Task> action)
    {
        if (busy) return;
        busy = true;
        Body.IsEnabled = false;
        activity.IsVisible = activity.IsRunning = true;
        Error.IsVisible = false;
        await UiContext.Gate.WaitAsync();
        try { await action(); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or ApiException or
            ArgumentException or InvalidOperationException or IOException or System.Text.Json.JsonException or
            System.Security.Cryptography.CryptographicException)
        {
            UiContext.Report(ex);
            Error.Text = ex is HttpRequestException or TaskCanceledException
                ? "Could not reach the API. Check your connection and retry. Pending visits remain on this device."
                : ex.Message;
            if (ex is ApiException { Status: System.Net.HttpStatusCode.Unauthorized })
                Error.Text += " Your credential may have been rotated on another device. Save your recovery code before resetting this app.";
            Error.IsVisible = true;
            SemanticScreenReader.Default.Announce(Error.Text);
        }
        finally
        {
            UiContext.Gate.Release();
            busy = false;
            Body.IsEnabled = true;
            activity.IsVisible = activity.IsRunning = false;
        }
    }

    protected void Form(params View[] children)
    {
        var stack = new VerticalStackLayout { Spacing = 16, Padding = new Thickness(0, 0, 0, 24), MaximumWidthRequest = 720 };
        foreach (var child in children) stack.Add(child);
        Body.Add(new ScrollView { Content = stack });
    }

    public virtual Task RefreshAsync() => Task.CompletedTask;
}
