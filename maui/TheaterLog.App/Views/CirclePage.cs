using TheaterLog.Client;

namespace TheaterLog.App;

internal sealed class CirclePage : ClientPage
{
    private bool started;

    public CirclePage(ClientUi ui) : base(ui, "Circle") => Render();

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (started) { Render(); return; }
        started = true;
        await RefreshAsync();
    }

    public override Task RefreshAsync() => RunAsync(async () =>
    {
        try { await Session.RefreshAsync(); }
        finally { Render(); }
    });

    private void Render()
    {
        Body.Clear();
        Body.RowDefinitions.Clear();
        if (Session.State.Group is not { } group)
        {
            var name = new Entry { Placeholder = "Circle name", MaxLength = 80, AutomationId = "GroupName" };
            var display = new Entry { Placeholder = "Your name in the circle", MaxLength = 40, AutomationId = "DisplayName" };
            var code = new Entry { Placeholder = "Invite code", AutomationId = "JoinCode" };
            Form(Ui.Heading("Movies are better together"),
                Ui.Note("Your diary works on its own. Create a private circle or join friends with an invite code."),
                display, name,
                Ui.Action("Create circle", "CreateGroup", () => RunAsync(async () =>
                {
                    Validate(display.Text, "Enter your display name.");
                    Validate(name.Text, "Enter a circle name.");
                    await Session.CreateGroupAsync(name.Text!, display.Text!);
                    Render();
                })),
                code,
                Ui.Action("Join circle", "JoinGroup", () => RunAsync(async () =>
                {
                    Validate(display.Text, "Enter your display name.");
                    Validate(code.Text, "Enter an invite code.");
                    await Session.JoinGroupAsync(code.Text!, display.Text!);
                    Render();
                })),
                Ui.Action("Refresh", "RefreshCircle", RefreshAsync));
            return;
        }
        Body.RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)];
        Body.Add(Ui.Heading(group.Name));
        Body.Add(Ui.Action("Refresh circle", "RefreshCircle", RefreshAsync), 0, 1);
        var feed = new CollectionView
        {
            ItemsSource = Session.Feed,
            AutomationId = "GroupFeed",
            EmptyView = Ui.Note("No shared visits loaded. Refresh, or share a viewing from Log.")
        };
        feed.ItemTemplate = new DataTemplate(() =>
        {
            var container = new ContentView { Margin = new Thickness(0, 8) };
            container.BindingContextChanged += (_, _) =>
            {
                if (container.BindingContext is not FeedItem item) return;
                var stack = new VerticalStackLayout { Spacing = 8, Padding = 12, BackgroundColor = Ui.Surface };
                stack.Add(Ui.Note(item.DisplayName));
                stack.Add(Ui.MovieRow(item.Movie, Ui.Details(item.SeenDate, item.RatingHalfStars, item.Reaction, item.Location)));
                if (!string.IsNullOrEmpty(item.Review)) stack.Add(new Label { Text = item.Review });
                container.Content = stack;
            };
            return container;
        });
        Body.Add(feed, 0, 2);
        if (Session.FeedCursor is not null)
            Body.Add(Ui.Action("More shared visits", "MoreFeed", () => RunAsync(async () =>
            {
                await Session.LoadMoreFeedAsync();
                Render();
            })), 0, 3);
    }

    private static void Validate(string? value, string message)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException(message);
    }
}
