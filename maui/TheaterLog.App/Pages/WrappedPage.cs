using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Maui.Controls.Shapes;
using TheaterLog.App.Design;
using TheaterLog.App.Services;
using TheaterLog.Client;

namespace TheaterLog.App.Pages;

/// <summary>
/// Year in review ("Wrapped") for your diary or the active circle, told as full-screen story cards. Numbers count up,
/// month bars grow, posters pop in and rows slide in; the backdrop glows and confetti bursts on the first and last card.
/// Tap the right of a card or swipe left for the next one, tap the left or swipe right to go back. Motion is skipped when
/// Android's "Remove animations" setting is on. The share button saves the current card as an image.
/// </summary>
public sealed partial class WrappedPage : AppPage, IQueryAttributable
{
    private const int MaxRows = 5;
    private static readonly Color Accent = Color.FromArgb("#FFD166");
    private static readonly Color Soft = Colors.White.WithAlpha(0.82f);
    // Dark enough for white body text at 4.5:1 or better; the next card's colors fade in.
    private static readonly (Color Top, Color Bottom, Color Glow)[] Backdrops =
    [
        (Color.FromArgb("#120B2E"), Color.FromArgb("#4A1B7A"), Color.FromArgb("#FF5FA2")),
        (Color.FromArgb("#071E33"), Color.FromArgb("#0E5A7E"), Color.FromArgb("#3DDCFF")),
        (Color.FromArgb("#2A0A10"), Color.FromArgb("#7A1C2E"), Color.FromArgb("#FF8A5B")),
        (Color.FromArgb("#1F1403"), Color.FromArgb("#6B4A0C"), Color.FromArgb("#FFD166")),
        (Color.FromArgb("#0B2018"), Color.FromArgb("#1E5E43"), Color.FromArgb("#7CF29C")),
        (Color.FromArgb("#1A0E2A"), Color.FromArgb("#6A2459"), Color.FromArgb("#C77DFF")),
        (Color.FromArgb("#061A2B"), Color.FromArgb("#263F8C"), Color.FromArgb("#7AA2FF")),
        (Color.FromArgb("#2B0F05"), Color.FromArgb("#7C3410"), Color.FromArgb("#FFB347"))
    ];
    private static readonly string[] ConfettiGlyphs = ["🎬", "🍿", "⭐", "🎟️", "✨", "🎉"];

    private readonly Grid chromeTop = new() { Padding = new Thickness(16, 12, 8, 4), RowSpacing = 10 };
    private readonly Grid chromeBottom = new() { Padding = new Thickness(16, 8, 16, 16), ColumnSpacing = 12 };
    private readonly Grid stage = new() { IsClippedToBounds = true };
    private readonly BoxView backdrop = new();
    private readonly BoxView fader = new() { Opacity = 0, InputTransparent = true };
    private readonly Ellipse glowA = Glow(280), glowB = Glow(320);
    private readonly AbsoluteLayout confetti = new() { InputTransparent = true };
    private readonly ScrollView scroller = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Never };
    private readonly Grid progress = new() { ColumnSpacing = 4, HeightRequest = 4 };
    private readonly Label heading = Ui.Text(null, TextRole.TitleSmall, Colors.White).Lines(1);
    private readonly Button yearButton;
    private readonly Button musicButton;
    private readonly ImageButton share;
    private readonly Button previous;
    private readonly Button next;
    private readonly Label position = Ui.Text(null, TextRole.LabelMedium, Soft);
    private readonly Label watermark = Ui.Text(null, TextRole.LabelSmall, Colors.White.WithAlpha(0.6f));
    private WrappedKind kind = WrappedKind.Diary;
    private int year = WrappedPresentation.DefaultYear(DateTime.Now);
    private IReadOnlyList<WrappedSlide> slides = [];
    private int index;
    private string? loadedScope;
    private CancellationTokenSource? loading;
    private int generation;
    private bool visible;
    private bool musicMuted;
    private DateTime lastStep;
    private bool pendingBurst;
    private (int Generation, List<Entrance> Entrances)? pendingPlay;

    public WrappedPage(SessionHost host) : base(host, "Year in review", showStatus: false)
    {
        Shell.SetNavBarIsVisible(this, false);
        Shell.SetTabBarIsVisible(this, false);
        BackgroundColor = Backdrops[0].Top;

        yearButton = Ui.Button("", ButtonKind.Outlined, Icons.ExpandMore, async (_, _) => await ChooseYearAsync());
        yearButton.TextColor = Colors.White;
        yearButton.BorderColor = Colors.White.WithAlpha(0.5f);
        yearButton.HeightRequest = yearButton.MinimumHeightRequest = 40;
        yearButton.AutomationId = "WrappedYear";
        musicButton = Ui.Button("♫", ButtonKind.Text, clicked: (_, _) => ToggleMusic());
        musicButton.TextColor = Colors.White;
        musicButton.WidthRequest = 40;
        musicButton.MinimumWidthRequest = 40;
        musicButton.AutomationId = "WrappedMusic";
        SemanticProperties.SetDescription(musicButton, "Mute music");
        share = Ui.IconButton(Icons.Share, "Share this card", async (_, _) => await Run(ShareAsync), Colors.White);
        share.AutomationId = "ShareWrapped";
        var close = Ui.IconButton(Icons.Close, "Close year in review", async (_, _) => await Nav.Back(), Colors.White);
        close.AutomationId = "CloseWrapped";
        var bar = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto)], ColumnSpacing = 4 };
        bar.Add(heading, 0);
        bar.Add(yearButton, 1);
        bar.Add(musicButton, 2);
        bar.Add(share, 3);
        bar.Add(close, 4);
        heading.VerticalOptions = LayoutOptions.Center;
        SemanticProperties.SetHeadingLevel(heading, SemanticHeadingLevel.Level1);
        chromeTop.RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto)];
        progress.Margin = new Thickness(0, 0, 8, 0);
        AutomationProperties.SetIsInAccessibleTree(progress, false);
        chromeTop.Add(progress, 0, 0);
        chromeTop.Add(bar, 0, 1);

        previous = Ui.Button("Back", ButtonKind.Text, Icons.ArrowBack, (_, _) => Step(-1));
        previous.TextColor = Colors.White;
        previous.AutomationId = "WrappedPrevious";
        next = Ui.Button("Next", ButtonKind.Filled, Icons.ArrowForward, async (_, _) =>
        {
            if (index >= slides.Count - 1) await Nav.Back();
            else Step(1);
        });
        next.AutomationId = "WrappedNext";
        chromeBottom.ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)];
        position.HorizontalOptions = LayoutOptions.Center;
        position.VerticalOptions = LayoutOptions.Center;
        chromeBottom.Add(previous, 0);
        chromeBottom.Add(position, 1);
        chromeBottom.Add(next, 2);

        glowA.HorizontalOptions = LayoutOptions.End;
        glowA.VerticalOptions = LayoutOptions.Start;
        glowA.Margin = new Thickness(0, -120, -110, 0);
        glowB.HorizontalOptions = LayoutOptions.Start;
        glowB.VerticalOptions = LayoutOptions.End;
        glowB.Margin = new Thickness(-140, 0, 0, -120);
        watermark.HorizontalOptions = LayoutOptions.Center;
        watermark.VerticalOptions = LayoutOptions.End;
        watermark.Margin = new Thickness(0, 0, 0, 8);
        AutomationProperties.SetIsInAccessibleTree(watermark, false);
        foreach (var decoration in new View[] { backdrop, fader, glowA, glowB, confetti }) AutomationProperties.SetIsInAccessibleTree(decoration, false);
        stage.Children.Add(backdrop);
        stage.Children.Add(fader);
        stage.Children.Add(glowA);
        stage.Children.Add(glowB);
        stage.Children.Add(scroller);
        stage.Children.Add(watermark);
        stage.Children.Add(confetti);
        Gestures(stage);
        Gestures(scroller);
        stage.SizeChanged += (_, _) => { if (pendingBurst && visible) Burst(); };

        var root = new Grid { RowDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)] };
        root.Add(chromeTop, 0, 0);
        root.Add(stage, 0, 1);
        root.Add(chromeBottom, 0, 2);
        Body = root;
        ApplyBackdrop(0, animate: false);
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("kind", out var value) && value is WrappedKind requested) kind = requested;
        year = WrappedPresentation.DefaultYear(DateTime.Now);
        if (kind == WrappedKind.Diary)
        {
            // Open on the latest year you logged anything, if this year has nothing yet.
            var logged = State.Diary.Where(e => !e.Value.Deleted)
                .Select(e => TimeZoneInfo.ConvertTime(e.Value.SeenDate, TimeZoneInfo.Local).Year).ToHashSet();
            if (!logged.Contains(year)) year = logged.Where(y => y < year).DefaultIfEmpty(year).Max();
        }
        loadedScope = null;
        _ = LoadAsync();
    }

    protected override void OnAppearing()
    {
        visible = true;
        base.OnAppearing();
        App.Backgrounded += OnBackgrounded;
        App.Foregrounded += OnForegrounded;
        OnForegrounded();
        StartDrift();
        if (pendingPlay is { } play)
        {
            pendingPlay = null;
            Play(play.Generation, play.Entrances);
        }
        if (pendingBurst) Burst();
        // Closing while a circle's year was loading cancelled it; start again if the page comes back.
        if (slides.Count == 0 && loadedScope is not null && loading?.IsCancellationRequested == true)
        {
            loadedScope = null;
            _ = LoadAsync();
        }
    }

    protected override void OnDisappearing()
    {
        visible = false;
        App.Backgrounded -= OnBackgrounded;
        App.Foregrounded -= OnForegrounded;
        DeviceServices.StopWrappedMusic();
        loading?.Cancel();
        this.AbortAnimation("drift");
        base.OnDisappearing();
    }

    protected override void Render(SessionState state)
    {
        // A different active circle (switched from a notification, or left) gets its own year.
        if (kind == WrappedKind.Circle && loadedScope is not null && loadedScope != CircleMatchPresentation.Scope(state))
        {
            loadedScope = null;
            _ = LoadAsync();
        }
    }

    private static bool ReduceMotion => DeviceServices.ReduceMotion;

    private void OnBackgrounded() => DeviceServices.StopWrappedMusic();

    private void OnForegrounded()
    {
        if (!visible || !App.IsForeground || musicMuted) return;
        try { DeviceServices.StartWrappedMusic(); }
        catch (Exception error) { _ = ShowError(error); }
    }

    private void ToggleMusic()
    {
        try
        {
            if (visible && App.IsForeground)
            {
                if (musicMuted) DeviceServices.StartWrappedMusic();
                else DeviceServices.SetWrappedMusicMuted(true);
            }
            musicMuted = !musicMuted;
            musicButton.Text = musicMuted ? "🔇" : "♫";
            SemanticProperties.SetDescription(musicButton, musicMuted ? "Unmute music" : "Mute music");
        }
        catch (Exception error) { _ = ShowError(error); }
    }

    private async Task LoadAsync(bool refresh = false)
    {
        loading?.Cancel();
        var cancel = loading = new CancellationTokenSource();
        var state = State;
        var name = state.Group is { } group ? state.CircleLabel(group) : null;
        Title = kind == WrappedKind.Diary ? $"Your {year} Wrapped" : $"{name ?? "Your circle"} · {year} Wrapped";
        heading.Text = Title;
        watermark.Text = $"TheaterLog · {Title}";
        yearButton.Text = year.ToString(CultureInfo.InvariantCulture);
        SemanticProperties.SetDescription(yearButton, $"Year: {year}. Choose another year");
        if (kind == WrappedKind.Diary)
        {
            loadedScope = state.IdentityId;
            var wrapped = WrappedPresentation.Diary(state.Diary, state.Movies, year, TimeZoneInfo.Local);
            Show(WrappedPresentation.Slides(wrapped, WrappedKind.Diary, TimeZoneInfo.Local));
            return;
        }
        var scope = CircleMatchPresentation.Scope(state);
        loadedScope = scope;
        WrappedSlide[] noCircle = [new("noCircle", "Year in review", "Choose a circle first", "Pick an active circle to see the year you shared.", [])];
        if (state.Group is null)
        {
            Show(noCircle);
            return;
        }
        var summary = Host.WrappedCache.Get(scope, year);
        if (summary is not null && !refresh)
        {
            ShowRefreshChoice();
            return;
        }
        ShowLoading();
        try
        {
            summary = await Session.CircleWrappedAsync(year, WrappedPresentation.OffsetMinutes(year, TimeZoneInfo.Local), cancel.Token);
            if (summary is null)
            {
                if (!cancel.IsCancellationRequested)
                {
                    Host.WrappedCache.SetScope("");
                    Show(noCircle);
                }
                return;
            }
            if (cancel.IsCancellationRequested || scope != CircleMatchPresentation.Scope(State)) return;
            Host.WrappedCache.Store(scope, year, summary);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception error)
        {
            if (cancel.IsCancellationRequested) return;
            ShowFailure(error);
            return;
        }
        if (summary is null || cancel.IsCancellationRequested || loadedScope != CircleMatchPresentation.Scope(State)) return;
        Show(WrappedPresentation.Slides(summary, WrappedKind.Circle, TimeZoneInfo.Local, name, state.IdentityId));
    }

    private void ShowCached()
    {
        var state = State;
        var scope = CircleMatchPresentation.Scope(state);
        if (scope != loadedScope || state.Group is null || Host.WrappedCache.Get(scope, year) is not { } summary)
        {
            _ = LoadAsync();
            return;
        }
        Show(WrappedPresentation.Slides(summary, WrappedKind.Circle, TimeZoneInfo.Local, state.CircleLabel(state.Group), state.IdentityId));
    }

    private async Task ChooseYearAsync()
    {
        var now = DateTime.Now;
        var years = kind == WrappedKind.Diary
            ? WrappedPresentation.DiaryYears(State.Diary, TimeZoneInfo.Local, now)
            : WrappedPresentation.CircleYearChoices(now);
        var labels = years.Select(y => y.ToString(CultureInfo.InvariantCulture)).ToArray();
        var choice = await DisplayActionSheetAsync("Year in review", "Cancel", null, labels);
        var selected = Array.IndexOf(labels, choice);
        if (selected < 0 || years[selected] == year || !visible) return;
        year = years[selected];
        await LoadAsync();
    }

    private void Show(IReadOnlyList<WrappedSlide> next)
    {
        slides = next;
        index = 0;
        progress.Children.Clear();
        progress.ColumnDefinitions.Clear();
        progress.IsVisible = slides.Count > 1;
        for (var i = 0; i < slides.Count; i++)
        {
            progress.ColumnDefinitions.Add(new(GridLength.Star));
            var track = new Grid { HeightRequest = 4 };
            track.Add(new BoxView { Color = Colors.White.WithAlpha(0.3f), CornerRadius = 2 });
            track.Add(new BoxView { Color = Colors.White, CornerRadius = 2, AnchorX = 0, ScaleX = 0 });
            progress.Add(track, i);
        }
        share.IsVisible = slides.Any(s => s.Id is not ("empty" or "noCircle"));
        ShowSlide(animate: true);
    }

    private void ShowLoading()
    {
        slides = [];
        progress.IsVisible = false;
        share.IsVisible = false;
        previous.IsVisible = next.IsVisible = false;
        position.Text = null;
        var spinner = new ActivityIndicator { IsRunning = true, Color = Accent, WidthRequest = 48, HeightRequest = 48, HorizontalOptions = LayoutOptions.Start };
        Present(Centered(Big("🎞️", 56), Headline("Rolling the credits…", 32),
            Caption("Adding up everything your circle shared this year."), spinner), "Loading your circle’s year in review", 0);
    }

    private void ShowRefreshChoice()
    {
        slides = [];
        progress.IsVisible = false;
        share.IsVisible = false;
        previous.IsVisible = next.IsVisible = false;
        position.Text = null;
        var refresh = Ui.Button("Refresh", ButtonKind.Filled, Icons.Refresh, async (_, _) => await LoadAsync(refresh: true));
        refresh.AutomationId = "RefreshWrapped";
        refresh.HorizontalOptions = LayoutOptions.Center;
        var cached = Ui.Button("View previous", ButtonKind.Text, clicked: (_, _) => ShowCached());
        cached.TextColor = Colors.White;
        cached.AutomationId = "UseCachedWrapped";
        cached.HorizontalOptions = LayoutOptions.Center;
        Present(Centered(Big("🎞️", 56), Headline("Refresh your Wrapped?", 32),
            Caption("Your circle may have shared more since you last looked."), refresh, cached),
            "Refresh your Wrapped? Your circle may have shared more since you last looked.", 0);
    }

    private void ShowFailure(Exception error)
    {
        slides = [];
        progress.IsVisible = false;
        share.IsVisible = false;
        previous.IsVisible = next.IsVisible = false;
        position.Text = null;
        var offline = !State.Sync.IsOnline || error is HttpRequestException;
        var retry = Ui.Button("Try again", ButtonKind.Filled, Icons.Refresh, async (_, _) => await LoadAsync(refresh: true));
        retry.AutomationId = "RetryWrapped";
        retry.HorizontalOptions = LayoutOptions.Center;
        var title = offline ? "You’re offline" : "Couldn’t load this year";
        var detail = offline ? "Connect to the internet to see your circle’s year in review." : ClientSession.Describe(error);
        var contents = Centered(Big(offline ? "📡" : "🎞️", 56), Headline(title, 32), Caption(detail), retry);
        if (Host.WrappedCache.Get(CircleMatchPresentation.Scope(State), year) is not null)
        {
            var cached = Ui.Button("View previous", ButtonKind.Text, clicked: (_, _) => ShowCached());
            cached.TextColor = Colors.White;
            cached.AutomationId = "UseCachedWrapped";
            cached.HorizontalOptions = LayoutOptions.Center;
            contents.Children.Add(cached);
        }
        Present(contents, $"{title}. {detail}", 2);
    }

    private void Step(int delta)
    {
        // A tap can reach both a card and the stage behind it; count it once.
        var now = DateTime.UtcNow;
        if (now - lastStep < TimeSpan.FromMilliseconds(250)) return;
        lastStep = now;
        var target = index + delta;
        if (target < 0 || target >= slides.Count) return;
        index = target;
        ShowSlide(animate: true);
    }

    private void ShowSlide(bool animate)
    {
        if (slides.Count == 0) return;
        var slide = slides[index];
        previous.IsVisible = slides.Count > 1;
        previous.IsEnabled = index > 0;
        next.IsVisible = true;
        next.Text = index == slides.Count - 1 ? "Done" : "Next";
        position.Text = slides.Count > 1 ? $"{index + 1} of {slides.Count}" : null;
        for (var i = 0; i < progress.Children.Count; i++)
        {
            if (progress.Children[i] is not Grid { Children: [_, BoxView fill] }) continue;
            fill.CancelAnimations();
            fill.ScaleX = i < index ? 1 : 0;
            if (i == index)
            {
                if (ReduceMotion || !animate) fill.ScaleX = 1;
                else _ = fill.ScaleXToAsync(1, 450, Easing.CubicOut);
            }
        }
        var entrances = new List<Entrance>();
        var view = Build(slide, entrances);
        Present(view, slide.Description, index, entrances);
        if (slide.Id is "intro" or "outro") Burst();
    }

    private void Present(View content, string description, int backdropIndex, List<Entrance>? entrances = null)
    {
        var current = ++generation;
        Gestures(content);
        ApplyBackdrop(backdropIndex, animate: !ReduceMotion);
        scroller.Content = content;
        if (scroller.Handler is not null) _ = scroller.ScrollToAsync(0, 0, false);
        SemanticScreenReader.Default.Announce(description);
        pendingPlay = null;
        if (entrances is null || ReduceMotion) return;
        foreach (var entrance in entrances) entrance.Prepare();
        // The first card waits for the page to finish opening so its entrance is seen.
        if (visible) Play(current, entrances);
        else pendingPlay = (current, entrances);
    }

    private void Play(int current, List<Entrance> entrances)
    {
        foreach (var entrance in entrances) _ = entrance.PlayAsync(() => current == generation);
    }

    private void Gestures(View view)
    {
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, e) =>
        {
            var x = e.GetPosition(stage)?.X ?? stage.Width;
            Step(x < stage.Width / 3 ? -1 : 1);
        };
        view.GestureRecognizers.Add(tap);
        var forward = new SwipeGestureRecognizer { Direction = SwipeDirection.Left };
        forward.Swiped += (_, _) => Step(1);
        view.GestureRecognizers.Add(forward);
        var back = new SwipeGestureRecognizer { Direction = SwipeDirection.Right };
        back.Swiped += (_, _) => Step(-1);
        view.GestureRecognizers.Add(back);
    }

    private View Build(WrappedSlide slide, List<Entrance> entrances)
    {
        var stack = new VerticalStackLayout { Padding = new Thickness(28, 28, 28, 48), Spacing = 14 };
        var delay = 0;
        void Add(View view, Motion motion, int step = 90)
        {
            stack.Add(view);
            entrances.Add(new(view, delay, motion));
            delay += step;
        }

        var hero = slide.Id is "topRated" or "mostWatched" or "moments" ? slide.Rows.FirstOrDefault()?.Movie : null;
        var emoji = slide.Id switch
        {
            "intro" => "🎬",
            "places" => "📍",
            "members" => "👑",
            "genres" => "🎭",
            "feelings" => "💛",
            "chatter" => "💬",
            "outro" => "🎉",
            "empty" or "noCircle" => "🎞️",
            _ => null
        };
        if (hero is not null)
        {
            var poster = Artwork.Poster(hero, 120, 16);
            poster.HorizontalOptions = LayoutOptions.Start;
            poster.Shadow = new Shadow { Brush = Colors.Black, Opacity = 0.5f, Radius = 24, Offset = new Point(0, 10) };
            Add(poster, Motion.Pop, 160);
        }
        else if (emoji is not null) Add(Big(emoji, 64), Motion.Pop, 140);

        var eyebrow = Ui.Text(slide.Eyebrow.ToUpper(CultureInfo.CurrentCulture), TextRole.LabelLarge, Accent);
        eyebrow.CharacterSpacing = 1.5;
        Add(eyebrow, Motion.Rise);
        var headline = Headline(slide.Headline, slide.Id is "intro" or "months" or "places" or "chatter" ? 56 : 40);
        Add(headline, Motion.Pop, 120);
        if (slide.Id is "intro" or "places" or "chatter" && CountUp.TryCreate(headline, slide.Headline) is { } count)
            entrances.Add(new(headline, delay - 120, Motion.None, count));
        if (!string.IsNullOrWhiteSpace(slide.Caption)) Add(Caption(slide.Caption), Motion.Rise);

        if (slide.Months is { Count: 12 } months)
        {
            Add(Months(months, entrances, delay), Motion.None, 0);
            delay += 12 * 45;
        }
        var rows = slide.Rows.Skip(hero is null ? 0 : 1).Take(MaxRows).ToList();
        if (rows.Count > 0)
        {
            var list = new VerticalStackLayout { Spacing = 10, Margin = new Thickness(0, 8, 0, 0) };
            stack.Add(list);
            var rank = hero is null ? 1 : 2;
            foreach (var row in rows)
            {
                var view = Row(slide, row, rank++);
                list.Add(view);
                entrances.Add(new(view, delay, Motion.Slide));
                delay += 80;
            }
        }
        return stack;
    }

    private static View Row(WrappedSlide slide, WrappedRow row, int rank)
    {
        var grid = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)], ColumnSpacing = 14 };
        View lead;
        if (row.Movie is { } movie && slide.Id is "moments" or "chatter")
            lead = Artwork.Poster(movie, 40, 8);
        else if (slide.Id is "topRated" or "mostWatched" or "members" or "genres")
        {
            var number = Ui.Text(rank.ToString(CultureInfo.CurrentCulture), TextRole.TitleMedium, rank == 1 ? Colors.Black : Colors.White);
            number.HorizontalOptions = number.VerticalOptions = LayoutOptions.Center;
            lead = new Border
            {
                WidthRequest = 36, HeightRequest = 36, StrokeThickness = 0,
                BackgroundColor = rank == 1 ? Accent : Colors.White.WithAlpha(0.18f),
                StrokeShape = new RoundRectangle { CornerRadius = Themes.Radius(18) },
                Content = number
            };
        }
        else
        {
            var glyph = slide.Id switch
            {
                "places" => row.Detail.EndsWith("at home", StringComparison.Ordinal) ? "🛋️" : "🎟️",
                "feelings" => "✦",
                _ => "•"
            };
            lead = Ui.Text(glyph, TextRole.TitleLarge, Accent);
            lead.WidthRequest = 36;
            ((Label)lead).HorizontalTextAlignment = TextAlignment.Center;
        }
        lead.VerticalOptions = LayoutOptions.Center;
        grid.Add(lead, 0);
        grid.Add(new VerticalStackLayout
        {
            Spacing = 2,
            VerticalOptions = LayoutOptions.Center,
            Children = { Ui.Text(row.Title, TextRole.TitleMedium, Colors.White).Lines(2), Ui.Text(row.Detail, TextRole.BodyMedium, Soft).Lines(2) }
        }, 1);
        return grid;
    }

    private static View Months(IReadOnlyList<int> months, List<Entrance> entrances, int delay)
    {
        const double chart = 150;
        var max = Math.Max(1, months.Max());
        var grid = new Grid { ColumnSpacing = 6, HeightRequest = chart + 24, Margin = new Thickness(0, 12, 0, 0) };
        var names = CultureInfo.CurrentCulture.DateTimeFormat.AbbreviatedMonthNames;
        for (var i = 0; i < 12; i++)
        {
            grid.ColumnDefinitions.Add(new(GridLength.Star));
            var busiest = months[i] == max && months[i] > 0;
            var bar = new BoxView
            {
                Color = busiest ? Accent : Colors.White.WithAlpha(0.35f),
                CornerRadius = new CornerRadius(Themes.Radius(6), Themes.Radius(6), 0, 0),
                HeightRequest = Math.Max(4, chart * months[i] / max),
                VerticalOptions = LayoutOptions.End,
                AnchorY = 1
            };
            var label = Ui.Text(names[i].Length > 0 ? names[i][..1] : "", TextRole.LabelSmall, busiest ? Accent : Soft);
            label.HorizontalOptions = LayoutOptions.Center;
            var column = new Grid { RowDefinitions = [new(GridLength.Star), new(GridLength.Auto)], RowSpacing = 6 };
            column.Add(bar, 0, 0);
            column.Add(label, 0, 1);
            grid.Add(column, i);
            entrances.Add(new(bar, delay + i * 45, Motion.Grow));
        }
        AutomationProperties.SetIsInAccessibleTree(grid, false);
        return grid;
    }

    private void ApplyBackdrop(int position, bool animate)
    {
        var (top, bottom, glow) = Backdrops[position % Backdrops.Length];
        var brush = new LinearGradientBrush([new GradientStop(top, 0), new GradientStop(bottom, 1)], new Point(0, 0), new Point(0, 1));
        glowA.Fill = Radial(glow, 0.45f);
        glowB.Fill = Radial(Accent, 0.22f);
        this.AbortAnimation("backdrop");
        if (!animate)
        {
            backdrop.Background = brush;
            fader.Opacity = 0;
            chromeTop.BackgroundColor = BackgroundColor = top;
            chromeBottom.BackgroundColor = bottom;
            return;
        }
        var (fromTop, fromBottom) = (chromeTop.BackgroundColor ?? top, chromeBottom.BackgroundColor ?? bottom);
        fader.Background = brush;
        fader.Opacity = 0;
        new Animation(v =>
        {
            fader.Opacity = v;
            chromeTop.BackgroundColor = BackgroundColor = Blend(fromTop, top, v);
            chromeBottom.BackgroundColor = Blend(fromBottom, bottom, v);
        }).Commit(this, "backdrop", length: 380, easing: Easing.CubicInOut, finished: (_, _) =>
        {
            backdrop.Background = brush;
            fader.Opacity = 0;
            chromeTop.BackgroundColor = BackgroundColor = top;
            chromeBottom.BackgroundColor = bottom;
        });
    }

    private void StartDrift()
    {
        if (ReduceMotion) return;
        this.AbortAnimation("drift");
        new Animation(v =>
        {
            var wave = Math.Sin(v * Math.PI * 2);
            glowA.TranslationX = 36 * wave;
            glowA.TranslationY = 24 * Math.Cos(v * Math.PI * 2);
            glowB.TranslationX = -30 * wave;
            glowB.Scale = 1 + 0.08 * wave;
        }).Commit(this, "drift", length: 7000, easing: Easing.Linear, repeat: () => visible);
    }

    private void Burst()
    {
        confetti.Children.Clear();
        pendingBurst = false;
        if (ReduceMotion) return;
        if (stage.Width <= 0 || !visible)
        {
            pendingBurst = true;
            return;
        }
        var width = stage.Width;
        var height = stage.Height;
        for (var i = 0; i < 22; i++)
        {
            var piece = new Label
            {
                Text = ConfettiGlyphs[Random.Shared.Next(ConfettiGlyphs.Length)],
                FontSize = 18 + Random.Shared.Next(16),
                Opacity = 0.95
            };
            AbsoluteLayout.SetLayoutBounds(piece, new Rect(Random.Shared.NextDouble() * (width - 24), -48, AbsoluteLayout.AutoSize, AbsoluteLayout.AutoSize));
            confetti.Add(piece);
            var fall = height + 96;
            var drift = Random.Shared.Next(-60, 60);
            var length = (uint)(1800 + Random.Shared.Next(1400));
            _ = FallAsync(piece, drift, fall, length, Random.Shared.Next(500));
        }

        async Task FallAsync(Label piece, double drift, double fall, uint length, int start)
        {
            await Task.Delay(start);
            await Task.WhenAll(piece.TranslateToAsync(drift, fall, length, Easing.SinIn),
                piece.RotateToAsync(Random.Shared.Next(-300, 300), length));
            confetti.Remove(piece);
        }
    }

    private async Task ShareAsync()
    {
        if (slides.Count == 0) return;
        var slide = slides[index];
        confetti.Children.Clear();
        if (await stage.CaptureAsync() is not { } shot) throw new InvalidOperationException("Couldn’t capture this card. Try again.");
        await using var png = await shot.OpenReadAsync(ScreenshotFormat.Png);
        await DeviceServices.ShareImageAsync(png, $"theaterlog-wrapped-{year}-{slide.Id}.png", Title ?? "TheaterLog Wrapped");
    }

    private static Ellipse Glow(double size) => new()
    {
        WidthRequest = size, HeightRequest = size, InputTransparent = true
    };

    private static RadialGradientBrush Radial(Color color, float alpha) =>
        new([new GradientStop(color.WithAlpha(alpha), 0), new GradientStop(color.WithAlpha(0), 1)]);

    private static Color Blend(Color from, Color to, double t) => new(
        (float)(from.Red + (to.Red - from.Red) * t), (float)(from.Green + (to.Green - from.Green) * t),
        (float)(from.Blue + (to.Blue - from.Blue) * t));

    private static Label Big(string emoji, double size)
    {
        var label = new Label { Text = emoji, FontSize = size, HorizontalOptions = LayoutOptions.Start };
        AutomationProperties.SetIsInAccessibleTree(label, false);
        return label;
    }

    private static Label Headline(string text, double size)
    {
        var label = Ui.Text(text, TextRole.Display, Colors.White).Lines(4);
        label.FontSize = size;
        label.LineHeight = 1.05;
        return label;
    }

    private static Label Caption(string text) => Ui.Text(text, TextRole.TitleMedium, Soft);

    private static VerticalStackLayout Centered(params View[] children)
    {
        var stack = new VerticalStackLayout { Padding = new Thickness(28, 48), Spacing = 16 };
        foreach (var child in children) stack.Add(child);
        return stack;
    }

    private enum Motion { None, Rise, Pop, Slide, Grow }

    /// <summary>One element's entrance: it starts hidden or offset and animates in after <see cref="Delay"/> milliseconds.</summary>
    private sealed record Entrance(VisualElement View, int Delay, Motion Kind, CountUp? Count = null)
    {
        public void Prepare()
        {
            switch (Kind)
            {
                case Motion.Rise: View.Opacity = 0; View.TranslationY = 24; break;
                case Motion.Pop: View.Opacity = 0; View.Scale = 0.6; break;
                case Motion.Slide: View.Opacity = 0; View.TranslationX = 56; break;
                case Motion.Grow: View.ScaleY = 0; break;
            }
            Count?.Prepare();
        }

        public async Task PlayAsync(Func<bool> current)
        {
            await Task.Delay(Math.Max(0, Delay));
            if (!current()) return;
            switch (Kind)
            {
                case Motion.Rise:
                    await Task.WhenAll(View.FadeToAsync(1, 380, Easing.CubicOut), View.TranslateToAsync(0, 0, 420, Easing.CubicOut));
                    break;
                case Motion.Pop:
                    await Task.WhenAll(View.FadeToAsync(1, 250), View.ScaleToAsync(1, 560, Easing.SpringOut));
                    break;
                case Motion.Slide:
                    await Task.WhenAll(View.FadeToAsync(1, 320, Easing.CubicOut), View.TranslateToAsync(0, 0, 420, Easing.CubicOut));
                    break;
                case Motion.Grow:
                    await View.ScaleYToAsync(1, 520, Easing.SpringOut);
                    break;
            }
            Count?.Play();
        }
    }

    /// <summary>Counts a headline's leading number up from zero, keeping the rest of the text ("42 visits", "67% at the cinema").</summary>
    private sealed partial class CountUp(Label label, int target, string rest)
    {
        public static CountUp? TryCreate(Label label, string text)
        {
            var match = LeadingNumber().Match(text);
            if (!match.Success) return null;
            var digits = new string(match.Groups[1].Value.Where(char.IsAsciiDigit).ToArray());
            return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var target) && target > 1
                ? new CountUp(label, target, match.Groups[2].Value) : null;
        }

        public void Prepare() => label.Text = Format(0);

        public void Play() => new Animation(v => label.Text = Format((int)Math.Round(v)), 0, target)
            .Commit(label, "count", length: (uint)Math.Clamp(500 + target * 12, 700, 1400), easing: Easing.CubicOut,
                finished: (_, _) => label.Text = Format(target));

        private string Format(int value) => value.ToString("N0", CultureInfo.CurrentCulture) + rest;

        [GeneratedRegex(@"^(\d[\d.,\u00A0\u202F ]*\d|\d)(\D.*)$")]
        private static partial Regex LeadingNumber();
    }
}
