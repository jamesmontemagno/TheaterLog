using System.Globalization;
using Microsoft.Maui.Controls.Shapes;
using TheaterLog.Client;

namespace TheaterLog.App.Design;

public static class Formats
{
    public static string Date(DateTimeOffset value, bool year = true) =>
        value.ToLocalTime().ToString(year ? "MMM d, yyyy" : "MMM d", CultureInfo.CurrentCulture);

    public static string Reaction(string? reaction) => reaction switch
    {
        "amazing" => "🤩",
        "liked" => "😊",
        "fine" => "😐",
        "disliked" => "🙁",
        _ => ""
    };

    public static string ReactionText(string? reaction) =>
        reaction is null ? "" : $"{Reaction(reaction)} {DiaryMath.ReactionLabel(reaction)}".Trim();

    public static string Plural(int count, string one, string many) => count == 1 ? $"{count} {one}" : $"{count} {many}";
}

/// <summary>A friend's shared visit. In lists the card opens the movie; on the movie page the review expands in place.</summary>
public sealed class FeedCard : PressableView
{
    private const int CollapsedLines = 3;
    private readonly Artwork poster = Artwork.Poster(null, 94, 12);
    private readonly Label name = Ui.Text(null, TextRole.LabelLarge, Palette.Gold);
    private readonly Label title = Ui.Text(null, TextRole.TitleMedium).Lines(2);
    private readonly Label reaction = Ui.Text(null, TextRole.BodyMedium);
    private readonly ContentView rating = new();
    private readonly Label review = Ui.Text(null, TextRole.BodyMedium, Palette.OnSurfaceVariant).Lines(CollapsedLines);
    private readonly Label date = Ui.Text(null, TextRole.BodySmall, Palette.Outline);
    private readonly Label location = Ui.Text(null, TextRole.BodySmall, Palette.Outline).Lines(1);
    private readonly HorizontalStackLayout place;
    private readonly Button expand;
    private readonly bool expandable;
    private bool expanded;

    public FeedCard(bool expandable = false) : base(22)
    {
        this.expandable = expandable;
        place = new HorizontalStackLayout { Spacing = 4, Children = { Icons.Glyph(Icons.Location, Palette.Outline, 14), location } };
        expand = Ui.Button("Read full review", ButtonKind.Text);
        expand.HorizontalOptions = LayoutOptions.Start;
        expand.Margin = new Thickness(-12, -4, 0, -8);
        expand.Clicked += (_, _) => SetExpanded(!expanded);
        expand.IsVisible = false;

        var details = new VerticalStackLayout
        {
            Spacing = 6,
            Children =
            {
                name, title,
                new HorizontalStackLayout { Spacing = 12, Children = { reaction, rating } },
                review,
                new HorizontalStackLayout { Spacing = 12, Children = { date, place } }
            }
        };
        var grid = new Grid { ColumnDefinitions = [new(94), new(GridLength.Star)], ColumnSpacing = 14 };
        grid.Add(poster, 0);
        grid.Add(details, 1);
        var card = new Border
        {
            Content = expandable ? new VerticalStackLayout { Children = { grid, expand } } : grid,
            Padding = 16,
            BackgroundColor = Colors.White.WithAlpha(0.045f),
            Stroke = Palette.Hairline,
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 22 }
        };
        if (expandable)
        {
            // Expandable cards are not buttons; their text is read normally and the toggle is the only control.
            Children.Clear();
            Add(card);
        }
        else
        {
            Body = card;
            Hint = "Opens movie details";
        }
    }

    public FeedItem? Item { get; private set; }

    public void Show(FeedItem item)
    {
        Item = item;
        poster.Url = item.Movie.PosterUrl("w342");
        name.Text = item.DisplayName;
        title.Text = item.Movie.Title;
        reaction.Text = Formats.ReactionText(item.Reaction);
        reaction.IsVisible = item.Reaction is not null;
        rating.Content = item.RatingHalfStars is { } stars ? Ui.CompactRating(stars) : null;
        review.Text = item.Review;
        review.IsVisible = !string.IsNullOrWhiteSpace(item.Review);
        date.Text = Formats.Date(item.SeenDate);
        location.Text = item.Location;
        place.IsVisible = !string.IsNullOrWhiteSpace(item.Location);
        expand.IsVisible = expandable && (item.Review?.Length ?? 0) > 140;
        SetExpanded(false);
        var parts = new[]
        {
            $"{item.DisplayName} saw {item.Movie.Title}", DiaryMath.ReactionLabel(item.Reaction),
            item.RatingHalfStars is null ? null : DiaryMath.StarsText(item.RatingHalfStars), item.Review, date.Text, item.Location
        };
        var description = string.Join(". ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
        if (expandable) SemanticProperties.SetDescription(this, description);
        else Description = description;
    }

    protected override void OnBindingContextChanged()
    {
        base.OnBindingContextChanged();
        if (BindingContext is FeedItem item) Show(item);
    }

    private void SetExpanded(bool value)
    {
        expanded = value;
        review.MaxLines = value ? -1 : CollapsedLines;
        expand.Text = value ? "Show less" : "Read full review";
    }
}

/// <summary>A 2:3 poster with title and year; one accessible element per film.</summary>
public sealed class PosterCard : PressableView
{
    private readonly Artwork poster = new(16, 40) { AspectRatio = 1.5 };
    private readonly Label title = Ui.Text(null, TextRole.TitleSmall).Lines(2);
    private readonly Label year = Ui.Text(null, TextRole.BodySmall, Palette.OnSurfaceVariant);

    public PosterCard() : base(16)
    {
        Body = new VerticalStackLayout { Spacing = 8, Padding = new Thickness(0, 0, 0, 12), Children = { poster, title, year } };
        Hint = "Opens movie details";
    }

    protected override void OnBindingContextChanged()
    {
        base.OnBindingContextChanged();
        if (BindingContext is not Movie movie) return;
        poster.Url = movie.PosterUrl("w342");
        title.Text = movie.Title;
        year.Text = movie.Year();
        year.IsVisible = year.Text.Length > 0;
        Description = string.IsNullOrEmpty(year.Text) ? movie.Title : $"{movie.Title}, {year.Text}";
    }
}

/// <summary>One cinema visit in the diary. Tapping edits it; the overflow menu offers the remaining actions.</summary>
public sealed class DiaryRow : PressableView
{
    private readonly Artwork poster = Artwork.Poster(null, 66, 10);
    private readonly Label title = Ui.Text(null, TextRole.TitleMedium).Lines(2);
    private readonly Label reaction = Ui.Text(null, TextRole.BodyMedium);
    private readonly ContentView stars = new();
    private readonly Label date = Ui.Text(null, TextRole.BodySmall, Palette.OnSurfaceVariant);
    private readonly Label location = Ui.Text(null, TextRole.BodySmall, Palette.OnSurfaceVariant).Lines(1);
    private readonly Label sharing = Icons.Glyph(Icons.Lock, Palette.OnSurfaceVariant, 14);
    private readonly Microsoft.Maui.Controls.Shapes.Path favorite = new()
    {
        Data = new PathGeometry
        {
            Figures =
            {
                new PathFigure
                {
                    StartPoint = new Point(5, 2),
                    IsClosed = true,
                    Segments =
                    {
                        new LineSegment { Point = new Point(19, 2) },
                        new LineSegment { Point = new Point(19, 22) },
                        new LineSegment { Point = new Point(12, 17) },
                        new LineSegment { Point = new Point(5, 22) }
                    }
                }
            }
        },
        Fill = Palette.Gold,
        Stroke = Palette.Gold,
        StrokeThickness = 1,
        WidthRequest = 14,
        HeightRequest = 18,
        VerticalOptions = LayoutOptions.Center
    };
    private readonly Label sync = Icons.Glyph(Icons.Sync, Palette.Gold, 16);
    private readonly Label status = Ui.Text(null, TextRole.LabelSmall, Palette.Gold);
    private readonly ImageButton more;
    private readonly Func<bool>? showYear;

    public DiaryRow(Func<SessionState> state, Action<DiaryEntry> edit, Action<DiaryEntry> menu, Func<bool>? showYear = null) : base(16)
    {
        State = state;
        this.showYear = showYear;
        more = Ui.IconButton(Icons.MoreVert, "More actions");
        more.VerticalOptions = LayoutOptions.Center;
        more.Clicked += (_, _) => { if (Entry is { } entry) menu(entry); };
        Clicked += (_, _) => { if (Entry is { } entry) edit(entry); };

        var meta = new HorizontalStackLayout { Spacing = 6, Children = { date, Dot(), sharing, location, favorite } };
        var flags = new HorizontalStackLayout { Spacing = 4, Children = { sync, status } };
        var text = new VerticalStackLayout
        {
            Spacing = 4,
            VerticalOptions = LayoutOptions.Center,
            Children = { title, new HorizontalStackLayout { Spacing = 10, Children = { reaction, stars } }, meta, flags }
        };
        var grid = new Grid
        {
            ColumnDefinitions = [new(66), new(GridLength.Star), new(48)],
            ColumnSpacing = 14,
            Padding = new Thickness(Theme.PagePadding, 10, 4, 10)
        };
        grid.Add(poster, 0);
        grid.Add(text, 1);
        Body = grid;
        Hint = "Edits this visit";
        Add(more);
        more.HorizontalOptions = LayoutOptions.End;
        more.Margin = new Thickness(0, 0, 4, 0);
    }

    public DiaryEntry? Entry { get; private set; }

    private Func<SessionState> State { get; }

    protected override void OnBindingContextChanged()
    {
        base.OnBindingContextChanged();
        if (BindingContext is not DiaryEntry entry) return;
        Entry = entry;
        var state = State();
        var viewing = entry.Value;
        var movie = state.Movies.TryGetValue(viewing.MovieId, out var known) ? known : null;
        poster.Url = movie?.PosterUrl("w342");
        title.Text = movie?.Title ?? $"Movie #{viewing.MovieId}";
        reaction.Text = Formats.Reaction(viewing.Reaction);
        reaction.IsVisible = viewing.Reaction is not null;
        stars.Content = viewing.RatingHalfStars is null ? null : Ui.Stars(viewing.RatingHalfStars, 14);
        date.Text = Formats.Date(viewing.SeenDate, year: showYear?.Invoke() ?? false);
        var shared = viewing.IsShared(state.Group);
        favorite.IsVisible = state.Favorites.Contains(viewing.MovieId);
        sharing.Text = shared ? Icons.Group : Icons.Lock;
        location.Text = viewing.Location;
        location.IsVisible = !string.IsNullOrWhiteSpace(viewing.Location);
        var (statusText, statusColor) = entry.Status switch
        {
            EntryStatus.Pending => ("Waiting to sync", Palette.Gold),
            EntryStatus.Conflict => ("Needs your decision", Palette.Gold),
            EntryStatus.Blocked => ("Couldn't sync", Palette.Error),
            _ => ((string?)null, Palette.Gold)
        };
        sync.IsVisible = status.IsVisible = statusText is not null;
        sync.Text = entry.Status == EntryStatus.Pending ? Icons.Sync : Icons.Warning;
        sync.TextColor = status.TextColor = statusColor;
        status.Text = statusText;
        var parts = new[]
        {
            title.Text, DiaryMath.ReactionLabel(viewing.Reaction),
            viewing.RatingHalfStars is null ? null : DiaryMath.StarsText(viewing.RatingHalfStars),
            Formats.Date(viewing.SeenDate), viewing.Location, shared ? $"Shared with {state.Group!.Name}" : "Private", statusText
        };
        Description = string.Join(". ", parts.Where(p => !string.IsNullOrWhiteSpace(p))
            .Concat(favorite.IsVisible ? ["Favorite"] : []));
        SemanticProperties.SetDescription(more, $"More actions for {title.Text}");
    }

    private static Label Dot() => Ui.Text("·", TextRole.BodySmall, Palette.OnSurfaceVariant);
}
