using Microsoft.Maui.Controls.Shapes;
using TheaterLog.App.Design;
using TheaterLog.App.Services;
using TheaterLog.Client;

namespace TheaterLog.App.Pages;

public sealed class WelcomePage : AppPage
{
    private readonly AppNavigator navigator;
    private readonly Button start;
    private readonly Button recover;

    internal bool CanRefreshAppearance => start.IsEnabled;

    public WelcomePage(SessionHost host, AppNavigator navigator) : base(host, "Welcome", showStatus: false)
    {
        this.navigator = navigator;
        NavigationPage.SetHasNavigationBar(this, false);
        start = Ui.Button("Start my diary", ButtonKind.Filled, Icons.Ticket, async (_, _) => await Start());
        start.AutomationId = "CreateIdentity";
        recover = Ui.Button("I have a recovery code", ButtonKind.Outlined, Icons.Key,
            async (_, _) => await Navigation.PushAsync(new RecoverPage(host, navigator)));
        recover.AutomationId = "RecoverIdentity";

        var glow = new Ellipse
        {
            WidthRequest = 220,
            HeightRequest = 220,
            Fill = new RadialGradientBrush([new GradientStop(Palette.Gold.WithAlpha(0.22f), 0), new GradientStop(Colors.Transparent, 1)])
        };
        var ticket = Icons.Glyph(Icons.Ticket, Palette.Gold, 96, filled: true);
        ticket.Rotation = -18;
        var title = Ui.Text("Keep the\nbig-screen feeling.", TextRole.Display);
        SemanticProperties.SetHeadingLevel(title, SemanticHeadingLevel.Level1);
        title.AutomationId = "WelcomeTitle";

        Body = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(28, 24, 28, 32),
                Spacing = 24,
                Children =
                {
                    new Grid { HeightRequest = 240, Children = { glow, ticket } },
                    title,
                    Ui.Secondary("Your cinema diary. Your people.\nLog the nights that stay with you, and see what your circle thinks.", TextRole.BodyLarge),
                    new VerticalStackLayout { Spacing = 12, Children = { start, recover } },
                    Ui.Secondary("No email, password, or tracking profile. Your recovery code is the only way back into your identity. Create or join a private circle after saving it.", TextRole.BodySmall),
                    Ui.Attribution()
                }
            }
        };
    }

    private Task Start() => Run(async () =>
    {
        recover.IsEnabled = false;
        try
        {
            navigator.ShowRecoveryCode(await Session.AuthenticateAsync());
        }
        finally
        {
            recover.IsEnabled = true;
        }
    }, start, "Creating your diary…");
}

/// <summary>
/// Restores an identity from a recovery code. The recovery code is rotated and a different identity moves the current
/// diary aside, so it asks for explicit confirmation.
/// </summary>
public sealed class RecoverPage : AppPage
{
    private readonly AppNavigator navigator;
    private readonly Entry code = new()
    {
        Placeholder = "Paste your recovery code",
        IsPassword = true,
        IsSpellCheckEnabled = false,
        IsTextPredictionEnabled = false,
        Keyboard = Keyboard.Plain,
        AutomationId = "RecoveryCodeInput"
    };
    private readonly Switch confirmed = new() { AutomationId = "RecoveryConfirmed" };
    private readonly Button submit;
    private readonly View export;

    public RecoverPage(SessionHost host, AppNavigator navigator) : base(host, "Recover identity")
    {
        this.navigator = navigator;
        var reveal = Ui.IconButton(Icons.Visibility, "Show recovery code");
        reveal.Clicked += (_, _) =>
        {
            code.IsPassword = !code.IsPassword;
            reveal.Source = Icons.Source(code.IsPassword ? Icons.Visibility : Icons.VisibilityOff, Palette.OnSurfaceVariant);
            SemanticProperties.SetDescription(reveal, code.IsPassword ? "Show recovery code" : "Hide recovery code");
        };
        var input = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)] };
        input.Add(code, 0);
        input.Add(reveal, 1);

        submit = Ui.Button("Recover identity", ButtonKind.Filled, Icons.Restart, async (_, _) => await Recover());
        submit.AutomationId = "SubmitRecovery";
        export = Ui.ActionItem("Export local diary first", "Share a JSON copy of this device’s diary", Icons.Download,
            async (_, _) => await Run(() => DeviceServices.ShareExportAsync(Session.Export())));
        code.TextChanged += (_, _) => Update();
        confirmed.Toggled += (_, _) => Update();

        Body = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(Theme.PagePadding, 16, Theme.PagePadding, 32),
                Spacing = 24,
                Children =
                {
                    new Field("Recovery code", input),
                    Ui.Card(new VerticalStackLayout
                    {
                        Spacing = 12,
                        Children =
                        {
                            Ui.Text("Recovering this diary’s identity keeps its visits and unsynced changes on this device and syncs them afterwards. Recovering a different identity moves the current diary to “Other diaries on this device”, where it stays private until you remove it.", TextRole.BodyMedium),
                            Ui.Text("Importing this recovery code deactivates the previous device credential for this identity. Other devices using it will no longer be able to sync until recovered again. The code you import will stop working immediately and will be replaced by a new recovery code. Save the new code before continuing.", TextRole.BodyMedium),
                            export.WithMargin(new Thickness(-16, 0)),
                            SwitchRow("I understand the old code and device credential will stop working", confirmed)
                        }
                    }),
                    submit
                }
            }
        };
    }

    protected override bool StripNavigates => false;

    protected override void Render(SessionState state)
    {
        export.IsVisible = state.IdentityId is not null || state.Diary.Count > 0;
        Update();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        if (Navigation.NavigationStack.LastOrDefault() != this) code.Text = "";
    }

    private void Update() => submit.IsEnabled = confirmed.IsToggled && !string.IsNullOrWhiteSpace(code.Text) && !Host.IsDemo;

    private Task Recover() => Run(async () =>
    {
        if (State.HasUnsyncedWork && !await Confirm("Unsynced changes",
            "This diary has unsynced visits or wishlist actions. Switching identities pauses them in this diary until you recover it. Continue?", "Continue")) return;
        var value = code.Text?.Trim() ?? "";
        var identity = await Session.AuthenticateAsync(value);
        code.Text = "";
        navigator.ShowRecoveryCode(identity);
    }, submit, "Recovering…");

    internal static Grid SwitchRow(string text, Switch toggle)
    {
        var row = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 16, MinimumHeightRequest = 48 };
        var label = Ui.Text(text, TextRole.BodyLarge);
        label.VerticalOptions = LayoutOptions.Center;
        row.Add(label, 0);
        row.Add(toggle, 1);
        SemanticProperties.SetDescription(toggle, text);
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) => { if (toggle.IsEnabled) toggle.IsToggled = !toggle.IsToggled; };
        label.GestureRecognizers.Add(tap);
        return row;
    }
}

/// <summary>
/// Shows the recovery code. After onboarding it must be acknowledged; from Settings it can be reviewed again because
/// Android keeps it in the Keystore-backed vault (iOS discards it after the first screen).
/// </summary>
public sealed class RecoveryCodePage : AppPage
{
    private readonly AppNavigator navigator;
    private readonly bool acknowledge;
    private readonly string code;
    private readonly Border codeCard;
    private readonly Label codeText;
    private readonly Button reveal;
    private IDisposable? protection;

    public RecoveryCodePage(SessionHost host, AppNavigator navigator) : this(host, navigator, host.Session.Identity, acknowledge: false) { }

    private RecoveryCodePage(SessionHost host, AppNavigator navigator, IdentityResult? identity, bool acknowledge)
        : base(host, "Save your recovery code", showStatus: !acknowledge)
    {
        this.navigator = navigator;
        this.acknowledge = acknowledge;
        code = identity?.RecoveryCode ?? "";
        if (acknowledge) NavigationPage.SetHasNavigationBar(this, false);

        codeText = Ui.Text(code, TextRole.TitleLarge);
        codeText.FontFamily = Fonts.Mono;
        codeText.HorizontalTextAlignment = TextAlignment.Center;
        codeText.AutomationId = "RecoveryCode";
        reveal = Ui.Button("Reveal recovery code", ButtonKind.Tonal, Icons.Visibility, (_, _) => Reveal());
        reveal.AutomationId = "RevealRecoveryCode";
        var copy = Ui.IconButton(Icons.Copy, "Copy recovery code", async (_, _) => await Run(() =>
        {
            if (!DeviceServices.CopySensitive("TheaterLog recovery code", code)) Toast("Recovery code copied. Clear your clipboard after saving it.");
            return Task.CompletedTask;
        }));
        copy.AutomationId = "CopyRecoveryCode";
        var codeRow = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 12 };
        codeRow.Add(codeText, 0);
        codeRow.Add(copy, 1);
        var codeContent = new VerticalStackLayout { Spacing = 16, Children = { codeRow } };
        if (!host.IsDemo)
        {
            Button? save = null;
            save = Ui.Button("Save to password manager", ButtonKind.Tonal, Icons.Key, async (_, _) => await Run(async () =>
            {
                var identityId = identity?.IdentityId;
                if (string.IsNullOrEmpty(identityId))
                    throw new InvalidOperationException("The diary identity is unavailable. Copy your recovery code and save it manually.");
                if (await DeviceServices.SavePasswordAsync($"TheaterLog recovery code · {identityId}", code))
                    Toast("Recovery code saved to your password manager.");
            }, save));
            save.AutomationId = "SaveRecoveryCodeToPasswordManager";
            codeContent.Add(save);
        }
        codeCard = Ui.Card(codeContent, new Thickness(16, 20), Palette.SurfaceHigh, 16);
        codeCard.IsVisible = false;

        var stack = new VerticalStackLayout
        {
            Padding = new Thickness(24, acknowledge ? 48 : 16, 24, 32),
            Spacing = 20,
            Children =
            {
                StoreFailurePage.Badge(Icons.Key),
                Ui.Heading("Your one way back.", TextRole.HeadlineLarge),
                Ui.Secondary(acknowledge
                    ? "Save this code in your password manager now. Recovery rotates your credentials and generates a new recovery code."
                    : "This code stays in this device's encrypted credential store so you can view it again. Recovery rotates your credentials and generates a new recovery code.", TextRole.BodyLarge),
                reveal,
                codeCard,
                Ui.Secondary("Keep it private. Anyone with this code can take over your identity. Avoid screenshots or shared clipboards.", TextRole.BodySmall)
            }
        };
        if (code.Length == 0)
        {
            reveal.IsEnabled = false;
            stack.Add(Ui.Text("No recovery code is stored on this device. Recover your identity to issue a new one.", TextRole.BodyMedium, Palette.Error));
        }
        if (acknowledge)
        {
            var saved = new Switch { AutomationId = "RecoveryAcknowledged" };
            var next = Ui.Button("Continue to TheaterLog", ButtonKind.Filled, Icons.ArrowForward, (_, _) => navigator.ShowMain());
            next.AutomationId = "ContinueToApp";
            next.IsEnabled = false;
            saved.Toggled += (_, e) => next.IsEnabled = e.Value;
            stack.Add(RecoverPage.SwitchRow("I saved my code somewhere safe", saved));
            stack.Add(next);
        }
        Body = new ScrollView { Content = stack };
    }

    internal static RecoveryCodePage ForOnboarding(SessionHost host, AppNavigator navigator, IdentityResult identity) =>
        new(host, navigator, identity, acknowledge: true);

    protected override bool OnBackButtonPressed() => acknowledge || base.OnBackButtonPressed();

    protected override void OnAppearing()
    {
        base.OnAppearing();
        protection ??= DeviceServices.ProtectScreen();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        protection?.Dispose();
        protection = null;
        if (!acknowledge) Hide();
    }

    private void Reveal()
    {
        codeCard.IsVisible = true;
        reveal.IsVisible = false;
        SemanticScreenReader.Default.Announce("Recovery code revealed");
    }

    private void Hide()
    {
        codeCard.IsVisible = false;
        reveal.IsVisible = true;
    }
}
