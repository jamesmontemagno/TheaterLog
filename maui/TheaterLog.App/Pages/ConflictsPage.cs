using TheaterLog.App.Design;
using TheaterLog.App.Services;
using TheaterLog.Client;

namespace TheaterLog.App.Pages;

/// <summary>Changes the server rejected or that collided with another device. Nothing is overwritten silently.</summary>
public sealed class ConflictsPage : AppPage
{
    private readonly VerticalStackLayout items = new() { Spacing = 20 };
    private readonly Button sync;
    private IReadOnlyList<DiaryEntry>? shown;

    public ConflictsPage(SessionHost host) : base(host, "Resolve changes")
    {
        sync = Ui.Button("Sync now", ButtonKind.Tonal, Icons.Refresh, async (_, _) => await Run(() => Session.SyncAsync(), sync, "Syncing…"));
        sync.HorizontalOptions = LayoutOptions.Start;
        Body = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(Theme.PagePadding, 16, Theme.PagePadding, 32),
                Spacing = 20,
                Children =
                {
                    Ui.Text("No changes are silently overwritten. Sync first to obtain the latest server copy, then decide what to keep. Keeping your work creates a private visit; a server deletion is never undone.", TextRole.BodyLarge),
                    sync,
                    items
                }
            }
        };
    }

    protected override bool StripNavigates => false;

    protected override void Render(SessionState state)
    {
        sync.IsEnabled = !state.Sync.IsSyncing && state.CanEdit;
        if (ReferenceEquals(shown, state.Attention)) return;
        shown = state.Attention;
        items.Clear();
        if (state.Attention.Count == 0)
        {
            items.Add(Ui.EmptyState(Icons.CloudDone, "All caught up", "Every change on this device has been resolved."));
            return;
        }
        foreach (var entry in state.Attention) items.Add(Item(state, entry));
    }

    private View Item(SessionState state, DiaryEntry entry)
    {
        var movie = state.Movies.TryGetValue(entry.Value.MovieId, out var known) ? known.Title : "Cinema visit";
        var deleted = entry.Value.Deleted;
        var stack = new VerticalStackLayout
        {
            Spacing = 10,
            Children =
            {
                Ui.Heading(movie, TextRole.TitleMedium, SemanticHeadingLevel.Level2),
                Ui.Text(entry.Message ?? "This visit changed on another device.", TextRole.BodyMedium)
            }
        };
        if (deleted) stack.Add(Ui.Secondary("Your change: delete this visit", TextRole.BodyMedium));
        else if (!string.IsNullOrWhiteSpace(entry.Value.Review)) stack.Add(Ui.Secondary($"Your review: {entry.Value.Review}", TextRole.BodyMedium).Lines(4));
        if (entry.Server is { } server)
        {
            var serverText = server.Deleted ? "Server copy: deleted" :
                $"Server copy: {Formats.Date(server.SeenDate)}{(server.RatingHalfStars is { } r ? " · " + DiaryMath.StarsText(r) : "")}";
            stack.Add(Ui.Secondary(serverText, TextRole.BodySmall));
        }
        var keep = Ui.Button("Keep my latest changes privately", ButtonKind.Filled, Icons.Lock);
        keep.Clicked += async (_, _) => await Resolve(entry, true, keep);
        keep.IsVisible = !deleted;
        var discard = Ui.Button("Use server copy / discard local changes", ButtonKind.DestructiveText, Icons.DeleteForever);
        discard.Clicked += async (_, _) => await Resolve(entry, false, discard);
        discard.HorizontalOptions = LayoutOptions.Start;
        keep.IsEnabled = discard.IsEnabled = !state.Sync.IsSyncing && state.CanEdit;
        stack.Add(keep);
        stack.Add(discard);
        return Ui.Card(stack);
    }

    private async Task Resolve(DiaryEntry entry, bool keepLocal, Button button)
    {
        if (!keepLocal && !await Confirm("Discard local changes?", "The server copy will replace what is on this device.", "Discard")) return;
        if (await Run(() => Session.ResolveAsync(entry.Id, keepLocal), button))
            Toast(keepLocal ? "Kept as a private visit" : "Using the server copy");
    }
}
