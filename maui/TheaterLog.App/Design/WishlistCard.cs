using TheaterLog.Client;

namespace TheaterLog.App.Design;

/// <summary>Always one column, with unlimited text so scaled type and the entire roster remain readable.</summary>
public sealed class WishlistCard : PressableView
{
    private readonly Artwork poster = Artwork.Poster(null, 110, 12);
    private readonly Label title = Ui.Text(null, TextRole.HeadlineSmall);
    private readonly Label year = Ui.Secondary(null, TextRole.BodyMedium);
    private readonly Label members = Ui.Secondary(null, TextRole.BodyLarge);
    public WishlistItem? Item { get; private set; }

    public WishlistCard() : base(Theme.CardRadius)
    {
        Body = Ui.Card(new VerticalStackLayout
        {
            Spacing = 8,
            Children = { poster, title, year, members }
        });
        MinimumHeightRequest = 48;
        poster.HorizontalOptions = LayoutOptions.Start;
        Hint = "Opens movie details";
        BindingContextChanged += (_, _) =>
        {
            if (BindingContext is not WishlistItem item) return;
            Item = item;
            AutomationId = $"SharedWishlistMovie{item.Movie.Id}";
            poster.Url = item.Movie.PosterUrl("w342");
            title.Text = item.Movie.Title;
            year.Text = item.Movie.Year();
            members.Text = "Shared by " + string.Join(", ", item.Members.Select(m => m.DisplayName));
            Description = $"{title.Text}, {year.Text}. {members.Text}";
        };
    }
}
