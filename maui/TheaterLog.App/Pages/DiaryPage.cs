using TheaterLog.App.Design;
using TheaterLog.App.Services;
using TheaterLog.Client;

namespace TheaterLog.App.Pages;

public sealed class DiaryYearGroup(DiaryYear year) : List<DiaryEntry>(year.Entries)
{
    public DiaryYear Year { get; } = year;
}

/// <summary>Every cinema visit, newest first, grouped by year with visit and film counts.</summary>
public sealed class DiaryPage : DestinationPage
{
    private readonly CollectionView list;
    private readonly Label visits = Count();
    private readonly Label films = Count();
    private readonly View attention;
    private readonly Label attentionText = Ui.Text(null, TextRole.LabelLarge, Palette.OnGoldContainer);
    private readonly SegmentedControl sorting = new("Date", "Rating", "Favorites") { AutomationId = "DiarySort" };
    private IReadOnlyList<DiaryEntry>? shownDiary;
    private IReadOnlyDictionary<int, Movie>? shownMovies;
    private IReadOnlyList<int>? shownFavorites;
    private Group? shownGroup;

    public DiaryPage(SessionHost host) : base(host, "Diary")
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

        var stats = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star)], ColumnSpacing = 12 };
        stats.Add(Stat(visits, "cinema visits"), 0);
        stats.Add(Stat(films, "unique films"), 1);
        sorting.SelectionChanged += (_, _) => RenderDiary(Host.State);

        list = new CollectionView
        {
            IsGrouped = true,
            SelectionMode = SelectionMode.None,
            Header = new VerticalStackLayout { Padding = new Thickness(Theme.PagePadding, 8, Theme.PagePadding, 8), Spacing = 16, Children = { stats, sorting, attention } },
            GroupHeaderTemplate = new DataTemplate(() => new YearHeader()),
            ItemTemplate = new DataTemplate(() => new DiaryRow(() => Host.State, Edit, entry => _ = Menu(entry))),
            Footer = new BoxView { HeightRequest = 24, Color = Colors.Transparent },
            EmptyView = Ui.EmptyState(Icons.Ticket, "Your opening night awaits",
                "Find a film in Discover, then log your first cinema visit. Repeat visits get their own ticket.")
        };
        var export = Ui.IconButton(Icons.Share, "Export diary", async (_, _) => await Run(() => DeviceServices.ShareExportAsync(Session.Export())));
        export.AutomationId = "ExportDiary";
        Body = new Grid
        {
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Star)],
            Children = { Header("Your diary", export), Row(list) }
        };
    }

    protected override void Render(SessionState state)
    {
        var counts = DiaryPresentation.Counts(state.Diary.Select(e => e.Value));
        visits.Text = counts.Visits.ToString(System.Globalization.CultureInfo.CurrentCulture);
        films.Text = counts.Films.ToString(System.Globalization.CultureInfo.CurrentCulture);
        attention.IsVisible = state.AttentionCount > 0;
        attentionText.Text = state.AttentionCount == 1 ? "1 change needs your decision" : $"{state.AttentionCount} changes need your decision";
        if (attention is Border { Content: PressableView pressable }) pressable.Description = attentionText.Text;
        if (ReferenceEquals(shownDiary, state.Diary) && ReferenceEquals(shownMovies, state.Movies) &&
            shownGroup == state.Group && shownFavorites?.SequenceEqual(state.Favorites) == true) return;
        shownDiary = state.Diary;
        shownMovies = state.Movies;
        shownFavorites = state.Favorites.ToList();
        shownGroup = state.Group;
        RenderDiary(state);
    }

    private void RenderDiary(SessionState state) =>
        list.ItemsSource = DiaryPresentation.Years(state.Diary, TimeZoneInfo.Local, state.Favorites.ToHashSet(),
            (DiarySort)sorting.SelectedIndex).Select(y => new DiaryYearGroup(y)).ToList();

    private void Edit(DiaryEntry entry) => _ = Nav.OpenEditor(State.MovieOrPlaceholder(entry.Value.MovieId), entry.Id);

    private async Task Menu(DiaryEntry entry)
    {
        var movie = State.MovieOrPlaceholder(entry.Value.MovieId);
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
                "It will be removed from your diary and your circle after syncing. Deletion cannot be undone.", "Delete visit"):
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

    private sealed class YearHeader : ContentView
    {
        private readonly Label label = Ui.Text(null, TextRole.TitleSmall, Palette.OnSurfaceVariant);

        public YearHeader()
        {
            SemanticProperties.SetHeadingLevel(label, SemanticHeadingLevel.Level2);
            Padding = new Thickness(Theme.PagePadding, 20, Theme.PagePadding, 6);
            Content = label;
        }

        protected override void OnBindingContextChanged()
        {
            base.OnBindingContextChanged();
            if (BindingContext is not DiaryYearGroup group) return;
            var counts = group.Year.Counts;
            label.Text = $"{group.Year.Year} · {Formats.Plural(counts.Visits, "visit", "visits")} · {Formats.Plural(counts.Films, "film", "films")}";
        }
    }
}
