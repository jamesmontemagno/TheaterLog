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

/// <summary>
/// A shared visit from the circle. In lists the card opens the movie and, when given the page's expanded reviews, a long
/// review expands below the summary; on the movie page the review expands in place. Below the visit, emoji reactions
/// sit on the left, a Reply button on the right, and the reply thread underneath.
/// </summary>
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
    private readonly ReactionBar reactions;
    private readonly Button replyButton;
    private readonly ReplyThread replies;
    private readonly Grid actions;
    private readonly VerticalStackLayout footer;
    private readonly Func<string?>? me;
    private readonly Func<FeedItem, string, string, Task<bool>>? reply;
    private readonly ReplyDrafts drafts;
    private readonly Func<string>? scope;
    private readonly ISet<string>? expandedReviews;
    private readonly bool expandable;
    private bool expanded;
    private bool replying;

    /// <param name="me">The signed-in identity, used to highlight your reaction and hide the picker on your own visits.</param>
    /// <param name="react">Called with the emoji kind you tapped; omit it to show reactions read-only.</param>
    /// <param name="reply">Sends a reply (visit, text, comment ID) and returns whether it was stored; omit it to hide the Reply button.</param>
    /// <param name="deleteReply">Deletes a reply you may remove; omit it to show replies read-only.</param>
    /// <param name="drafts">Unsent replies, shared by the page so a failed reply survives cards being recycled or rebuilt.</param>
    /// <param name="expandedReviews">In lists, the visits whose full review is showing, kept by the page so recycled
    /// cards stay expanded; omit it to keep list reviews collapsed.</param>
    public FeedCard(bool expandable = false, Func<string?>? me = null, Func<FeedItem, string, Task>? react = null,
        Func<FeedItem, string, string, Task<bool>>? reply = null, Func<FeedItem, FeedComment, Task>? deleteReply = null,
        ReplyDrafts? drafts = null, Func<string>? scope = null, ISet<string>? expandedReviews = null) : base(22)
    {
        this.expandable = expandable;
        this.expandedReviews = expandable ? null : expandedReviews;
        this.me = me;
        this.reply = reply;
        this.drafts = drafts ?? new ReplyDrafts();
        this.scope = scope;
        reactions = new ReactionBar(me, react);
        replies = new ReplyThread(me, deleteReply, showAll: expandable);
        replyButton = Ui.Button("Reply", ButtonKind.Text, Icons.Review, async (_, _) => await Reply());
        replyButton.HeightRequest = replyButton.MinimumHeightRequest = 36;
        replyButton.Padding = new Thickness(10, 0);
        replyButton.Margin = new Thickness(0, 0, -6, 0);
        replyButton.VerticalOptions = LayoutOptions.Start;
        // Reactions keep the left of the row; the Reply button stays pinned right however many emoji chips wrap.
        actions = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 8 };
        actions.Add(reactions, 0);
        actions.Add(replyButton, 1);
        footer = new VerticalStackLayout { Padding = new Thickness(16, 0, 16, 14), Spacing = 8, Children = { actions, replies } };
        place = new HorizontalStackLayout { Spacing = 4, Children = { Icons.Glyph(Icons.Location, Palette.Outline, 14), location } };
        expand = Ui.Button("Read full review", ButtonKind.Text);
        expand.HorizontalOptions = LayoutOptions.Start;
        expand.Margin = new Thickness(-12, -4, 0, -8);
        expand.Clicked += (_, _) => Toggle();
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
        // The frame is decoration behind both rows so the reaction controls stay outside the card's tap overlay.
        var frame = new Border
        {
            BackgroundColor = Palette.SurfaceLow,
            Stroke = Palette.Hairline,
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = Themes.Radius(22) }
        };
        AutomationProperties.SetIsInAccessibleTree(frame, false);
        Grid.SetRowSpan(frame, 2);
        RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto)];
        Grid.SetRow(footer, 1);
        if (expandable)
        {
            // Expandable cards are not buttons; their text is read normally and the toggle is the only control.
            Children.Clear();
            Add(new VerticalStackLayout { Padding = new Thickness(16, 16, 16, 8), Children = { grid, expand } });
        }
        else
        {
            Body = new ContentView { Padding = new Thickness(16, 16, 16, 10), Content = grid };
            Hint = "Opens movie details";
            // The toggle sits under the summary, aligned with the review text, outside the card's tap target.
            expand.Margin = new Thickness(94 + 14 - 12, -14, 0, -6);
            footer.Insert(0, expand);
        }
        Insert(0, frame);
        Add(footer);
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
        expand.IsVisible = (expandable || expandedReviews is not null) && IsLong(item.Review);
        SetExpanded(expand.IsVisible && expandedReviews?.Contains(ReviewKey(item)) == true);
        reactions.Show(item);
        replies.Show(item);
        var identity = me?.Invoke();
        replyButton.IsVisible = reply is not null && identity is not null;
        SemanticProperties.SetDescription(replyButton, item.IdentityId == identity ? "Reply to your visit" : $"Reply to {item.DisplayName}'s visit");
        actions.IsVisible = reactions.IsVisible || replyButton.IsVisible;
        footer.IsVisible = actions.IsVisible || replies.IsVisible || (!expandable && expand.IsVisible);
        var parts = new[]
        {
            $"{item.DisplayName} saw {item.Movie.Title}", DiaryMath.ReactionLabel(item.Reaction),
            item.RatingHalfStars is null ? null : DiaryMath.StarsText(item.RatingHalfStars), item.Review, date.Text, item.Location,
            item.Comments.Count == 0 ? null : Formats.Plural(item.Comments.Count, "reply", "replies")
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

    private static bool IsLong(string? text) =>
        text is not null && (text.Length > 140 || text.Count(c => c == '\n') >= CollapsedLines);

    private string ReviewKey(FeedItem item) => $"{scope?.Invoke()}/{item.IdentityId}/{item.Id}";

    private void Toggle()
    {
        SetExpanded(!expanded);
        if (expandedReviews is null || Item is not { } item) return;
        if (expanded) expandedReviews.Add(ReviewKey(item));
        else expandedReviews.Remove(ReviewKey(item));
    }

    private void SetExpanded(bool value)
    {
        expanded = value;
        review.MaxLines = value ? -1 : CollapsedLines;
        expand.Text = value ? "Show less" : "Read full review";
        if (Item is { } item && !expandable)
            SemanticProperties.SetDescription(expand, value ? $"Collapse {item.DisplayName}'s review" : $"Read {item.DisplayName}'s full review");
    }

    private async Task Reply()
    {
        if (replying || Item is not { } item || reply is null || Window?.Page is not { } page) return;
        replying = true;
        try
        {
            var title = item.IdentityId == me?.Invoke() ? "Reply to your visit" : $"Reply to {item.DisplayName}";
            var original = scope?.Invoke();
            var key = $"{original}/{item.IdentityId}/{item.Id}";
            var text = await page.DisplayPromptAsync(title, item.Movie.Title, "Reply", "Cancel", "Write a reply",
                CommentLimits.MaxLength, Keyboard.Chat, drafts.Text(key));
            if (CommentPresentation.Normalize(text) is not { } body || scope?.Invoke() != original) return;
            var id = drafts.Prepare(key, body);
            if (await reply(item, body, id)) drafts.Sent(key, id);
        }
        finally { replying = false; }
    }
}

/// <summary>
/// Replies on a shared visit, oldest first, beside a thin rule. Lists show the newest few with a toggle for the rest;
/// the movie page shows every reply. You can delete your own replies and any reply on your own visit.
/// </summary>
public sealed class ReplyThread : Grid
{
    private readonly Func<string?>? me;
    private readonly Func<FeedItem, FeedComment, Task>? delete;
    private readonly bool showAll;
    private readonly VerticalStackLayout rows = new() { Spacing = 10 };
    private readonly Button toggle;
    private FeedItem? item;
    private string? shownFor;
    private bool expanded;
    private bool deleting;

    public ReplyThread(Func<string?>? me, Func<FeedItem, FeedComment, Task>? delete, bool showAll)
    {
        this.me = me;
        this.delete = delete;
        this.showAll = showAll;
        ColumnDefinitions = [new(2), new(GridLength.Star)];
        ColumnSpacing = 12;
        var rule = new BoxView { Color = Palette.OutlineVariant, WidthRequest = 2, CornerRadius = Themes.Radius(1) };
        AutomationProperties.SetIsInAccessibleTree(rule, false);
        toggle = Ui.Button("", ButtonKind.Text, null, (_, _) => { expanded = !expanded; Render(); });
        toggle.HorizontalOptions = LayoutOptions.Start;
        toggle.HeightRequest = toggle.MinimumHeightRequest = 36;
        toggle.Margin = new Thickness(-12, -6, 0, -4);
        this.Add(rule, 0);
        this.Add(new VerticalStackLayout { Spacing = 6, Children = { toggle, rows } }, 1);
        IsVisible = false;
    }

    public void Show(FeedItem value)
    {
        var identity = me?.Invoke();
        if (item?.Id != value.Id) expanded = false;
        else if (ReferenceEquals(item.Comments, value.Comments) && shownFor == identity) return;
        item = value;
        shownFor = identity;
        Render();
    }

    private void Render()
    {
        if (item is null) return;
        var comments = item.Comments;
        var visible = CommentPresentation.Visible(comments, showAll || expanded);
        var now = DateTimeOffset.UtcNow;
        rows.Children.Clear();
        foreach (var comment in visible) rows.Children.Add(Row(item, comment, now));
        toggle.IsVisible = !showAll && comments.Count > CommentPresentation.Collapsed;
        toggle.Text = expanded ? "Show fewer replies" : $"View all {comments.Count} replies";
        IsVisible = comments.Count > 0;
    }

    private View Row(FeedItem owner, FeedComment comment, DateTimeOffset now)
    {
        var author = CommentPresentation.Author(comment, shownFor);
        var name = Ui.Text(author, TextRole.LabelLarge, Palette.Gold);
        var age = Ui.Text(CommentPresentation.Age(comment.CreatedAt, now), TextRole.BodySmall, Palette.Outline);
        name.VerticalOptions = age.VerticalOptions = LayoutOptions.Center;
        var body = new VerticalStackLayout
        {
            Spacing = 2,
            Children = { new HorizontalStackLayout { Spacing = 8, Children = { name, age } }, Ui.Text(comment.Text, TextRole.BodyMedium) }
        };
        AutomationProperties.SetIsInAccessibleTree(body, true);
        AutomationProperties.SetExcludedWithChildren(body, true);
        var whose = comment.IdentityId == shownFor ? "your" : $"{comment.DisplayName}'s";
        SemanticProperties.SetDescription(body, comment.IdentityId == shownFor ? $"Your reply: {comment.Text}" : $"{author} replied: {comment.Text}");
        var row = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 4 };
        row.Add(body, 0);
        if (delete is not null && CommentPresentation.CanDelete(owner, comment, shownFor))
        {
            var remove = Ui.IconButton(Icons.Delete, $"Delete {whose} reply", async (_, _) => await Delete(comment), Palette.Outline);
            remove.VerticalOptions = LayoutOptions.Start;
            remove.Margin = new Thickness(0, -10, -12, -10);
            row.Add(remove, 1);
        }
        return row;
    }

    private async Task Delete(FeedComment comment)
    {
        if (deleting || item is not { } owner || delete is null || Window?.Page is not { } page) return;
        if (!await page.DisplayAlertAsync("Delete reply?", "It will be removed for everyone in your circle.", "Delete", "Cancel")) return;
        deleting = true;
        try { await delete(owner, comment); }
        finally { deleting = false; }
    }
}

/// <summary>
/// Circle emoji reactions on a shared visit: one chip per emoji with its count, the names of everyone who reacted,
/// and a picker for friends' visits. Tapping your current emoji clears it; tapping another swaps to it.
/// </summary>
public sealed class ReactionBar : VerticalStackLayout
{
    private readonly Func<string?>? me;
    private readonly Func<FeedItem, string, Task>? react;
    private readonly FlexLayout chips = new() { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center };
    private readonly Label names = Ui.Text(null, TextRole.BodySmall, Palette.OnSurfaceVariant);
    private FeedItem? item;
    private bool sending;

    public ReactionBar(Func<string?>? me, Func<FeedItem, string, Task>? react)
    {
        this.me = me;
        this.react = react;
        Spacing = 4;
        Children.Add(chips);
        Children.Add(names);
    }

    public void Show(FeedItem value)
    {
        item = value;
        var identity = me?.Invoke();
        var groups = ReactionPresentation.Group(value.Reactions, identity);
        var canReact = react is not null && identity is not null && value.IdentityId != identity;
        chips.Children.Clear();
        foreach (var group in groups) chips.Children.Add(Chip(group, canReact));
        if (canReact)
        {
            var add = Ui.Button(groups.Count == 0 ? "React" : "", ButtonKind.Text, Icons.Add, async (_, _) => await Pick());
            add.MinimumHeightRequest = 36;
            add.HeightRequest = 36;
            add.Padding = new Thickness(10, 0);
            SemanticProperties.SetDescription(add, $"React to {value.DisplayName}'s visit");
            chips.Children.Add(add);
        }
        names.Text = groups.Count == 0 ? null
            : string.Join(" · ", groups.Select(g => $"{g.Emoji} {string.Join(", ", g.Names)}"));
        names.IsVisible = groups.Count > 0;
        AutomationProperties.SetIsInAccessibleTree(names, false);
        IsVisible = groups.Count > 0 || canReact;
    }

    private View Chip(ReactionGroup group, bool canReact)
    {
        var text = $"{group.Emoji} {group.Count}";
        var description = group.Mine ? $"{group.AccessibilityText}. Your reaction" : group.AccessibilityText;
        if (!canReact)
        {
            var pill = new Border
            {
                Padding = new Thickness(10, 4),
                Margin = new Thickness(0, 0, 6, 6),
                StrokeShape = new RoundRectangle { CornerRadius = Themes.Radius(16) },
                Stroke = Palette.OutlineVariant,
                BackgroundColor = Colors.Transparent,
                Content = Ui.Text(text, TextRole.LabelLarge)
            };
            AutomationProperties.SetIsInAccessibleTree(pill, true);
            AutomationProperties.SetExcludedWithChildren(pill, true);
            SemanticProperties.SetDescription(pill, description);
            return pill;
        }
        var chip = Ui.Chip(text, group.Mine, async (_, _) => await Send(group.Kind));
        chip.ImageSource = null;
        chip.HeightRequest = chip.MinimumHeightRequest = 36;
        chip.Padding = new Thickness(12, 0);
        chip.Margin = new Thickness(0, 0, 6, 6);
        SemanticProperties.SetDescription(chip, description);
        SemanticProperties.SetHint(chip, group.Mine ? "Removes your reaction" : $"Reacts with {group.Label}");
        return chip;
    }

    private async Task Pick()
    {
        if (item is null || Window?.Page is not { } page) return;
        var mine = ReactionPresentation.Mine(item.Reactions, me?.Invoke());
        var options = ReactionPresentation.Kinds
            .Select(kind => (kind, text: $"{ReactionPresentation.Emoji(kind)} {ReactionPresentation.Label(kind)}{(kind == mine ? " ✓" : "")}"))
            .ToList();
        var choice = await page.DisplayActionSheetAsync($"React to {item.DisplayName}'s visit", "Cancel", null,
            options.Select(o => o.text).ToArray());
        if (options.FirstOrDefault(o => o.text == choice).kind is { } kind) await Send(kind);
    }

    private async Task Send(string kind)
    {
        if (sending || item is null || react is null) return;
        sending = true;
        try { await react(item, kind); }
        finally { sending = false; }
    }
}

/// <summary>A 2:3 poster with title and year; one accessible element per film.</summary>
public sealed class PosterCard : PressableView
{
    private readonly Artwork poster = new(16, 40) { AspectRatio = 1.5 };
    private readonly Label title = Ui.Text(null, TextRole.TitleSmall).Lines(2);
    private readonly Label year = Ui.Text(null, TextRole.BodySmall, Palette.OnSurfaceVariant);
    private readonly Label crew = Ui.Text(null, TextRole.BodySmall, Palette.Gold);
    public event EventHandler? MovieChanged;

    public PosterCard() : base(16)
    {
        crew.IsVisible = false;
        Body = new VerticalStackLayout { Spacing = 8, Padding = new Thickness(0, 0, 0, 12), Children = { poster, title, year, crew } };
        Hint = "Opens movie details";
    }

    protected override void OnBindingContextChanged()
    {
        base.OnBindingContextChanged();
        SetCrewViewings(null);
        if (BindingContext is Movie movie)
        {
            ActionAutomationId = $"OpenMovie{movie.Id}";
            poster.Url = movie.PosterUrl("w342");
            title.Text = movie.Title;
            year.Text = movie.Year();
            year.IsVisible = year.Text.Length > 0;
            Description = string.IsNullOrEmpty(year.Text) ? movie.Title : $"{movie.Title}, {year.Text}";
        }
        else
        {
            ActionAutomationId = null;
            poster.Url = title.Text = year.Text = null;
            year.IsVisible = false;
            Description = null;
        }
        MovieChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetCrewViewings(CrewViewingStatus? status)
    {
        SetNote(status?.Text, status?.AccessibilityText, status?.Viewers is not { Count: > 0 });
    }

    /// <summary>A short gold line under the year, such as crew viewings or Circle Matches ratings.</summary>
    public void SetNote(string? text, string? accessibilityText, bool muted = false)
    {
        crew.Text = text;
        crew.IsVisible = text is not null;
        crew.TextColor = muted ? Palette.OnSurfaceVariant : Palette.Gold;
        if (BindingContext is not Movie movie) return;
        Description = $"{movie.Title}, {movie.Year()}" + (text is null ? "" : $". {accessibilityText ?? text}");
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
    private readonly Label audience = Ui.Secondary(null, TextRole.BodySmall);
    private readonly Label favorite = Icons.Glyph(Icons.Favorite, Palette.Gold, 14, filled: true);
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
            Children = { title, new HorizontalStackLayout { Spacing = 10, Children = { reaction, stars } }, meta, audience, flags }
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
        var destinations = state.Destinations(entry);
        var shared = destinations.Count > 0;
        audience.Text = shared ? $"Shared with {DiaryMath.JoinNames(destinations.Select(state.CircleLabel))}" : "Private";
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
            Formats.Date(viewing.SeenDate), viewing.Location, audience.Text, statusText
        };
        Description = string.Join(". ", parts.Where(p => !string.IsNullOrWhiteSpace(p))
            .Concat(favorite.IsVisible ? ["Favorite"] : []));
        SemanticProperties.SetDescription(more, $"More actions for {title.Text}");
    }

    private static Label Dot() => Ui.Text("·", TextRole.BodySmall, Palette.OnSurfaceVariant);
}
