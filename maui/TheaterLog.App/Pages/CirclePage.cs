using TheaterLog.App.Design;
using TheaterLog.App.Services;
using TheaterLog.Client;

namespace TheaterLog.App.Pages;

/// <summary>The circle's shared feed, or an invitation to create or join one.</summary>
public sealed class CirclePage : DestinationPage
{
    private readonly RefreshView refresh = new();
    private readonly CollectionView feed;
    private readonly Label groupName = Ui.Text(null, TextRole.HeadlineLarge);
    private readonly Label members = Ui.Secondary(null, TextRole.BodyMedium);
    private readonly Label feedError = Ui.Text(null, TextRole.BodySmall, Palette.Error);
    private readonly Button loadMore;
    private readonly View noGroup;
    private readonly Button setup;
    private IReadOnlyList<FeedItem>? shown;

    public CirclePage(SessionHost host) : base(host, "Your circle")
    {
        SemanticProperties.SetHeadingLevel(groupName, SemanticHeadingLevel.Level1);
        loadMore = Ui.Button("Load earlier visits", ButtonKind.Tonal, Icons.History, async (_, _) => await Run(() => Session.LoadMoreFeedAsync(), loadMore, "Loading…"));
        loadMore.Margin = new Thickness(Theme.PagePadding, 4, Theme.PagePadding, 24);

        feed = new CollectionView
        {
            SelectionMode = SelectionMode.None,
            ItemsLayout = new LinearItemsLayout(ItemsLayoutOrientation.Vertical) { ItemSpacing = 12 },
            Header = new VerticalStackLayout
            {
                Padding = new Thickness(Theme.PagePadding, 8, Theme.PagePadding, 8),
                Spacing = 6,
                Children = { Ui.Overline("The good stuff, together"), groupName, members, feedError }
            },
            ItemTemplate = new DataTemplate(() =>
            {
                var card = new FeedCard(me: () => State.IdentityId, react: (item, kind) => Run(() => Session.ReactAsync(item, kind)))
                    { Margin = new Thickness(Theme.PagePadding, 0) };
                card.Clicked += async (_, _) => { if (card.Item is { } item) await Nav.OpenMovie(item.Movie); };
                return card;
            }),
            Footer = loadMore,
            EmptyView = Ui.EmptyState(Icons.Ticket, "The first ticket is yours",
                "Search for a film and log a visit. Shared visits from your circle appear here.")
        };
        refresh.Content = feed;
        refresh.Command = new Command(async () =>
        {
            await Run(() => Session.SyncAsync());
            refresh.IsRefreshing = false;
        });

        setup = Ui.Button("Create or join a circle", ButtonKind.Filled, Icons.GroupAdd, async (_, _) => await Nav.Go(Routes.GroupSetup));
        setup.AutomationId = "SetupCircle";
        var headline = Ui.Text("A little circle.\nA lot of cinema.", TextRole.Display);
        SemanticProperties.SetHeadingLevel(headline, SemanticHeadingLevel.Level1);
        noGroup = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(28, 32),
                Spacing = 20,
                Children =
                {
                    StoreFailurePage.Badge(Icons.Groups),
                    headline,
                    Ui.Secondary("Create a private group with your friends or join with an invite code. Your diary works on its own, too.", TextRole.BodyLarge),
                    setup
                }
            }
        };

        var sync = Ui.IconButton(Icons.Refresh, "Sync now", async (_, _) => await Run(() => Session.SyncAsync()));
        var settings = Ui.IconButton(Icons.Settings, "Settings", async (_, _) => await Nav.Go(Routes.Settings));
        settings.AutomationId = "OpenSettings";
        Body = new Grid
        {
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Star)],
            Children = { Header("Your circle", sync, settings), Row(refresh, 1), Row(noGroup, 1) }
        };
    }

    protected override void Render(SessionState state)
    {
        var hasGroup = state.Group is not null;
        refresh.IsVisible = hasGroup;
        noGroup.IsVisible = !hasGroup;
        setup.IsEnabled = state.CanEdit;
        if (state.Group is not { } group) return;
        groupName.Text = group.Name;
        members.Text = $"{Formats.Plural(group.Members.Count, "person", "people")} · a shared love of the big screen";
        feedError.Text = state.Sync.FeedError;
        feedError.IsVisible = state.Sync.FeedError is not null;
        loadMore.IsVisible = state.FeedHasMore;
        if (!ReferenceEquals(shown, state.Feed)) feed.ItemsSource = shown = state.Feed;
    }

    private static View Row(View view, int row)
    {
        Grid.SetRow(view, row);
        return view;
    }
}
