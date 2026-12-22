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
    private readonly Editor review = new()
    {
        Placeholder = "A few words to remember it…",
        AutoSize = EditorAutoSizeOption.TextChanges,
        MinimumHeightRequest = 120,
        MaxLength = ClientSession.MaxReviewLength,
        AutomationId = "VisitReview"
    };
    private readonly Field reviewField;
    private readonly Switch share = new() { AutomationId = "ShareVisit" };
    private readonly ContentView shareRow = new();
    private VisitAudience? audience;
    private string? sharingText;
    private bool reviewAudience;
    private readonly Button delete;
    private readonly ToolbarItem save;
    private Movie movie = MoviePresentation.Placeholder(0);
    private DiaryEntry? existing;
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
        reviewField = new Field("Review", review);
        venueScroll = new ScrollView { Orientation = ScrollOrientation.Horizontal, HorizontalScrollBarVisibility = ScrollBarVisibility.Never, Content = venues };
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
        review.TextChanged += (_, _) =>
        {
            var length = review.Text?.Length ?? 0;
            reviewField.Support = length > ClientSession.MaxReviewLength - 400 ? $"{length} / {ClientSession.MaxReviewLength}" : null;
            Changed();
        };
        share.Toggled += (_, _) => Changed();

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
                        new VerticalStackLayout { Spacing = 10, Children = { venueField, venueScroll } },
                        reviewField),
                    new VerticalStackLayout
                    {
                        Spacing = 10,
                        Children =
                        {
                            Ui.Card(shareRow, new Thickness(16, 8)),
                            Ui.Secondary("Shared visits include your reaction, rating, review, date, and location. Your diary is saved on this device first; sharing happens when sync succeeds.", TextRole.BodySmall)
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
        existing = viewingId is null ? null : Host.State.Diary.FirstOrDefault(e => e.Id == viewingId);
        audience = State.AudienceFor(existing?.Value);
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
        save.IsEnabled = loaded && state.CanEdit && audience?.IdentityId == state.IdentityId;
        delete.IsVisible = existing is not null && save.IsEnabled;
        if (loaded && audience?.IdentityId == state.IdentityId)
        {
            var updated = state.AudienceFor(existing?.Value);
            if (updated != audience)
            {
                reviewAudience |= share.IsToggled;
                share.IsToggled = false;
                audience = updated;
            }
            var text = updated.Name is null ? "Private · only in your diary" :
                (state.Destination(existing?.Value) is not null ? "Shared with " : "Share with ") + updated.Name;
            if (reviewAudience) text = "Audience changed. Review before saving.\n" + text;
            if (text != sharingText)
            {
                sharingText = text;
                if (shareRow.Content is Grid prior) prior.Remove(share);
                shareRow.Content = updated.Name is null
                    ? Ui.ListItem(text, null, Icons.Lock).WithMargin(new Thickness(-16, -4))
                    : RecoverPage.SwitchRow(text, share);
                shareRow.Content.AutomationId = "ShareRow";
            }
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
                atHome || location == DiaryMath.CinemaLocation ? null : location, value?.Review,
                value is null ? audience?.GroupId is not null : State.Destination(value) is not null);
            initial = Snapshot();
            var draft = await Session.EditorDraftAsync(draftKey);
            if (draft is not null && draft.MovieId == movie.Id)
            {
                reviewAudience = draft.Share && (draft.Audience is null || draft.Audience != audience);
                Apply(draft.Reaction, draft.RatingHalfStars ?? 0, draft.SeenDate, draft.AtHome, draft.Venue, draft.Review, draft.Share && !reviewAudience);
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

    private void Apply(string? reactionValue, int ratingValue, DateTimeOffset seen, bool atHome, string? venueValue, string? reviewValue, bool shared)
    {
        reaction = reactionValue;
        RenderReactions();
        SetRating(ratingValue);
        date.Date = seen.ToLocalTime().Date;
        place.SelectedIndex = atHome ? 0 : 1;
        venue.Text = venueValue ?? "";
        review.Text = reviewValue ?? "";
        share.IsToggled = shared;
        UpdatePlace();
    }

    private string Snapshot() => string.Join('\u001F', reaction, rating, PickedDate().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        place.SelectedIndex, venue.Text?.Trim(), review.Text?.Trim(), share.IsToggled);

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
        if ((!flush && detached) || !loaded || allowClose || draftKey.Length == 0 || audience?.IdentityId != State.IdentityId) return;
        try
        {
            if (Snapshot() == initial) await Session.DeleteEditorDraftAsync(draftKey);
            else await Session.SaveEditorDraftAsync(draftKey, new EditorDraft(existing?.Id, movie.Id, SeenDate(), rating == 0 ? null : rating,
                reaction, Trimmed(review.Text), place.SelectedIndex == 0, Trimmed(venue.Text), share.IsToggled, DateTimeOffset.Now, audience));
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
        if (!loaded || !save.IsEnabled || audience is null) return;
        var displayed = audience;
        if (reviewAudience)
        {
            var action = share.IsToggled ? $"Share with {displayed.Name}" : "Save privately";
            if (!await Confirm("Review sharing", $"{action}? The circle changed since this draft was started.", "Save")
                || displayed != audience) return;
        }
        draftTimer?.Cancel();
        var input = new ViewingInput(existing?.Id, movie, SeenDate(), rating == 0 ? null : rating, reaction, Trimmed(review.Text),
            DiaryMath.NormalizeVenue(place.SelectedIndex == 0, venue.Text), share.IsToggled, existing?.Value.Version, displayed);
        var saved = await Run(() => Session.SaveViewingAsync(input, draftKey));
        if (!saved) return;
        allowClose = true;
        await Close("Saved on this device");
    }

    private async Task Delete()
    {
        if (existing is null) return;
        var destination = State.Destination(existing.Value);
        var removal = destination is null ? "your diary" : $"your diary and {State.CircleLabel(destination)}";
        if (!await Confirm("Delete this cinema visit?", $"It will be removed from {removal} after syncing. Deletion cannot be undone.", "Delete visit"))
            return;
        draftTimer?.Cancel();
        if (!await Run(async () =>
            {
                await Session.DeleteViewingAsync(existing.Id);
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
    }

    private void RenderVenues(SessionState state)
    {
        venues.Clear();
        foreach (var name in state.RecentVenues())
            venues.Add(Ui.Chip(name, false, (_, _) => venue.Text = name, Icons.Theaters));
        UpdatePlace();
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
