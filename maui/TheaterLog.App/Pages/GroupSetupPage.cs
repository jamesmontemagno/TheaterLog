using TheaterLog.App.Design;
using TheaterLog.App.Services;
using TheaterLog.Client;

namespace TheaterLog.App.Pages;

/// <summary>Creates a circle or joins one with an invite code.</summary>
public sealed class GroupSetupPage : AppPage
{
    private readonly SegmentedControl mode = new("Create", "Join") { AutomationId = "GroupMode" };
    private readonly Label heading = Ui.Heading("Make a circle", TextRole.HeadlineMedium);
    private readonly Entry displayName = new() { Placeholder = "How friends will see you", MaxLength = ClientSession.MaxDisplayNameLength, AutomationId = "DisplayName" };
    private readonly Entry value = new() { MaxLength = ClientSession.MaxGroupNameLength, AutomationId = "GroupValue" };
    private readonly Field valueField;
    private readonly Button submit;

    public GroupSetupPage(SessionHost host) : base(host, "Your circle")
    {
        Shell.SetTabBarIsVisible(this, false);
        Root.SafeAreaEdges = new SafeAreaEdges(SafeAreaRegions.Container, SafeAreaRegions.Container, SafeAreaRegions.Container,
            SafeAreaRegions.Container | SafeAreaRegions.SoftInput);
        displayName.Keyboard = Keyboard.Create(KeyboardFlags.CapitalizeWord);
        valueField = new Field("Circle name", value);
        submit = Ui.Button("Create circle", ButtonKind.Filled, Icons.GroupAdd, async (_, _) => await Submit());
        submit.AutomationId = "SubmitGroup";
        mode.SelectionChanged += (_, _) =>
        {
            value.Text = string.Empty;
            UpdateMode();
        };
        displayName.TextChanged += (_, _) => Update();
        value.TextChanged += (_, _) => Update();
        value.Completed += async (_, _) => await Submit();
        Body = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(Theme.PagePadding, 16, Theme.PagePadding, 32),
                Spacing = 24,
                Children =
                {
                    StoreFailurePage.Badge(Icons.Groups),
                    heading,
                    mode,
                    new Field("Your display name", displayName),
                    valueField,
                    Ui.Secondary("You can belong to one circle at a time. Existing private visits stay private; only visits you choose to share are visible.", TextRole.BodyMedium),
                    submit
                }
            }
        };
        UpdateMode();
    }

    protected override void Render(SessionState state) => Update();

    private bool Joining => mode.SelectedIndex == 1;

    private void UpdateMode()
    {
        heading.Text = Joining ? "Join your people" : "Make a circle";
        submit.Text = Joining ? "Join circle" : "Create circle";
        valueField.Label = Joining ? "Invite code" : "Circle name";
        value.Placeholder = Joining ? "From the circle owner" : "Friday night regulars";
        value.MaxLength = Joining ? 64 : ClientSession.MaxGroupNameLength;
        value.Keyboard = Joining ? Keyboard.Create(KeyboardFlags.CapitalizeCharacter) : Keyboard.Create(KeyboardFlags.CapitalizeWord);
        Update();
    }

    private void Update() =>
        submit.IsEnabled = State.Status == AccountStatus.Active && !State.IsDemo && State.Group is null &&
            !string.IsNullOrWhiteSpace(displayName.Text) && !string.IsNullOrWhiteSpace(value.Text);

    private async Task Submit()
    {
        if (!submit.IsEnabled) return;
        var name = displayName.Text!.Trim();
        var text = value.Text!.Trim();
        var joining = Joining;
        if (!await Run(() => joining ? Session.JoinGroupAsync(text, name) : Session.CreateGroupAsync(text, name), submit,
                joining ? "Joining…" : "Creating…")) return;
        await Nav.Back();
        if (Shell.Current?.CurrentPage is AppPage page)
        {
            page.Toast(joining ? "Welcome to the circle" : "Your circle is ready");
            // Circle handles its own appearance check; Settings needs the same final setup step.
            if (page is SettingsPage) await PushIntroPage.TryShowAsync(page, Host);
        }
    }
}
