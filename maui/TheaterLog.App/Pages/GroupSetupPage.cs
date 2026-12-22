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
    private readonly Label explanation = Ui.Secondary(null, TextRole.BodyMedium);
    private readonly string? identity;

    public GroupSetupPage(SessionHost host) : this(host, null) { }

    public GroupSetupPage(SessionHost host, string? inviteCode) : base(host, "Your circle")
    {
        identity = State.IdentityId;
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
            if (inviteCode is not null)
            {
                mode.SelectedIndex = 1;
                value.Text = inviteCode;
            }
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
                    explanation,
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

    private void Update()
    {
        explanation.Text = State.Groups.Count >= 5 ? "5 of 5 circles. Leave one before adding another." :
            "This will become your active circle. New visits default to sharing here; you can switch sharing off. Existing visits won’t move. Up to 20 people per circle.";
        submit.IsEnabled = State.IdentityId == identity && State.CanAddCircle &&
            !string.IsNullOrWhiteSpace(displayName.Text) && !string.IsNullOrWhiteSpace(value.Text);
    }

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
            if (page is ManageCirclesPage) await PushIntroPage.TryShowAsync(page, Host);
        }
    }
}
