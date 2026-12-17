using TheaterLog.App.Design;
using TheaterLog.App.Services;
using TheaterLog.Client;

namespace TheaterLog.App.Pages;

internal sealed class PushIntroPage : AppPage
{
    private const string SeenKey = "circle_push_intro_seen";
    internal static bool HasSeen => Preferences.Default.Get(SeenKey, false);

    private readonly string membership;
    private readonly Label summary = Ui.Secondary("", TextRole.BodyLarge);
    private readonly Label status = Ui.Secondary("", TextRole.BodyMedium);
    private readonly (Switch Choice, Label Current) logs = AlertOption("Movie logs");
    private readonly (Switch Choice, Label Current) wishlist = AlertOption("Wishlist additions");
    private readonly (Switch Choice, Label Current) replies = AlertOption("Replies");
    private readonly (Switch Choice, Label Current) reactions = AlertOption("Reactions to your logs");
    private readonly Button enable;
    private readonly Button close;
    private bool enabling, attempted;

    internal static async Task TryShowAsync(AppPage source, SessionHost host, CancellationToken cancellation = default)
    {
        if (HasSeen || cancellation.IsCancellationRequested || source.Window?.Page is not MainShell shell ||
            shell.CurrentPage != source || shell.Navigation.ModalStack.Count != 0 ||
            host.State.Group is not { } group) return;

        var intro = await host.CheckPushIntroAsync(HasSeen, cancellation);
        if (intro is null || HasSeen || cancellation.IsCancellationRequested || source.Window?.Page != shell ||
            shell.CurrentPage != source || shell.Navigation.ModalStack.Count != 0 ||
            host.State.Group?.MembershipId != group.MembershipId) return;

        try { await shell.Navigation.PushModalAsync(new PushIntroPage(host, group.MembershipId, intro)); }
        catch (InvalidOperationException error) { await source.DisplayAlertAsync("TheaterLog", ClientSession.Describe(error), "OK"); }
    }

    private PushIntroPage(SessionHost host, string membership, PushUiState initial) : base(host, "Circle notifications", showStatus: false)
    {
        this.membership = membership;
        Root.SafeAreaEdges = new SafeAreaEdges(SafeAreaRegions.Container);
        enable = Ui.Button("Enable selected alerts", ButtonKind.Filled, clicked: async (_, _) => await EnableAsync());
        close = Ui.Button("Not now", ButtonKind.Text, clicked: async (_, _) => await Navigation.PopModalAsync());
        logs.Choice.Toggled += (_, _) => Refresh();
        wishlist.Choice.Toggled += (_, _) => Refresh();
        replies.Choice.Toggled += (_, _) => Refresh();
        reactions.Choice.Toggled += (_, _) => Refresh();

        Body = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(Theme.PagePadding, 24),
                Spacing = 20,
                MaximumWidthRequest = 520,
                Children =
                {
                    new VerticalStackLayout
                    {
                        Spacing = 10,
                        Children = { StoreFailurePage.Badge(Icons.Groups),
                            Ui.Heading("Stay in the circle", TextRole.Display), summary }
                    },
                    Ui.Section(null, [
                        Row("Movie logs", "James just logged Arrival.", Icons.Movie, logs),
                        Row("Wishlist additions", "Alex added Past Lives to your circle wishlist.", Icons.Gift, wishlist),
                        Row("Replies", "James replied to your log for Arrival.", Icons.Review, replies),
                        Row("Reactions to your logs", "James reacted 🍿 to your log for Arrival.", Icons.Favorite, reactions)
                    ]),
                    Ui.ListItem("Lock screen previews",
                        "Names and movie titles can appear on your lock screen. Reviews and reply text stay in the app. Change what you receive anytime in Settings.",
                        icon: Icons.Lock, iconColor: Palette.Gold),
                    status,
                    new VerticalStackLayout { Spacing = 8, Children = { enable, close } }
                }
            }
        };
        Update(initial);
    }

    protected override void OnAppearing()
    {
        Preferences.Default.Set(SeenKey, true);
        Host.Notifications.Changed += OnNotificationsChanged;
        base.OnAppearing();
    }

    protected override void OnDisappearing()
    {
        Host.Notifications.Changed -= OnNotificationsChanged;
        base.OnDisappearing();
    }

    protected override bool OnBackButtonPressed() => enabling || base.OnBackButtonPressed();

    protected override void Render(SessionState state) => Update(Host.Notifications.State);

    private void OnNotificationsChanged(PushUiState _) => MainThread.BeginInvokeOnMainThread(Refresh);

    private async Task EnableAsync()
    {
        if (!enable.IsEnabled || enabling) return;
        enabling = attempted = true;
        Refresh();
        try { await Host.Notifications.SetAsync(logs.Choice.IsToggled, wishlist.Choice.IsToggled,
            replies.Choice.IsToggled, reactions.Choice.IsToggled); }
        finally { enabling = false; Refresh(); }
        SemanticScreenReader.Default.Announce(status.Text);
    }

    private void Update(PushUiState push)
    {
        var sameCircle = State.Status == AccountStatus.Active && State.Group?.MembershipId == membership;
        var selected = sameCircle && (push.Logs || push.Wishlist || push.Replies || push.Reactions);
        var canChoose = sameCircle && !selected && !enabling && !push.Busy;
        summary.Text = selected
            ? "You're all set. This device already has circle alerts selected."
            : "Choose what you'd like to hear about from your circle.";
        UpdateOption(logs, push.Logs);
        UpdateOption(wishlist, push.Wishlist);
        UpdateOption(replies, push.Replies);
        UpdateOption(reactions, push.Reactions);
        enable.IsVisible = sameCircle && !selected;
        enable.IsEnabled = canChoose && (logs.Choice.IsToggled || wishlist.Choice.IsToggled ||
            replies.Choice.IsToggled || reactions.Choice.IsToggled);
        close.Text = selected || !sameCircle ? "Done" : "Not now";
        close.IsEnabled = !enabling;
        status.IsVisible = !sameCircle || attempted || selected;
        status.Text = sameCircle ? push.Status : "Your circle changed. Manage alerts for your current circle in Settings.";

        void UpdateOption((Switch Choice, Label Current) option, bool on)
        {
            option.Choice.IsVisible = sameCircle && !selected;
            option.Choice.IsEnabled = canChoose;
            option.Current.IsVisible = selected;
            option.Current.Text = on ? "On" : "Off";
        }
    }

    private static (Switch Choice, Label Current) AlertOption(string title)
    {
        var choice = new Switch { MinimumWidthRequest = 48, MinimumHeightRequest = 48 };
        SemanticProperties.SetDescription(choice, $"Notifications for {title.ToLowerInvariant()}");
        return (choice, Ui.Secondary("", TextRole.LabelLarge));
    }

    private static View Row(string title, string example, string icon, (Switch Choice, Label Current) option)
    {
        var trailing = new Grid { Children = { option.Choice, option.Current } };
        var row = Ui.ListItem(title, example, icon, trailing);
        row.Padding = new Thickness(16, 4);
        return row;
    }
}
