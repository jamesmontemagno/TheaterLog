using TheaterLog.App.Design;
using TheaterLog.App.Services;
using TheaterLog.Client;

namespace TheaterLog.App.Pages;

/// <summary>The circle's shared feed, or an invitation to create or join one.</summary>
public sealed class CirclePage : DestinationPage
{
    private CancellationTokenSource? pushIntroCheck;
    private string? checkedPushMembership;
    private readonly RefreshView refresh = new();
    private readonly CollectionView feed;
    private readonly ReplyDrafts drafts = new();
    private readonly Label groupName = Ui.Text(null, TextRole.HeadlineLarge);
    private readonly Label members = Ui.Secondary(null, TextRole.BodyMedium);
    private readonly Label feedError = Ui.Text(null, TextRole.BodySmall, Palette.Error);
    private readonly Button loadMore;
    private readonly View noGroup;
    private readonly Button setup;
    private IReadOnlyList<FeedItem>? shown;
    private readonly CircleSections sections = new() { AutomationId = "CircleSections" };
    private readonly CollectionView wishlist;
    private readonly Label wishlistStatus = Ui.Secondary(null, TextRole.BodyMedium);
    private readonly Button wishlistMore;
    private readonly Button wishlistRetry;
    private readonly VerticalStackLayout pendingWishlist = new() { Spacing = 8 };
    private readonly WishlistCrewViewings crewViewings;
    private readonly HashSet<WishlistCard> visibleWishlistCards = [];
    private bool pageVisible;
    private bool refreshingWishlist;

    public CirclePage(SessionHost host) : base(host, "Your circle")
    {
        crewViewings = new WishlistCrewViewings(Session, includeSelf: true, sharedWishlist: true);
        crewViewings.Changed += (_, _) => Dispatcher.Dispatch(() => UpdateCrewViewings(State));
        SemanticProperties.SetHeadingLevel(groupName, SemanticHeadingLevel.Level1);
        loadMore = Ui.Button("Load earlier visits", ButtonKind.Tonal, Icons.History, async (_, _) => await Run(() => Session.LoadMoreFeedAsync(), loadMore, "Loading…"));
        loadMore.Margin = new Thickness(Theme.PagePadding, 4, Theme.PagePadding, 24);

        feed = new CollectionView
        {
            SelectionMode = SelectionMode.None,
            ItemsLayout = new LinearItemsLayout(ItemsLayoutOrientation.Vertical) { ItemSpacing = 12 },
            ItemTemplate = new DataTemplate(() =>
            {
                var card = new FeedCard(me: () => State.IdentityId, react: (item, kind) => Run(() => Session.ReactAsync(item, kind)),
                    reply: (item, text, id) => Run(() => Session.CommentAsync(item, text, id)),
                    deleteReply: (item, comment) => Run(() => Session.DeleteCommentAsync(item, comment)), drafts: drafts)
                    { Margin = new Thickness(Theme.PagePadding, 0) };
                card.Clicked += async (_, _) => { if (card.Item is { } item) await Nav.OpenMovie(item.Movie); };
                return card;
            }),
            Footer = loadMore,
            EmptyView = Ui.EmptyState(Icons.Ticket, "The first ticket is yours",
                "Search for a film and log a visit. Shared visits from your circle appear here.")
        };
        wishlistMore = Ui.Button("Load more wishlist movies", ButtonKind.Tonal, Icons.AddCircle,
            async (_, _) => await Run(() => Session.RefreshWishlistAsync(more: true), wishlistMore, "Loading…"));
        wishlistMore.AutomationId = "LoadMoreWishlist";
        wishlistRetry = Ui.Button("Retry wishlist", ButtonKind.Tonal, Icons.Refresh,
            async (_, _) => await Run(RefreshWishlistAndCrewAsync, wishlistRetry, "Loading…"));
        wishlistRetry.AutomationId = "RetryCircleWishlist";
        wishlist = new CollectionView
        {
            AutomationId = "CircleWishlist",
            SelectionMode = SelectionMode.None,
            ItemsLayout = new LinearItemsLayout(ItemsLayoutOrientation.Vertical) { ItemSpacing = 12 },
            ItemTemplate = new DataTemplate(() =>
            {
                var card = new WishlistCard { Margin = new Thickness(Theme.PagePadding, 0) };
                card.Clicked += async (_, _) => { if (card.Item is { } item) await Nav.OpenMovie(item.Movie); };
                card.Loaded += (_, _) => { visibleWishlistCards.Add(card); UpdateCrewViewings(State); };
                card.Unloaded += (_, _) => { visibleWishlistCards.Remove(card); UpdateCrewViewings(State); };
                card.ItemChanged += (_, _) => UpdateCrewViewings(State);
                return card;
            }),
            Footer = new VerticalStackLayout { Padding = Theme.PagePadding, Spacing = 8, Children = { pendingWishlist, wishlistMore, wishlistRetry } },
            EmptyView = Ui.EmptyState(Icons.Lock, "Nothing shared yet",
                SharedWishlistData.EmptyText)
        };
        sections.SelectionChanged += async (_, _) =>
        {
            refresh.Content = sections.SelectedIndex == 0 ? feed : wishlist;
            Render(State);
            if (sections.SelectedIndex == 1)
                await Run(RefreshWishlistAndCrewAsync);
        };
        refresh.Content = feed;
        refresh.Command = new Command(async () =>
        {
            await Run(async () =>
            {
                if (sections.SelectedIndex == 1)
                    await RefreshWishlistAndCrewAsync();
                else await Session.SyncAsync();
            });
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

        var sync = Ui.IconButton(Icons.Refresh, "Sync now", async (_, _) => await Run(async () =>
        {
            await Session.SyncAsync();
            if (sections.SelectedIndex == 1) await UpdateCrewViewingsAsync(State, refresh: true);
        }));
        var settings = Ui.IconButton(Icons.Settings, "Settings", async (_, _) => await Nav.Go(Routes.Settings));
        settings.AutomationId = "OpenSettings";
        Body = new Grid
        {
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star)],
            Children =
            {
                Header("Your circle", sync, settings),
                Row(new VerticalStackLayout
                {
                    Padding = new Thickness(Theme.PagePadding, 8), Spacing = 8,
                    Children = { groupName, members, sections, wishlistStatus, feedError }
                }, 1),
                Row(refresh, 2), Row(noGroup, 2)
            }
        };
    }

    protected override void Render(SessionState state)
    {
        var canCheckIntro = state.Status == AccountStatus.Active && state.Sync.IsOnline && !state.IsDemo;
        if (!canCheckIntro) checkedPushMembership = null;
        if (pageVisible && canCheckIntro && state.Group is { } membership &&
            checkedPushMembership != membership.MembershipId && !PushIntroPage.HasSeen)
        {
            checkedPushMembership = membership.MembershipId;
            _ = CheckPushIntroAsync();
        }
        UpdateCrewViewings(state);
        var hasGroup = state.Group is not null;
        refresh.IsVisible = hasGroup;
        noGroup.IsVisible = !hasGroup;
        setup.IsEnabled = state.CanEdit;
        sections.IsVisible = hasGroup;
        groupName.IsVisible = members.IsVisible = hasGroup;
        if (state.Group is not { } group)
        {
            wishlistStatus.IsVisible = feedError.IsVisible = false;
            return;
        }
        groupName.Text = group.Name;
        members.Text = $"{Formats.Plural(group.Members.Count, "person", "people")} · a shared love of the big screen";
        var showingWishlist = sections.SelectedIndex == 1;
        feedError.Text = showingWishlist ? Session.WishlistError : state.Sync.FeedError;
        feedError.IsVisible = hasGroup && feedError.Text is not null;
        wishlistStatus.IsVisible = showingWishlist;
        wishlistStatus.Text = Session.WishlistLoading ? "Loading wishlist…" :
            !state.Sync.IsOnline ? "Cached wishlist · Offline" :
            Session.WishlistError is not null ? "Cached wishlist · Couldn't refresh" :
            state.SharedWishlist.Pending.Count > 0 ? "Changes saved on this device · Waiting for confirmation" : "Explicitly shared by your circle";
        wishlist.EmptyView = !state.SharedWishlist.Loaded && (Session.WishlistLoading || Session.WishlistError is not null || !state.Sync.IsOnline)
            ? Ui.EmptyState(Icons.CloudOff, Session.WishlistLoading ? "Loading wishlist…" : "Wishlist unavailable",
                "Your wishlist stays private. Connect or retry to see what your circle shared.")
            : Ui.EmptyState(Icons.Gift, "Your circle's wishlist", SharedWishlistData.EmptyText);
        wishlistMore.IsVisible = state.SharedWishlist.Cursor is not null;
        wishlistRetry.IsVisible = Session.WishlistError is not null;
        wishlist.ItemsSource = state.SharedWishlist.Items;
        pendingWishlist.Clear();
        foreach (var movieId in state.SharedWishlist.Pending.Select(p => p.MovieId).Distinct())
        {
            var movie = state.MovieOrPlaceholder(movieId);
            var pending = Ui.Button($"{movie.Title} · {state.SharedWishlist.Status(movieId)}", ButtonKind.Tonal,
                Icons.Schedule, async (_, _) => await Nav.OpenMovie(movie));
            pending.AutomationId = $"PendingWishlistMovie{movieId}";
            pending.LineBreakMode = LineBreakMode.WordWrap;
            pendingWishlist.Add(pending);
            if (state.SharedWishlist.Pending.Any(p => p.MovieId == movieId && p.Error is not null))
            {
                var retry = Ui.Button($"Retry wishlist action for {movie.Title}", ButtonKind.Tonal, Icons.Refresh,
                    async (_, _) => await Run(() => Session.RetryWishlistAsync(movieId)));
                retry.AutomationId = $"RetryWishlistMovie{movieId}";
                retry.LineBreakMode = LineBreakMode.WordWrap;
                pendingWishlist.Add(retry);
            }
        }
        loadMore.IsVisible = state.FeedHasMore;
        if (!ReferenceEquals(shown, state.Feed)) feed.ItemsSource = shown = state.Feed;
    }

    protected override void OnAppearing()
    {
        pageVisible = true;
        base.OnAppearing();
        _ = UpdateCrewViewingsAsync(State, refresh: true);
    }

    protected override void OnDisappearing()
    {
        pageVisible = false;
        checkedPushMembership = null;
        pushIntroCheck?.Cancel();
        UpdateCrewViewings(State);
        base.OnDisappearing();
    }

    private async Task CheckPushIntroAsync()
    {
        pushIntroCheck?.Cancel();
        using var check = new CancellationTokenSource();
        pushIntroCheck = check;
        try
        {
            await Task.Yield();
            await PushIntroPage.TryShowAsync(this, Host, check.Token);
        }
        finally
        {
            if (pushIntroCheck == check) pushIntroCheck = null;
        }
    }

    private void UpdateCrewViewings(SessionState state) => _ = UpdateCrewViewingsAsync(state);

    private async Task RefreshWishlistAndCrewAsync()
    {
        InvalidateCrewViewings();
        refreshingWishlist = true;
        try { await Session.RefreshWishlistAsync(); }
        finally { refreshingWishlist = false; }
        await UpdateCrewViewingsAsync(State, refresh: true);
    }

    private void InvalidateCrewViewings()
    {
        _ = crewViewings.UpdateAsync(State, [], refresh: true);
        foreach (var card in visibleWishlistCards)
            card.SetCrewViewings(card.Item is { } item ? crewViewings.For(item.Movie.Id) : null);
    }

    private Task UpdateCrewViewingsAsync(SessionState state, bool refresh = false)
    {
        var showingWishlist = pageVisible && sections.SelectedIndex == 1;
        var cards = visibleWishlistCards.ToList();
        var pending = crewViewings.UpdateAsync(state, showingWishlist && !refreshingWishlist
            ? cards.Select(card => card.Item?.Movie.Id).OfType<int>().ToList() : [], refresh);
        foreach (var card in cards)
            card.SetCrewViewings(showingWishlist && card.Item is { } item
                ? crewViewings.For(item.Movie.Id) : null);
        return pending;
    }

    private static View Row(View view, int row)
    {
        Grid.SetRow(view, row);
        return view;
    }
}
