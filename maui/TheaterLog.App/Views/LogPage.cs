using TheaterLog.Client;

namespace TheaterLog.App;

internal sealed class LogPage : ClientPage
{
    private Movie? movie;
    private readonly Label title = Ui.Heading("What did you watch?");
    private readonly DatePicker date = new() { Date = DateTime.Today, MaximumDate = DateTime.Today, MinimumDate = new DateTime(1900, 1, 1), AutomationId = "SeenDate" };
    private readonly Picker rating = new() { Title = "Rating (optional)", AutomationId = "Rating" };
    private readonly Picker reaction = new() { Title = "Reaction (optional)", AutomationId = "Reaction" };
    private readonly Editor review = new() { Placeholder = "What stayed with you? (optional)", MaxLength = 4000, AutoSize = EditorAutoSizeOption.TextChanges, MinimumHeightRequest = 100, AutomationId = "Review" };
    private readonly Picker place = new() { Title = "Where did you watch?", ItemsSource = new[] { "At home", "Cinema" }, SelectedIndex = 0, AutomationId = "LocationType" };
    private readonly Entry venue = new() { Placeholder = "Cinema name (optional)", MaxLength = 160, IsVisible = false, AutomationId = "CinemaName" };
    private readonly Switch share = new() { OnColor = Ui.Gold, AutomationId = "ShareViewing" };
    private readonly Label status = Ui.Note("");
    private readonly Button save;
    private readonly Button retry;
    private readonly Button discard;

    public LogPage(ClientUi ui) : base(ui, "Log")
    {
        SemanticProperties.SetDescription(share, "Share this viewing with your circle. Leave off to keep it private.");
        rating.ItemsSource = new[] { "No rating" }.Concat(Enumerable.Range(1, 10).Select(n => $"{n / 2.0:0.0} stars")).ToArray();
        rating.SelectedIndex = 0;
        reaction.ItemsSource = new[] { "No reaction", "Amazing", "Liked", "Fine", "Disliked" };
        reaction.SelectedIndex = 0;
        place.SelectedIndexChanged += (_, _) => venue.IsVisible = place.SelectedIndex == 1;
        var sharing = new HorizontalStackLayout { Spacing = 16, Children = { share, new Label { Text = "Share with my circle", VerticalOptions = LayoutOptions.Center } } };
        save = Ui.Action("Save viewing", "SaveViewing", () => RunAsync(async () =>
        {
            if (movie is null) throw new ArgumentException("Select a movie from Discover first.");
            try
            {
                await Session.SaveViewingAsync(movie, new DateTimeOffset(date.Date ?? DateTime.Today),
                    rating.SelectedIndex > 0 ? rating.SelectedIndex : null,
                    reaction.SelectedIndex > 0 ? reaction.SelectedItem.ToString()!.ToLowerInvariant() : null,
                    review.Text, place.SelectedIndex == 0 ? "At home" : venue.Text, share.IsToggled);
                ResetForm();
            }
            finally { UpdatePending(); }
        }));
        retry = Ui.Action("Retry pending visit", "RetryPending", () => RunAsync(async () =>
        {
            await Session.RetryPendingAsync();
            ResetForm();
            UpdatePending();
        }));
        discard = Ui.Action("Discard pending retry", "DiscardPending", () => RunAsync(async () =>
        {
            if (!await DisplayAlertAsync("Discard pending retry?",
                "The server may already have saved this visit. Refresh Diary before logging it again to avoid duplicates.",
                "Discard", "Keep")) return;
            await Session.DiscardPendingAsync();
            UpdatePending();
        }));
        Form(title, Ui.Note("Choose a film in Discover before recording each visit. Repeat viewings stay separate."),
            date, rating, reaction, review, place, venue, sharing, status, save, retry, discard);
        UpdatePending();
    }

    public void SelectMovie(Movie selected)
    {
        movie = selected;
        title.Text = selected.Title;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        UpdatePending();
    }

    private void ResetForm()
    {
        movie = null;
        title.Text = "Viewing saved";
        review.Text = venue.Text = "";
        rating.SelectedIndex = reaction.SelectedIndex = place.SelectedIndex = 0;
        date.Date = DateTime.Today;
        share.IsToggled = false;
    }

    private void UpdatePending()
    {
        var pending = Session.State.Pending;
        status.Text = pending is null ? "Saves require a connection. Your last loaded diary remains available offline."
            : $"Pending: {pending.Movie.Title}. Retry sends the exact same visit, even after restarting the app. Conflicts are never overwritten.";
        save.IsEnabled = pending is null;
        retry.IsVisible = discard.IsVisible = pending is not null;
        share.IsEnabled = Session.State.Group is not null;
        if (!share.IsEnabled) share.IsToggled = false;
    }
}
