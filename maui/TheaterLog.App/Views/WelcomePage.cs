namespace TheaterLog.App;

internal sealed class StartupPage : ClientPage
{
    private readonly Action ready;
    private bool started;

    public StartupPage(ClientUi ui, Action ready) : base(ui, "TheaterLog")
    {
        this.ready = ready;
        Form(Ui.Heading("TheaterLog"), Ui.Note("Opening your private diary."),
            Ui.Action("Retry", "RetryStartup", StartAsync));
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (started) return;
        started = true;
        await StartAsync();
    }

    private Task StartAsync() => RunAsync(async () =>
    {
        await Session.InitializeAsync();
        ready();
    });
}

internal sealed class WelcomePage : ClientPage
{
    public WelcomePage(ClientUi ui, Action ready) : base(ui, "Welcome")
    {
        var recovery = new Entry { Placeholder = "Recovery code", IsPassword = true, AutomationId = "RecoveryCodeInput" };
        Form(Ui.Heading("Keep the movies. Keep the memories."),
            Ui.Note("A private diary for every viewing, with a circle of friends when you want to share. No email or password."),
            Ui.Action("Start my diary", "CreateIdentity", () => RunAsync(async () =>
            {
                await Session.AuthenticateAsync();
                ready();
            })),
            Ui.Note("Already have a synced diary? Recovery rotates your credentials and revokes the previous device."),
            recovery,
            Ui.Action("Recover my diary", "RecoverIdentity", () => RunAsync(async () =>
            {
                if (string.IsNullOrWhiteSpace(recovery.Text)) throw new ArgumentException("Enter your recovery code.");
                await Session.AuthenticateAsync(recovery.Text);
                ready();
            })),
            Ui.Note("Save your new recovery code in Settings. Only server-synced entries can be recovered. If a recovery response is lost, the current API cannot safely replay it; do not repeat recovery blindly."));
    }
}
