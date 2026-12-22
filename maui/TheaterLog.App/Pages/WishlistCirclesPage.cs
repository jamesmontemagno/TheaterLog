using TheaterLog.App.Design;
using TheaterLog.App.Services;
using TheaterLog.Client;

namespace TheaterLog.App.Pages;

/// <summary>Modal sheet offered after saving a movie to the wishlist: pick which circles can see it.</summary>
internal sealed class WishlistCirclesPage : AppPage
{
    private readonly Movie movie;
    private readonly string? identityId;
    private readonly IReadOnlyList<CircleWishlistChoice> choices;
    private readonly CirclePicker picker = new() { AutomationId = "WishlistCircles" };
    private readonly Button share;
    private bool stale;

    internal static async Task ShowAsync(AppPage source, SessionHost host, Movie movie)
    {
        if (source.Window?.Page is not MainShell shell || shell.Navigation.ModalStack.Count != 0) return;
        var choices = await host.Session.WishlistCirclesAsync(movie.Id);
        if (choices.Count == 0 || choices.Any(c => c.Shared)) return;
        await shell.Navigation.PushModalAsync(new WishlistCirclesPage(host, movie, choices));
    }

    private WishlistCirclesPage(SessionHost host, Movie movie, IReadOnlyList<CircleWishlistChoice> choices)
        : base(host, "Share wishlist movie", showStatus: false)
    {
        this.movie = movie;
        this.choices = choices;
        identityId = host.State.IdentityId;
        Root.SafeAreaEdges = new SafeAreaEdges(SafeAreaRegions.Container);
        picker.SetOptions(choices.Select(c => new CirclePicker.Option(c.Group.Id, c.Label, null)).ToList());
        var active = host.State.Group;
        picker.Select(choices.Where(c => c.Group.Id == active?.Id).Select(c => c.Group.Id));
        picker.Changed += (_, _) => Update();
        share = Ui.Button("Share", ButtonKind.Filled, clicked: async (_, _) => await ShareAsync());
        share.AutomationId = "ShareWishlistCircles";
        var close = Ui.Button("Not now", ButtonKind.Text, clicked: async (_, _) => await Navigation.PopModalAsync());
        close.AutomationId = "SkipWishlistCircles";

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
                        Children =
                        {
                            StoreFailurePage.Badge(Icons.Gift),
                            Ui.Heading("Share with your circles?", TextRole.Display),
                            Ui.Secondary($"{movie.Title} is saved to your private wishlist. Choose which circles can see it too.", TextRole.BodyLarge)
                        }
                    },
                    Ui.Card(picker, new Thickness(0, 4)),
                    new VerticalStackLayout { Spacing = 8, Children = { share, close } }
                }
            }
        };
        Update();
    }

    protected override void Render(SessionState state)
    {
        // The picker shows the circles as they were when the sheet opened; any change means choosing again.
        stale |= state.IdentityId != identityId || choices.Count != state.Groups.Count || choices.Any(c =>
            !state.Groups.Any(g => DiaryMath.SharingSignature(g) == DiaryMath.SharingSignature(c.Group)));
        Update();
    }

    private void Update()
    {
        if (stale)
        {
            share.Text = "Your circles changed";
            share.IsEnabled = false;
            return;
        }
        var count = picker.Selected.Count;
        share.Text = count == 0 ? "Choose circles" : count == choices.Count && count > 1 ? "Share with all circles" : count == 1
            ? $"Share with {choices.First(c => c.Group.Id == picker.Selected[0]).Label}" : $"Share with {count} circles";
        share.IsEnabled = count > 0;
    }

    private async Task ShareAsync()
    {
        var chosen = choices.Where(c => picker.IsSelected(c.Group.Id)).Select(c => c.Group).ToList();
        if (chosen.Count == 0 || stale) return;
        if (!await Run(() => Session.ShareWishlistAsync(movie, chosen, choices.Select(c => c.Group).ToList()), share)) return;
        await Navigation.PopModalAsync();
    }
}
