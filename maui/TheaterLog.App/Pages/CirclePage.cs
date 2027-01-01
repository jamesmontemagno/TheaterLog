using System.Collections.ObjectModel;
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
    private readonly HashSet<string> expandedReviews = new(StringComparer.Ordinal);
    private readonly Label groupName = Ui.Text(null, TextRole.HeadlineLarge).Lines(2);
    private readonly PressableView choose;
    private readonly Button retry;
    private string? displayedScope, emptyFeedKey, emptyWishlistKey;
    private SharedWishlistData? shownWishlist;
    private readonly Label members = Ui.Secondary(null, TextRole.BodyMedium);
    private readonly Label feedError = Ui.Text(null, TextRole.BodySmall, Palette.Error);
    private readonly Button loadMore;
    private readonly HorizontalStackLayout loadingEarlier = Busy("Loading earlier visits…");
    private readonly HorizontalStackLayout refreshingCircle = Busy("Refreshing visits…");
    private readonly PressableView wrappedBanner;
    private readonly Border wrappedCard;
    private readonly ImageButton wrappedDismiss;
    private readonly Label wrappedTitle = Ui.Text(null, TextRole.LabelLarge, Palette.OnGoldContainer);
    private readonly Label wrappedDetail = Ui.Text(null, TextRole.BodySmall, Palette.OnGoldContainer);
    private readonly ImageButton wrapped;
    private bool loadingMore;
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
        var selection = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], MinimumHeightRequest = 48 };
        selection.Add(groupName);
        selection.Add(Icons.Glyph(Icons.ExpandMore, Palette.Gold), 1);
        choose = Ui.Pressable(selection, "Choose a circle", async (_, _) => await ChooseAsync(), hint: "Switch or manage circles");
        choose.ActionAutomationId = "ChooseCircle";
        retry = Ui.Button("Retry", ButtonKind.Tonal, Icons.Refresh, async (_, _) => await Run(() => Session.SyncAsync(refreshWatched: true)));
        retry.AutomationId = "RetryCircle";
        loadMore = Ui.Button("Load earlier visits", ButtonKind.Tonal, Icons.History, async (_, _) => await LoadEarlierAsync());
        loadMore.AutomationId = "LoadEarlierVisits";
        loadingEarlier.AutomationId = "LoadingEarlierVisits";
        loadingEarlier.HorizontalOptions = LayoutOptions.Center;
        refreshingCircle.AutomationId = "RefreshingCircle";
        var wrappedRow = new Grid
        {
            ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)],
            ColumnSpacing = 12,
            Padding = new Thickness(16, 12)
        };
        wrappedRow.Add(Icons.Glyph(Icons.Slideshow, Palette.OnGoldContainer, 22), 0);
        wrappedRow.Add(new VerticalStackLayout { Spacing = 2, Children = { wrappedTitle, wrappedDetail } }, 1);
        wrappedBanner = Ui.Pressable(wrappedRow, "", async (_, _) => await Nav.OpenWrapped(WrappedKind.Circle), Theme.CardRadius,
            hint: "Opens your circle's year in review");
        wrappedBanner.ActionAutomationId = "OpenCircleWrapped";
        wrappedDismiss = Ui.IconButton(Icons.Close, "Dismiss Wrapped banner", (_, _) => DismissWrappedBanner());
        wrappedDismiss.AutomationId = "DismissCircleWrapped";
        var wrappedContent = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)] };
        wrappedContent.Add(wrappedBanner);
        wrappedContent.Add(wrappedDismiss, 1);
        wrappedCard = Ui.Card(wrappedContent, new Thickness(0), Palette.GoldContainer);
        wrappedCard.IsVisible = false;

        feed = new CollectionView
        {
            SelectionMode = SelectionMode.None,
            ItemsLayout = new LinearItemsLayout(ItemsLayoutOrientation.Vertical) { ItemSpacing = 12 },
            ItemTemplate = new DataTemplate(() =>
            {
                var card = new FeedCard(me: () => State.IdentityId, react: (item, kind) => Run(() => Session.ReactAsync(item, kind)),
                    reply: (item, text, id) => Run(() => Session.CommentAsync(item, text, id)),
                    deleteReply: (item, comment) => Run(() => Session.DeleteCommentAsync(item, comment)), drafts: drafts,
                    scope: () => CircleMatchPresentation.Scope(State), expandedReviews: expandedReviews)
                    { Margin = new Thickness(Theme.PagePadding, 0) };
                card.Clicked += async (_, _) => { if (card.Item is { } item) await Nav.OpenMovie(item.Movie); };
                return card;
            }),
            Footer = new VerticalStackLayout
            {
                Margin = new Thickness(Theme.PagePadding, 4, Theme.PagePadding, 24),
                Children = { loadMore, loadingEarlier }
            },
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
            if (sections.SelectedIndex == 1) Session.EndFeedBrowsing();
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
                else if (State.Group is not null) await Session.RefreshFeedAsync();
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
                    Ui.Secondary("Create a private group with your friends or join with an invite code. Your log works on its own, too.", TextRole.BodyLarge),
                    setup
                }
            }
        };

        var sync = Ui.IconButton(Icons.Refresh, "Sync now", async (_, _) => await Run(async () =>
        {
            await Session.SyncAsync(refreshWatched: true);
            if (sections.SelectedIndex == 1) await UpdateCrewViewingsAsync(State, refresh: true);
        }));
        var settings = Ui.IconButton(Icons.Settings, "Settings", async (_, _) => await Nav.Go(Routes.Settings));
        settings.AutomationId = "OpenSettings";
        wrapped = Ui.IconButton(Icons.Slideshow, "Year in review", async (_, _) => await Nav.OpenWrapped(WrappedKind.Circle));
        wrapped.AutomationId = "CircleYearInReview";
        Body = new Grid
        {
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star)],
            Children =
            {
                Header("Your circle", wrapped, sync, settings),
                Row(new VerticalStackLayout
                {
                    Padding = new Thickness(Theme.PagePadding, 8), Spacing = 8,
                    Children = { choose, members, refreshingCircle, wrappedCard, sections, wishlistStatus, feedError, retry }
                }, 1),
                Row(refresh, 2), Row(noGroup, 2)
            }
        };
    }

    private void DismissWrappedBanner()
    {
        if (State.Group is not { } group) return;
        var year = WrappedPresentation.DefaultYear(DateTime.Now);
        Preferences.Default.Set(WrappedDismissalKey(State.IdentityId, group.MembershipId, year), true);
        wrappedCard.IsVisible = false;
    }

    private static string WrappedDismissalKey(string? identity, string membershipId, int year) =>
        $"theaterlog.wrapped.dismissed.circle.{identity ?? "anonymous"}.{membershipId}.{year}";

    private static HorizontalStackLayout Busy(string text)
    {
        var label = Ui.Secondary(text, TextRole.BodyMedium);
        label.VerticalOptions = LayoutOptions.Center;
        return new()
        {
            Spacing = 12,
            MinimumHeightRequest = 48,
            IsVisible = false,
            Children =
            {
                new ActivityIndicator { Color = Palette.Gold, WidthRequest = 24, HeightRequest = 24, VerticalOptions = LayoutOptions.Center },
                label
            }
        };
    }

    private static void SetBusy(HorizontalStackLayout row, bool busy)
    {
        row.IsVisible = busy;
        if (row.Children[0] is ActivityIndicator spinner) spinner.IsRunning = busy;
    }

    private Task LoadEarlierAsync() => Run(async () =>
    {
        loadingMore = true;
        UpdateLoadMore(State);
        SemanticScreenReader.Default.Announce("Loading earlier visits");
        try { await Session.LoadMoreFeedAsync(); }
        finally
        {
            loadingMore = false;
            UpdateLoadMore(State);
        }
    });

    private void UpdateLoadMore(SessionState state)
    {
        loadMore.IsVisible = state.FeedHasMore && !loadingMore;
        SetBusy(loadingEarlier, loadingMore);
    }

    private async Task ChooseAsync()
    {
        const string manage = "Manage Circles";
        var state = State;
        var names = state.Groups.Select((g, i) =>
            $"{(g.MembershipId == state.Group?.MembershipId ? "✓ " : "")}{i + 1}. {state.CircleLabel(g)}").ToArray();
        var choice = await DisplayActionSheetAsync("Active circle", "Cancel", null, [.. names, manage]);
        if (state.IdentityId != State.IdentityId || !pageVisible) return;
        if (choice == manage) { await Nav.Go(Routes.ManageCircles); return; }
        var index = Array.IndexOf(names, choice);
        if (index < 0 || state.Groups[index].MembershipId == State.Group?.MembershipId) return;
        var target = state.Groups[index];
        if (await Run(() => Session.SelectGroupAsync(target, state.CircleRevision)))
            SemanticScreenReader.Default.Announce($"{state.CircleLabel(target)} selected");
    }

    protected override void Render(SessionState state)
    {
        var canCheckIntro = state.Status == AccountStatus.Active && state.Sync.IsOnline && !state.IsDemo;
        if (!canCheckIntro) checkedPushMembership = null;
        if (pageVisible && canCheckIntro && state.Group is { } membership &&
            checkedPushMembership != membership.MembershipId && !PushIntroPage.HasSeen(membership.MembershipId))
        {
            checkedPushMembership = membership.MembershipId;
            _ = CheckPushIntroAsync();
        }
        UpdateCrewViewings(state);
        var hasGroup = state.Group is not null;
        var scope = CircleMatchPresentation.Scope(state);
        var switched = displayedScope != scope;
        displayedScope = scope;
        refresh.IsVisible = hasGroup;
        noGroup.IsVisible = state.Groups.Count == 0 && (state.Sync.LastSyncedAt is not null || !state.Sync.IsSyncing);
        setup.IsEnabled = state.CanAddCircle;
        sections.IsVisible = hasGroup;
        choose.IsVisible = state.Groups.Count > 0;
        choose.IsEnabled = state.CanEdit;
        members.IsVisible = hasGroup || state.Groups.Count > 0 || !noGroup.IsVisible;
        wrapped.IsVisible = hasGroup;
        SetBusy(refreshingCircle, hasGroup && state.Sync.RefreshingCircle == state.Group?.MembershipId);
        var now = DateTime.Now;
        var wrappedYear = WrappedPresentation.DefaultYear(now);
        var wrappedDismissed = state.Group is { } active &&
            Preferences.Default.Get(WrappedDismissalKey(state.IdentityId, active.MembershipId, wrappedYear), false);
        wrappedCard.IsVisible = hasGroup && WrappedPresentation.InSeason(now) && !wrappedDismissed;
        var showingWishlist = sections.SelectedIndex == 1;
        feedError.Text = state.Sync.LastError ?? (showingWishlist ? Session.WishlistError : state.Sync.FeedError);
        feedError.IsVisible = feedError.Text is not null;
        retry.IsVisible = feedError.IsVisible && state.CanEdit && !state.Sync.IsSyncing;
        if (state.Group is not { } group)
        {
            choose.Description = groupName.Text = "Choose a circle";
            members.Text = state.Groups.Count > 0 ? "New visits stay private until you choose a circle." : "Loading circles…";
            wishlistStatus.IsVisible = false;
            if (switched)
            {
                feed.ItemsSource = wishlist.ItemsSource = null;
                shown = null;
                shownWishlist = null;
                pendingWishlist.Clear();
            }
            return;
        }
        groupName.Text = state.CircleLabel(group);
        wrappedTitle.Text = $"{wrappedYear} Wrapped is here";
        wrappedDetail.Text = $"Relive {groupName.Text}'s year at the movies";
        wrappedBanner.Description = $"{wrappedTitle.Text}. {wrappedDetail.Text}";
        SemanticProperties.SetDescription(wrappedDismiss, $"Dismiss {wrappedYear} Wrapped banner");
        choose.Description = $"Active circle: {groupName.Text}";
        members.Text = $"{Formats.Plural(group.Members.Count, "person", "people")} · a shared love of the big screen";
        if (!state.Sync.IsOnline) members.Text += " · Offline · Cached";
        var feedKey = state.FeedLoaded ? "empty" : !state.Sync.IsOnline || feedError.IsVisible ? "failed" : "loading";
        if (emptyFeedKey != feedKey)
        {
            emptyFeedKey = feedKey;
            feed.EmptyView = feedKey == "empty" ? Ui.EmptyState(Icons.Ticket, "The first ticket is yours", "Shared visits from this circle appear here.")
                : feedKey == "loading" ? Ui.EmptyState(Icons.Schedule, "Loading visits…", "Checking for shared visits.")
                : Ui.EmptyState(Icons.CloudOff, "Visits unavailable", "Reconnect or retry to see this circle’s visits.");
        }
        UpdateLoadMore(state);
        if (!ReferenceEquals(shown, state.Feed))
        {
            if (!switched && feed.ItemsSource is ObservableCollection<FeedItem> visits &&
                visits.Count < state.Feed.Count && visits.SequenceEqual(state.Feed.Take(visits.Count), ReferenceEqualityComparer.Instance))
            {
                foreach (var item in state.Feed.Skip(visits.Count)) visits.Add(item);
            }
            else feed.ItemsSource = new ObservableCollection<FeedItem>(state.Feed);
            shown = state.Feed;
        }
        wishlistStatus.IsVisible = showingWishlist;
        wishlistStatus.Text = Session.WishlistLoading ? "Loading wishlist…" :
            !state.Sync.IsOnline ? "Cached wishlist · Offline" :
            Session.WishlistError is not null ? "Cached wishlist · Couldn't refresh" :
            state.SharedWishlist.Pending.Count > 0 ? "Changes saved on this device · Waiting for confirmation" : "Explicitly shared by your circle";
        var wishlistKey = state.SharedWishlist.Loaded ? "empty" : !state.Sync.IsOnline || feedError.IsVisible ? "failed" : "loading";
        if (emptyWishlistKey != wishlistKey)
        {
            emptyWishlistKey = wishlistKey;
            wishlist.EmptyView = wishlistKey == "empty" ? Ui.EmptyState(Icons.Gift, "Your circle's wishlist", SharedWishlistData.EmptyText)
                : wishlistKey == "loading" ? Ui.EmptyState(Icons.Schedule, "Loading wishlist…", "Checking for shared movies.")
                : Ui.EmptyState(Icons.CloudOff, "Wishlist unavailable", "Reconnect or retry to see what this circle shared.");
        }
        wishlistMore.IsVisible = state.SharedWishlist.Cursor is not null;
        wishlistRetry.IsVisible = Session.WishlistError is not null;
        if (ReferenceEquals(shownWishlist, state.SharedWishlist)) return;
        shownWishlist = state.SharedWishlist;
        wishlist.ItemsSource = state.SharedWishlist.Items;
        if (switched)
        {
            if (state.Feed.Count > 0) feed.ScrollTo(0, position: ScrollToPosition.Start, animate: false);
            if (state.SharedWishlist.Items.Count > 0) wishlist.ScrollTo(0, position: ScrollToPosition.Start, animate: false);
        }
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
        Session.EndFeedBrowsing();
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
