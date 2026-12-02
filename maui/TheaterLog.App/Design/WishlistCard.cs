using TheaterLog.Client;

namespace TheaterLog.App.Design;

/// <summary>Always one column, with unlimited text so scaled type and the entire roster remain readable.</summary>
public sealed class WishlistCard : PressableView
{
    private readonly Artwork poster = Artwork.Poster(null, 110, 12);
    private readonly Label title = Ui.Text(null, TextRole.HeadlineSmall);
    private readonly Label year = Ui.Secondary(null, TextRole.BodyMedium);
    private readonly Label members = Ui.Secondary(null, TextRole.BodyLarge);
    private readonly Label crew = Ui.Text(null, TextRole.BodyMedium, Palette.Gold);
    public WishlistItem? Item { get; private set; }
    public event EventHandler? ItemChanged;

    public WishlistCard() : base(Theme.CardRadius)
    {
        Body = Ui.Card(new VerticalStackLayout
        {
            Spacing = 8,
            Children = { poster, title, year, members, crew }
        });
        MinimumHeightRequest = 48;
        poster.HorizontalOptions = LayoutOptions.Start;
        Hint = "Opens movie details";
        BindingContextChanged += (_, _) =>
        {
            SetCrewViewings(null);
            Item = null;
            if (BindingContext is not WishlistItem item) return;
            Item = item;
            AutomationId = $"SharedWishlistMovie{item.Movie.Id}";
            poster.Url = item.Movie.PosterUrl("w342");
            title.Text = item.Movie.Title;
            year.Text = item.Movie.Year();
            members.Text = "Shared by " + string.Join(", ", item.Members.Select(m => m.DisplayName));
            Description = $"{title.Text}, {year.Text}. {members.Text}";
            ItemChanged?.Invoke(this, EventArgs.Empty);
        };
    }

    public void SetCrewViewings(CrewViewingStatus? status)
    {
        crew.Text = status?.Text;
        crew.IsVisible = status is not null;
        crew.TextColor = status?.Viewers is { Count: > 0 } ? Palette.Gold : Palette.OnSurfaceVariant;
        if (Item is not { } item) return;
        Description = $"{item.Movie.Title}, {item.Movie.Year()}. Shared by " +
            string.Join(", ", item.Members.Select(member => member.DisplayName)) +
            (status is null ? "" : $". {status.AccessibilityText}");
    }
}
