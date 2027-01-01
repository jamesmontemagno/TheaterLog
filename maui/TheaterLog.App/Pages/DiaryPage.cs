using TheaterLog.App.Design;
using TheaterLog.App.Services;
using TheaterLog.Client;

namespace TheaterLog.App.Pages;

public sealed class DiaryDisplayGroup(string heading, IReadOnlyList<DiaryEntry> entries) : List<DiaryEntry>(entries)
{
    public string Heading { get; } = heading;
}

/// <summary>Every cinema visit, sorted by date, rating or Favorites, with visit and film counts.</summary>
public sealed class DiaryPage : DestinationPage
{
    private readonly CollectionView list;
    private readonly Label visits = Count();
    private readonly Label films = Count();
    private readonly View attention;
    private readonly PressableView favoritesLink;
    private readonly Label favoritesText = Ui.Text(null, TextRole.LabelLarge);
    private readonly PressableView wrappedLink;
    private readonly View wrapped;
    private readonly ImageButton wrappedDismiss;
    private readonly Label wrappedText = Ui.Text(null, TextRole.LabelLarge);
    private readonly Label wrappedDetail = Ui.Secondary(null, TextRole.BodySmall);
    private readonly Label attentionText = Ui.Text(null, TextRole.LabelLarge, Palette.OnGoldContainer);
    private IReadOnlyList<DiaryEntry>? shownDiary;
    private IReadOnlyDictionary<int, Movie>? shownMovies;
    private IReadOnlyList<int>? shownFavorites;
    private string? shownGroups;
    private readonly ImageButton sortButton;
    private DiarySort sort = DiarySort.NewestSeen;
    private string? sortIdentity;
    private DiarySort? shownSort;

    public DiaryPage(SessionHost host) : base(host, "My Log")
    {
        var attentionRow = new Grid
        {
            ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)],
            ColumnSpacing = 12,
            Padding = new Thickness(16, 12),
            BackgroundColor = Palette.GoldContainer
        };
        attentionRow.Add(Icons.Glyph(Icons.Warning, Palette.OnGoldContainer, 20), 0);
        attentionRow.Add(attentionText, 1);
        attentionRow.Add(Icons.Glyph(Icons.ChevronRight, Palette.OnGoldContainer), 2);
        attention = Ui.Card(Ui.Pressable(attentionRow, "", async (_, _) => await Nav.Go(Routes.Conflicts)), new Thickness(0), Palette.GoldContainer, 16);

        var favoritesRow = new Grid
        {
            ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)],
            ColumnSpacing = 12,
            Padding = new Thickness(16, 12)
        };
        favoritesRow.Add(Icons.Glyph(Icons.Favorite, Palette.Gold, 20, filled: true), 0);
        favoritesRow.Add(new VerticalStackLayout
        {
            Spacing = 2,
            Children = { favoritesText, Ui.Secondary("Every movie you've favorited, logged or not", TextRole.BodySmall) }
        }, 1);
        favoritesRow.Add(Icons.Glyph(Icons.ChevronRight, Palette.OnSurfaceVariant), 2);
        favoritesLink = (PressableView)Ui.Pressable(favoritesRow, "Favorites", async (_, _) => await Nav.Go(Routes.Favorites), hint: "Opens your Favorites");
        favoritesLink.AutomationId = "OpenFavorites";
        var favorites = Ui.Card(favoritesLink, new Thickness(0), radius: 16);

        var wrappedRow = new Grid
        {
            ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)],
            ColumnSpacing = 12,
            Padding = new Thickness(16, 12)
        };
        wrappedRow.Add(Icons.Glyph(Icons.Slideshow, Palette.Gold, 20), 0);
        wrappedRow.Add(new VerticalStackLayout { Spacing = 2, Children = { wrappedText, wrappedDetail } }, 1);
        wrappedLink = Ui.Pressable(wrappedRow, "", async (_, _) => await Nav.OpenWrapped(WrappedKind.Diary), hint: "Opens your year in review");
        wrappedLink.ActionAutomationId = "OpenDiaryWrapped";
        wrappedDismiss = Ui.IconButton(Icons.Close, "Dismiss Wrapped banner", (_, _) => DismissWrappedBanner());
        wrappedDismiss.AutomationId = "DismissDiaryWrapped";
        var wrappedContent = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)] };
        wrappedContent.Add(wrappedLink);
        wrappedContent.Add(wrappedDismiss, 1);
        wrapped = Ui.Card(wrappedContent, new Thickness(0), radius: 16);

        var stats = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star)], ColumnSpacing = 12 };
        stats.Add(Stat(visits, "cinema visits"), 0);
        stats.Add(Stat(films, "unique films"), 1);

        list = new CollectionView
        {
            IsGrouped = true,
            SelectionMode = SelectionMode.None,
            Header = new VerticalStackLayout { Padding = new Thickness(Theme.PagePadding, 8, Theme.PagePadding, 8), Spacing = 16, Children = { stats, wrapped, favorites, attention } },
            GroupHeaderTemplate = new DataTemplate(() => new SectionHeader()),
            ItemTemplate = new DataTemplate(() => new DiaryRow(() => Host.State, Edit, entry => _ = Menu(entry),
                () => sort is DiarySort.HighestRating or DiarySort.LowestRating)),
            Footer = new BoxView { HeightRequest = 88, Color = Colors.Transparent },
            EmptyView = Ui.EmptyState(Icons.Ticket, "Your opening night awaits",
                "Find a film in Discover, then log your first cinema visit. Repeat visits get their own ticket.")
        };
        var export = Ui.IconButton(Icons.Share, "Export log", async (_, _) => await Run(() => DeviceServices.ShareExportAsync(Session.Export())));
        export.AutomationId = "ExportDiary";
        var yearReview = Ui.IconButton(Icons.Slideshow, "Year in review", async (_, _) => await Nav.OpenWrapped(WrappedKind.Diary));
        yearReview.AutomationId = "DiaryYearInReview";
        sortButton = Ui.IconButton(Icons.Swap, "Sort log", async (_, _) => await Run(ChooseSort));
        sortButton.AutomationId = "SortDiary";
        var logMovie = Ui.Button("Log Movie", ButtonKind.Filled, Icons.Add, async (_, _) => await Nav.OpenLog());
        logMovie.AutomationId = "LogMovie";
        logMovie.HorizontalOptions = LayoutOptions.End;
        logMovie.VerticalOptions = LayoutOptions.End;
        logMovie.Margin = new Thickness(0, 0, 20, 20);
        var body = new Grid
        {
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Star)]
        };
        body.Add(Header("My Log", sortButton, export, yearReview), 0, 0);
        body.Add(Row(list), 0, 1);
        body.Add(logMovie, 0, 1);
        Body = body;
    }

    protected override void Render(SessionState state)
    {
        if (sortIdentity != state.IdentityId)
        {
            sortIdentity = state.IdentityId;
            var saved = state.IsDemo ? null : Preferences.Default.Get($"theaterlog.diarySort.{sortIdentity}", "");
            sort = Enum.TryParse<DiarySort>(saved, out var value) && Enum.IsDefined(value) ? value : DiarySort.NewestSeen;
        }
        var sortDescription = $"Sort log: {DiaryPresentation.SortTitle(sort)}";
        SemanticProperties.SetDescription(sortButton, sortDescription);
        ToolTipProperties.SetText(sortButton, sortDescription);
        var counts = DiaryPresentation.Counts(state.Diary.Select(e => e.Value));
        visits.Text = counts.Visits.ToString(System.Globalization.CultureInfo.CurrentCulture);
        films.Text = counts.Films.ToString(System.Globalization.CultureInfo.CurrentCulture);
        favoritesText.Text = $"Favorites · {Formats.Plural(state.Favorites.Count, "film", "films")}";
        favoritesLink.Description = favoritesText.Text;
        var now = DateTime.Now;
        var year = WrappedPresentation.DefaultYear(now);
        var hasWrappedEntries = state.Diary.Any(e => !e.Value.Deleted &&
            TimeZoneInfo.ConvertTime(e.Value.SeenDate, TimeZoneInfo.Local).Year >= WrappedPresentation.ArchiveStartYear);
        wrapped.IsVisible = hasWrappedEntries && !Preferences.Default.Get(WrappedDismissalKey(state.IdentityId, year), false);
        wrappedText.Text = $"Year in review · {year} Wrapped";
        wrappedDetail.Text = WrappedPresentation.InSeason(now) ? "Your year in film is ready to play" : "Your year in film so far";
        wrappedLink.Description = $"{wrappedText.Text}. {wrappedDetail.Text}";
        SemanticProperties.SetDescription(wrappedDismiss, $"Dismiss {year} Wrapped banner");
        attention.IsVisible = state.AttentionCount > 0;
        attentionText.Text = state.AttentionCount == 1 ? "1 change needs your decision" : $"{state.AttentionCount} changes need your decision";
        if (attention is Border { Content: PressableView pressable }) pressable.Description = attentionText.Text;
        var groups = string.Join('|', state.Groups.Select(g => $"{g.MembershipId}:{state.CircleLabel(g)}"));
        if (shownDiary?.SequenceEqual(state.Diary) == true && shownMovies is not null &&
            state.Diary.All(e => shownMovies.GetValueOrDefault(e.Value.MovieId)?.Title == state.Movies.GetValueOrDefault(e.Value.MovieId)?.Title &&
                shownMovies.GetValueOrDefault(e.Value.MovieId)?.PosterPath == state.Movies.GetValueOrDefault(e.Value.MovieId)?.PosterPath) &&
            shownGroups == groups && shownSort == sort && shownFavorites?.SequenceEqual(state.Favorites) == true) return;
        shownDiary = state.Diary;
        shownMovies = state.Movies;
        shownFavorites = state.Favorites.ToList();
        shownGroups = groups;
        shownSort = sort;
        if (sort is DiarySort.NewestSeen or DiarySort.OldestSeen or DiarySort.Favorites)
        {
            list.ItemsSource = DiaryPresentation.Years(state.Diary, TimeZoneInfo.Local, sort, state.Favorites.ToHashSet())
                .Select(y => new DiaryDisplayGroup(
                    $"{y.Year} · {Formats.Plural(y.Counts.Visits, "visit", "visits")} · {Formats.Plural(y.Counts.Films, "film", "films")}", y.Entries)).ToList();
        }
        else
        {
            var entries = DiaryPresentation.Sort(state.Diary, sort);
            list.ItemsSource = entries.Count == 0 ? new List<DiaryDisplayGroup>() :
                [new DiaryDisplayGroup($"{DiaryPresentation.SortTitle(sort)} · unrated last", entries)];
        }
    }

    private void DismissWrappedBanner()
    {
        var year = WrappedPresentation.DefaultYear(DateTime.Now);
        Preferences.Default.Set(WrappedDismissalKey(State.IdentityId, year), true);
        wrapped.IsVisible = false;
    }

    private static string WrappedDismissalKey(string? identity, int year) =>
        $"theaterlog.wrapped.dismissed.diary.{identity ?? "anonymous"}.{year}";

    private async Task ChooseSort()
    {
        var options = Enum.GetValues<DiarySort>();
        var choice = await DisplayActionSheetAsync($"Sort log · {DiaryPresentation.SortTitle(sort)}", "Cancel", null,
            options.Select(DiaryPresentation.SortTitle).ToArray());
        var selected = Array.FindIndex(options, value => DiaryPresentation.SortTitle(value) == choice);
        if (selected < 0) return;
        var next = options[selected];
        if (!State.IsDemo && State.IdentityId is { } identity)
            Preferences.Default.Set($"theaterlog.diarySort.{identity}", next.ToString());
        sort = next;
        Render(State);
    }

    private void Edit(DiaryEntry entry) => _ = Nav.OpenEditor(State.MovieOrPlaceholder(entry.Value.MovieId), entry.Id);

    private async Task Menu(DiaryEntry entry)
    {
        var movie = State.MovieOrPlaceholder(entry.Value.MovieId);
        var destinations = State.Destinations(entry);
        var removal = destinations.Count == 0 ? "your log" : $"your log and {DiaryMath.JoinNames(destinations.Select(State.CircleLabel))}";
        const string edit = "Edit visit", open = "Open movie", remove = "Delete visit";
        var choice = await DisplayActionSheetAsync(movie.Title, "Cancel", State.CanEdit ? remove : null,
            State.CanEdit ? [edit, open] : [open]);
        switch (choice)
        {
            case edit:
                Edit(entry);
                break;
            case open:
                await Nav.OpenMovie(movie);
                break;
            case remove when await Confirm("Delete this cinema visit?",
                $"It will be removed from {removal} after syncing. Deletion cannot be undone.", "Delete visit"):
                if (await Run(async () =>
                    {
                        await Session.DeleteViewingAsync(entry.Id);
                        await Session.DeleteEditorDraftAsync(entry.Id);
                    })) Toast("Visit deleted");
                break;
        }
    }

    private static Label Count()
    {
        var label = Ui.Text("0", TextRole.Display, Palette.Gold);
        label.FontFamily = Fonts.Medium;
        return label;
    }

    private static View Stat(Label value, string caption)
    {
        var label = Ui.Secondary(caption, TextRole.LabelLarge);
        var card = Ui.Card(new VerticalStackLayout { Spacing = 2, Children = { value, label } }, new Thickness(16, 14));
        // The card is the single accessible element; its labels are announced through its description.
        AutomationProperties.SetExcludedWithChildren(value, true);
        AutomationProperties.SetExcludedWithChildren(label, true);
        AutomationProperties.SetIsInAccessibleTree(card, true);
        SemanticProperties.SetDescription(card, $"{value.Text} {caption}");
        value.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Label.Text)) SemanticProperties.SetDescription(card, $"{value.Text} {caption}");
        };
        return card;
    }

    private static View Row(View view)
    {
        Grid.SetRow(view, 1);
        return view;
    }

    private sealed class SectionHeader : ContentView
    {
        private readonly Label label = Ui.Text(null, TextRole.TitleSmall, Palette.OnSurfaceVariant);

        public SectionHeader()
        {
            SemanticProperties.SetHeadingLevel(label, SemanticHeadingLevel.Level2);
            Padding = new Thickness(Theme.PagePadding, 20, Theme.PagePadding, 6);
            Content = label;
        }

        protected override void OnBindingContextChanged()
        {
            base.OnBindingContextChanged();
            if (BindingContext is not DiaryDisplayGroup group) return;
            label.Text = group.Heading;
        }
    }
}
