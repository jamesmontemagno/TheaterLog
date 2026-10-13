namespace TheaterLog.App;

internal sealed class SettingsPage : ClientPage
{
    private readonly Label recovery = new() { IsVisible = false, AutomationId = "RecoveryCode" };
    private readonly Label invite = new() { IsVisible = false, AutomationId = "InviteCode" };

    public SettingsPage(ClientUi ui) : base(ui, "Settings")
    {
        Form(Ui.Heading("Keep your diary safe"),
            Ui.Note("Save your recovery code somewhere private. It restores server-synced data, not unsaved visits on a lost phone. There is no email reset."),
            Ui.Action("Reveal recovery code", "RevealRecovery", () => RunAsync(async () =>
            {
                if (!await DisplayAlertAsync("Private recovery code", "Anyone with this code can recover your diary. Only reveal it in private.", "Reveal", "Cancel")) return;
                recovery.Text = Session.Identity?.RecoveryCode;
                recovery.IsVisible = true;
            })),
            recovery,
            Ui.Action("Reveal circle invite", "RevealInvite", () => RunAsync(() =>
            {
                invite.Text = Session.State.Group?.JoinCode ?? "No active invite is available. Only the circle owner receives the invite code.";
                invite.IsVisible = true;
                return Task.CompletedTask;
            })),
            invite,
            Ui.Note("This Android release supports setup/recovery, movie search, logging, diary, and a circle feed. Full offline sync, editing/deleting visits, wishlist, export, movie statistics, and group administration remain planned."),
            Ui.Note("Movie information and artwork provided by The Movie Database (TMDB). This product is not endorsed or certified by TMDB."),
            Ui.Note("Icons by Font Awesome Free 6.7.2. The font is licensed under SIL OFL 1.1; its license is included with the app."),
            Ui.Action("About TMDB", "TmdbAttribution", () => RunAsync(async () =>
                await Launcher.Default.OpenAsync(new Uri("https://www.themoviedb.org/")))));
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        // Do not leave recovery or invitation codes in a hidden navigation page.
        foreach (var label in new[] { recovery, invite })
        {
            label.Text = "";
            label.IsVisible = false;
        }
    }

}
