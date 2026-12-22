using System.Globalization;
using Microsoft.Maui.Controls.Shapes;
using TheaterLog.App.Design;
using TheaterLog.App.Services;
using TheaterLog.Client;

namespace TheaterLog.App.Pages;

/// <summary>
/// Full-screen dialog for logging or editing one cinema visit. Unsaved work is kept as a durable draft so process
/// death, backgrounding or an accidental Back never loses it.
/// </summary>
public sealed class EditorPage : AppPage, IQueryAttributable
{
    private readonly Artwork poster = Artwork.Poster(null, 64, 10);
    private readonly Label movieTitle = Ui.Text(null, TextRole.TitleMedium).Lines(2);
    private readonly Label subtitle = Ui.Secondary(null, TextRole.BodyMedium);
    private readonly Grid reactions = new() { ColumnSpacing = 8 };
    private readonly HorizontalStackLayout stars = new() { Spacing = 0 };
    private readonly Label ratingText = Ui.Secondary(null, TextRole.LabelLarge);
    private readonly Button clearRating;
    private readonly DatePicker date = new() { Format = "D", MaximumDate = DateTime.Today };
    private readonly SegmentedControl place = new("At home", "At cinema");
    private readonly Entry venue = new() { Placeholder = "Cinema or venue", MaxLength = ClientSession.MaxLocationLength, AutomationId = "VisitLocation" };
    private readonly Field venueField;
    private readonly HorizontalStackLayout venues = new() { Spacing = 8 };
    private readonly ScrollView venueScroll;
    private readonly Entry homeDetail = new()
    {
        Placeholder = "TV, disc or streaming service",
        MaxLength = DiaryMath.MaxHomeDetailLength,
        AutomationId = "VisitHomeDetail"
    };
    private readonly Field homeDetailField;
    private readonly HorizontalStackLayout homeSuggestions = new() { Spacing = 8 };
    private readonly ScrollView homeSuggestionScroll;
    private readonly Editor review = new()
    {
        Placeholder = "A few words to remember it…",
        AutoSize = EditorAutoSizeOption.TextChanges,
        MinimumHeightRequest = 120,
        MaxLength = ClientSession.MaxReviewLength,
        AutomationId = "VisitReview"
    };
    private readonly Field reviewField;
    private readonly CirclePicker circles = new() { AutomationId = "ShareCircles" };
    private readonly ContentView shareRow = new() { AutomationId = "ShareRow" };
    private readonly Label audienceNotice = Ui.Text("Your circles changed. Review who this is shared with before saving.",
        TextRole.BodySmall, Palette.Error);
    private string? identityId;
    private IReadOnlyList<VisitAudience> shown = [];
    private bool reviewAudience;
    private readonly Button delete;
    private readonly ToolbarItem save;
    private Movie movie = MoviePresentation.Placeholder(0);
    private DiaryEntry? existing;
    private IReadOnlyDictionary<string, string?>? copyBaseVersions;
    private string draftKey = "";
    private string? reaction;
    private int rating;
    private string initial = "";
    private bool loaded;
    private bool allowClose;
    private bool applying;
    private bool detached;
    private CancellationTokenSource? draftTimer;

    public EditorPage(SessionHost host) : base(host, "Log a movie viewing")
    {
        Shell.SetTabBarIsVisible(this, false);
        Root.SafeAreaEdges = new SafeAreaEdges(SafeAreaRegions.Container, SafeAreaRegions.Container, SafeAreaRegions.Container,
            SafeAreaRegions.Container | SafeAreaRegions.SoftInput);
        Shell.SetBackButtonBehavior(this, new BackButtonBehavior
        {
            IconOverride = Icons.Source(Icons.Close, Palette.OnSurface),
            Command = new Command(async () => { if (await ConfirmDiscardAsync()) await Close(); })
        });
        save = new ToolbarItem { Text = "Save", IconImageSource = Icons.Source(Icons.Check, Palette.Gold), AutomationId = "SaveVisit" };
        save.Clicked += async (_, _) => await Save();
        ToolbarItems.Add(save);

        clearRating = Ui.Button("Clear", ButtonKind.Text, clicked: (_, _) => SetRating(0));
        venueField = new Field("Cinema or venue", venue);
        homeDetailField = new Field("How did you watch?", homeDetail);
        reviewField = new Field("Review", review);
        venueScroll = new ScrollView { Orientation = ScrollOrientation.Horizontal, HorizontalScrollBarVisibility = ScrollBarVisibility.Never, Content = venues };
        homeSuggestionScroll = new ScrollView { Orientation = ScrollOrientation.Horizontal, HorizontalScrollBarVisibility = ScrollBarVisibility.Never, Content = homeSuggestions };
        delete = Ui.Button("Delete visit", ButtonKind.DestructiveText, Icons.Delete, async (_, _) => await Delete());
        delete.HorizontalOptions = LayoutOptions.Start;

        for (var i = 0; i < DiaryMath.Reactions.Count; i++) reactions.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        for (var star = 1; star <= 5; star++)
        {
            var value = star;
            var button = Ui.IconButton(Icons.Star, $"{value} stars", (_, _) => SetRating(rating == value * 2 ? value * 2 - 1 : value * 2));
            SemanticProperties.SetHint(button, "Tap again for a half star");
            stars.Add(button);
        }
        place.SelectionChanged += (_, _) => { UpdatePlace(); Changed(); };
        date.DateSelected += (_, _) => Changed();
        venue.TextChanged += (_, _) => Changed();
        homeDetail.TextChanged += (_, _) => { RenderHomeSuggestions(); Changed(); };
        review.TextChanged += (_, _) =>
        {
            var length = review.Text?.Length ?? 0;
            reviewField.Support = length > ClientSession.MaxReviewLength - 400 ? $"{length} / {ClientSession.MaxReviewLength}" : null;
            Changed();
        };
        circles.Changed += (_, _) => Changed();
        audienceNotice.IsVisible = false;
        RenderHomeSuggestions();

        var heading = new Grid { ColumnDefinitions = [new(64), new(GridLength.Star)], ColumnSpacing = 16 };
        heading.Add(poster, 0);
        heading.Add(new VerticalStackLayout { Spacing = 4, VerticalOptions = LayoutOptions.Center, Children = { movieTitle, subtitle } }, 1);

        var ratingRow = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 8 };
        ratingRow.Add(stars, 0);
        ratingText.VerticalOptions = LayoutOptions.Center;
        ratingRow.Add(ratingText, 1);
        ratingRow.Add(clearRating, 2);

        Body = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(Theme.PagePadding, 12, Theme.PagePadding, 40),
                Spacing = 28,
                Children =
                {
                    heading,
                    Group("How did it feel?", reactions),
                    Group("The details · optional",
                        new VerticalStackLayout
                        {
                            Spacing = 4,
                            Children =
                            {
                                Ui.Text("Star rating", TextRole.LabelLarge, Palette.OnSurfaceVariant),
                                ratingRow,
                                Ui.Secondary("Tap the same star again for a half star", TextRole.BodySmall)
                            }
                        },
                        new Field("Seen on", date),
                        new VerticalStackLayout { Spacing = 8, Children = { Ui.Text("Watched at", TextRole.LabelLarge, Palette.OnSurfaceVariant), place } },
                        new VerticalStackLayout { Spacing = 10, Children = { venueField, venueScroll, homeDetailField, homeSuggestionScroll } },
                        reviewField),
                    new VerticalStackLayout
                    {
                        Spacing = 10,
                        Children =
                        {
                            Ui.Overline("Share with circles"),
                            audienceNotice.WithMargin(new Thickness(16, 0)),
                            Ui.Card(shareRow, new Thickness(0, 4)),
                            Ui.Secondary("Turn off every circle to keep it private. Shared visits include your reaction, rating, review, date, and location. Your diary is saved on this device first; sharing happens when sync succeeds.", TextRole.BodySmall)
                                .WithMargin(new Thickness(16, 0))
                        }
                    },
                    delete
                }
            }
        };
        App.Backgrounded += OnBackgrounded;
    }

    /// <summary>True when Back can leave without asking.</summary>
    public bool CanLeave => allowClose || !loaded || Snapshot() == initial;

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (loaded || !query.TryGetValue("movie", out var value) || value is not Movie selected) return;
        movie = Host.State.Movies.TryGetValue(selected.Id, out var cached) ? cached : selected;
        var viewingId = query.TryGetValue("viewingId", out var id) ? id as string : null;
        existing = Host.State.LogFor(viewingId);
        copyBaseVersions = existing?.Copies.ToDictionary(c => c.Id, c => string.IsNullOrEmpty(c.Value.Version) ? null : c.Value.Version);
        identityId = State.IdentityId;
        shown = Audiences(State);
        draftKey = viewingId ?? $"new-{movie.Id}";
        _ = Load(viewingId);
    }

    public async Task<bool> ConfirmDiscardAsync()
    {
        if (CanLeave) return true;
        var discard = await DisplayAlertAsync("Discard this visit?", "Your unsaved changes will be lost.", "Discard", "Keep editing");
        if (!discard) return false;
        draftTimer?.Cancel();
        allowClose = true;
        try { await Session.DeleteEditorDraftAsync(draftKey); }
        catch (Exception) { /* A leftover draft is offered again next time, which is harmless. */ }
        return true;
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        if (Navigation.NavigationStack.Contains(this)) return;
        Detach();
    }

    internal Task FlushAndDetachAsync()
    {
        Detach();
        return PersistDraft(flush: true);
    }

    private void Detach()
    {
        detached = true;
        App.Backgrounded -= OnBackgrounded;
        draftTimer?.Cancel();
    }

    protected override void Render(SessionState state)
    {
        save.IsEnabled = loaded && state.CanEdit && identityId == state.IdentityId;
        delete.IsVisible = existing is not null && save.IsEnabled;
        if (loaded && identityId == state.IdentityId)
        {
            var updated = Audiences(state);
            if (!updated.SequenceEqual(shown))
            {
                // A circle whose roster or membership changed must be chosen again before anything is shared with it.
                foreach (var id in circles.Selected)
                {
                    if (updated.FirstOrDefault(a => a.GroupId == id) == shown.FirstOrDefault(a => a.GroupId == id)) continue;
                    circles.Deselect(id);
                    reviewAudience = true;
                }
                shown = updated;
            }
            RenderCircles(state);
            audienceNotice.IsVisible = reviewAudience;
        }
        if (venues.Count == 0) RenderVenues(state);
    }

    private async Task Load(string? viewingId)
    {
        applying = true;
        try
        {
            Title = existing is null ? "Log a movie viewing" : "Edit movie viewing";
            movieTitle.Text = movie.Title;
            subtitle.Text = existing is null ? "Another night. A new memory." : "Make this memory yours.";
            poster.Url = movie.PosterUrl("w342");
            if (viewingId is not null && existing is null)
            {
                allowClose = true;
                await DisplayAlertAsync("TheaterLog", "This visit is no longer in your diary.", "OK");
                await Close();
                return;
            }
            var value = existing?.Value;
            var atHome = DiaryMath.IsHome(value?.Location);
            var location = value?.Location?.Trim();
            Apply(value?.Reaction, value?.RatingHalfStars ?? 0, value?.SeenDate ?? DateTimeOffset.Now, atHome,
                atHome || location == DiaryMath.CinemaLocation ? null : location, DiaryMath.HomeDetailFor(location), value?.Review,
                State.DefaultAudiences(existing).Select(a => a.GroupId!));
            initial = Snapshot();
            var draft = await Session.EditorDraftAsync(draftKey);
            if (draft is not null && draft.MovieId == movie.Id)
            {
                copyBaseVersions = draft.CopyBaseVersions ?? copyBaseVersions;
                var picked = draft.Audiences ?? [];
                reviewAudience = draft.Share && (draft.Audiences is null || picked.Any(a => !shown.Contains(a)));
                Apply(draft.Reaction, draft.RatingHalfStars ?? 0, draft.SeenDate, draft.AtHome, draft.Venue, draft.HomeDetail,
                    draft.Review, picked.Where(shown.Contains).Select(a => a.GroupId!));
                if (Snapshot() != initial) Toast("Restored your unsaved changes");
            }
        }
        catch (Exception error)
        {
            await ShowError(error);
        }
        finally
        {
            applying = false;
            loaded = true;
            Refresh();
        }
    }

    private void Apply(string? reactionValue, int ratingValue, DateTimeOffset seen, bool atHome, string? venueValue,
        string? homeDetailValue, string? reviewValue, IEnumerable<string> circleIds)
    {
        reaction = reactionValue;
        RenderReactions();
        SetRating(ratingValue);
        date.Date = seen.ToLocalTime().Date;
        place.SelectedIndex = atHome ? 0 : 1;
        venue.Text = venueValue ?? "";
        homeDetail.Text = homeDetailValue ?? "";
        review.Text = reviewValue ?? "";
        RenderCircles(State);
        circles.Select(circleIds);
        UpdatePlace();
    }

    private string Snapshot() => string.Join('\u001F', reaction, rating, PickedDate().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        place.SelectedIndex, venue.Text?.Trim(), Trimmed(homeDetail.Text), review.Text?.Trim(),
        string.Join(',', circles.Selected.Order(StringComparer.Ordinal)));

    private DateTime PickedDate() => date.Date is DateTime picked ? picked : DateTime.Today;

    private void Changed()
    {
        if (applying || !loaded || allowClose || detached) return;
        draftTimer?.Cancel();
        var cancel = draftTimer = new CancellationTokenSource();
        _ = Task.Delay(600, cancel.Token).ContinueWith(_ => MainThread.BeginInvokeOnMainThread(() => _ = PersistDraft()),
            cancel.Token, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
    }

    private void OnBackgrounded()
    {
        draftTimer?.Cancel();
        _ = PersistDraft();
    }

    private async Task PersistDraft(bool flush = false)
    {
        if ((!flush && detached) || !loaded || allowClose || draftKey.Length == 0 || identityId != State.IdentityId) return;
        try
        {
            if (Snapshot() == initial) await Session.DeleteEditorDraftAsync(draftKey);
            else await Session.SaveEditorDraftAsync(draftKey, new EditorDraft(existing?.Id, movie.Id, SeenDate(), rating == 0 ? null : rating,
                reaction, Trimmed(review.Text), place.SelectedIndex == 0, Trimmed(venue.Text), circles.Selected.Count > 0, DateTimeOffset.Now,
                Audiences: Picked(), CopyBaseVersions: copyBaseVersions, HomeDetail: Trimmed(homeDetail.Text)));
        }
        catch (Exception)
        {
            // Draft persistence is best effort; the editor still holds the values.
        }
    }

    private DateTimeOffset SeenDate() =>
        DiaryPresentation.SeenDateFor(DateOnly.FromDateTime(PickedDate()), existing?.Value.SeenDate, TimeZoneInfo.Local);

    private async Task Save()
    {
        if (!loaded || !save.IsEnabled || identityId is null) return;
        var picked = Picked();
        if (reviewAudience)
        {
            var action = picked.Count > 0 ? $"Share with {DiaryMath.JoinNames(picked.Select(a => a.Name!))}" : "Save privately";
            if (!await Confirm("Review sharing", $"{action}? Your circles changed since this visit was started.", "Save")
                || !picked.SequenceEqual(Picked())) return;
        }
        draftTimer?.Cancel();
        var input = new ViewingInput(existing?.Id, movie, SeenDate(), rating == 0 ? null : rating, reaction, Trimmed(review.Text),
            DiaryMath.NormalizeVenue(place.SelectedIndex == 0, venue.Text, homeDetail.Text), picked.Count > 0, Audiences: picked,
            CopyBaseVersions: copyBaseVersions);
        var saved = await Run(() => Session.SaveViewingAsync(input, draftKey));
        if (!saved) return;
        allowClose = true;
        await Close("Saved on this device");
    }

    private async Task Delete()
    {
        if (existing is null) return;
        var destinations = State.Destinations(existing);
        var removal = destinations.Count == 0 ? "your diary" : $"your diary and {DiaryMath.JoinNames(destinations.Select(State.CircleLabel))}";
        if (!await Confirm("Delete this cinema visit?", $"It will be removed from {removal} after syncing. Deletion cannot be undone.", "Delete visit"))
            return;
        draftTimer?.Cancel();
        if (!await Run(async () =>
            {
                await Session.DeleteViewingAsync(existing.Id, copyBaseVersions);
                await Session.DeleteEditorDraftAsync(draftKey);
            }, delete)) return;
        allowClose = true;
        await Close("Visit deleted");
    }

    private async Task Close(string? message = null)
    {
        allowClose = true;
        await Nav.Back();
        if (message is not null && Shell.Current?.CurrentPage is AppPage page) page.Toast(message);
    }

    private void RenderReactions()
    {
        reactions.Clear();
        for (var i = 0; i < DiaryMath.Reactions.Count; i++)
        {
            var value = DiaryMath.Reactions[i];
            var selected = value == reaction;
            var tile = new Border
            {
                Padding = new Thickness(4, 12),
                BackgroundColor = selected ? Palette.GoldContainer : Palette.SurfaceLow,
                Stroke = selected ? Palette.Gold : Palette.Hairline,
                StrokeThickness = selected ? 2 : 1,
                StrokeShape = new RoundRectangle { CornerRadius = Themes.Radius(16) },
                Content = new VerticalStackLayout
                {
                    Spacing = 6,
                    Children =
                    {
                        new Label { Text = Formats.Reaction(value), FontSize = 30, HorizontalTextAlignment = TextAlignment.Center },
                        Ui.Text(DiaryMath.ReactionLabel(value), TextRole.LabelMedium, selected ? Palette.OnGoldContainer : Palette.OnSurfaceVariant).Centered()
                    }
                }
            };
            var button = new PressableView(16)
            {
                Body = tile,
                Description = selected ? $"{DiaryMath.ReactionLabel(value)}, selected" : DiaryMath.ReactionLabel(value),
                AutomationId = $"Reaction-{value}",
                ActionAutomationId = $"SelectReaction-{value}"
            };
            button.Clicked += (_, _) =>
            {
                reaction = reaction == value ? null : value;
                RenderReactions();
                Changed();
            };
            reactions.Add(button, i);
        }
    }

    private void SetRating(int value)
    {
        rating = Math.Clamp(value, 0, 10);
        for (var i = 0; i < stars.Count; i++)
        {
            var star = i + 1;
            var (glyph, filled) = rating >= star * 2 ? (Icons.Star, true) : rating == star * 2 - 1 ? (Icons.StarHalf, true) : (Icons.Star, false);
            var button = (ImageButton)stars[i];
            button.Source = Icons.Source(glyph, filled ? Palette.Gold : Palette.Outline, 30, filled);
            button.Padding = 9;
            SemanticProperties.SetDescription(button, rating is var r && (r == star * 2 || r == star * 2 - 1)
                ? $"{star} stars, current rating {DiaryMath.StarsText(rating)}" : $"Rate {star} {(star == 1 ? "star" : "stars")}");
        }
        ratingText.Text = DiaryMath.StarsText(rating == 0 ? null : rating);
        clearRating.IsVisible = rating > 0;
        Changed();
    }

    private void UpdatePlace()
    {
        var atHome = place.SelectedIndex == 0;
        venueField.IsVisible = !atHome;
        venueScroll.IsVisible = !atHome && venues.Count > 0;
        homeDetailField.IsVisible = atHome;
        homeSuggestionScroll.IsVisible = atHome;
    }

    private void RenderHomeSuggestions()
    {
        var current = homeDetail.Text?.Trim();
        homeSuggestions.Clear();
        foreach (var name in DiaryMath.HomeSuggestions)
        {
            var selected = string.Equals(current, name, StringComparison.OrdinalIgnoreCase);
            var chip = Ui.Chip(name, selected, (_, _) => homeDetail.Text = selected ? "" : name);
            chip.AutomationId = $"HomeSuggestion-{name}";
            homeSuggestions.Add(chip);
        }
    }

    private void RenderVenues(SessionState state)
    {
        venues.Clear();
        foreach (var name in state.RecentVenues())
            venues.Add(Ui.Chip(name, false, (_, _) => venue.Text = name, Icons.Theaters));
        UpdatePlace();
    }

    private IReadOnlyList<VisitAudience> Audiences(SessionState state) =>
        state.Groups.Select(g => state.AudienceFor(g, existing)).ToList();

    private List<VisitAudience> Picked() => shown.Where(a => circles.IsSelected(a.GroupId!)).ToList();

    private void RenderCircles(SessionState state)
    {
        if (shown.Count == 0)
        {
            if (shareRow.Content is not Grid { AutomationId: "PrivateVisit" })
                shareRow.Content = new Grid
                {
                    AutomationId = "PrivateVisit",
                    Children = { Ui.ListItem("Private · only in your diary", "Join or create a circle to share visits", Icons.Lock) }
                };
            return;
        }
        var destinations = state.Destinations(existing);
        circles.SetOptions(shown.Select(a => new CirclePicker.Option(a.GroupId!, a.Name!,
            destinations.Any(g => g.Id == a.GroupId) ? "Shared" : null)).ToList());
        if (shareRow.Content != circles) shareRow.Content = circles;
    }

    private static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static View Group(string title, params View[] children)
    {
        var stack = new VerticalStackLayout { Spacing = 16 };
        stack.Add(Ui.Overline(title));
        foreach (var child in children) stack.Add(child);
        return stack;
    }
}
