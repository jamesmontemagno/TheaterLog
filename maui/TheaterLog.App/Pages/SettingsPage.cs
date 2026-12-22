using TheaterLog.App.Design;
using TheaterLog.App.Services;
using TheaterLog.Client;

namespace TheaterLog.App.Pages;

/// <summary>Circle administration, sync and identity, privacy and about.</summary>
public abstract class SettingsSurface : AppPage
{
    protected readonly VerticalStackLayout stack = new()
    {
        Padding = new Thickness(Theme.PagePadding, 16, Theme.PagePadding, 40),
        Spacing = 28
    };
    protected string? shown;

    protected SettingsSurface(SessionHost host, string title) : base(host, title)
    {
        Body = new ScrollView { Content = stack };
    }

    protected async Task Destructive(string title, string message, Func<Task> work, string? done, string accept = "")
    {
        var identity = Session.Identity;
        if (!await Confirm(title, message, accept.Length > 0 ? accept : title) || Session.Identity != identity) return;
        if (await Run(work) && done is not null) Toast(done);
    }

    protected static T Enabled<T>(T view, bool enabled) where T : View
    {
        view.IsEnabled = enabled;
        view.Opacity = enabled ? 1 : 0.6;
        return view;
    }
}

public sealed partial class SettingsPage : SettingsSurface
{
    private readonly AppNavigator navigator;
    private readonly Label syncTitle = Ui.Text("Sync now");
    private readonly Label syncStatus = Ui.Secondary(null);
    private readonly PressableView syncAction;
    public SettingsPage(SessionHost host, AppNavigator navigator) : base(host, "Settings")
    {
        this.navigator = navigator;
        var row = new Grid
        {
            ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)],
            ColumnSpacing = 16, Padding = new Thickness(16, 12), MinimumHeightRequest = 56
        };
        row.Add(Icons.Glyph(Icons.Refresh, Palette.Gold));
        row.Add(new VerticalStackLayout { Spacing = 2, Children = { syncTitle, syncStatus } }, 1);
        syncAction = Ui.Pressable(row, "Sync now", async (_, _) => await Run(() => Session.SyncAsync()));
        syncAction.ActionAutomationId = "SyncNow";
    }

    protected override void Render(SessionState state)
    {
        syncTitle.Text = state.Sync.IsSyncing ? "Syncing…" : "Sync now";
        syncStatus.Text = LastSynced(state);
        syncAction.Description = $"{syncTitle.Text}. {syncStatus.Text}";
        Enabled(syncAction, state.CanEdit && !state.Sync.IsSyncing && !state.IsDemo);
        var signature = string.Join('|', state.Status, state.IdentityId, state.IsDemo,
            state.Group?.Id, state.PendingCount, state.AttentionCount,
            string.Join(',', state.OrphanedDiaries.Select(o => $"{o.IdentityId}:{o.Visits}:{o.Pending}")),
            state.PendingWishlistCount, string.Join(';', state.Groups.Select(g => $"{g.Id}:{state.CircleLabel(g)}:{g.OwnerId}")));
        if (signature == shown) return;
        shown = signature;
        if (syncAction.Parent is Layout previous) previous.Remove(syncAction);
        stack.Clear();
        if (state.IsDemo) stack.Add(DemoSection());
        var name = state.Group is { } active ? state.CircleLabel(active) : "No active circle";
        var manage = (PressableView)Ui.ActionItem("Manage Circles", $"{name} · {Formats.Plural(state.Groups.Count, "circle", "circles")}",
            Icons.Groups, async (_, _) => await Nav.Go(Routes.ManageCircles), chevron: true);
        manage.ActionAutomationId = "ManageCircles";
        stack.Add(Ui.Section("Circles", [manage]));
        stack.Add(SyncSection(state));
        if (state.OrphanedDiaries.Count > 0) stack.Add(OrphansSection(state));
        stack.Add(AppearanceSection());
        stack.Add(PrivacySection(state));
        stack.Add(AboutSection(state));
    }

    private View DemoSection() => Ui.Section("Demo mode",
    [
        Ui.ListItem("Sample movies and friends",
            "Logs and edits stay in memory and reset when the app restarts. No server or secure storage is used.", Icons.Slideshow, iconColor: Palette.Gold),
        Ui.ActionItem("Reset demo data", "Start over with the original sample diary", Icons.Restart, async (_, _) =>
        {
            if (await Run(() => Session.ResetDemoAsync())) Toast("Demo data reset");
        })
    ]);
}

public sealed class ManageCirclesPage(SessionHost host) : SettingsSurface(host, "Manage Circles")
{
    protected override void Render(SessionState state)
    {
        var key = string.Join('|', state.Status, state.IdentityId, state.CircleRevision, state.SupportsCircles,
            state.Sync.IsOnline, state.Sync.LastError, state.Sync.LastSyncedAt is null && state.Sync.IsSyncing,
            string.Join(';', state.Groups.Select(g => $"{g.Name}:{g.OwnerId}:{DiaryMath.SharingSignature(g)}")));
        if (key == shown) return;
        shown = key;
        stack.Clear();
        var rows = new List<View>();
        var count = state.Groups.Count;
        var error = state.Sync.LastError;
        if (!state.Sync.IsOnline || error is not null)
        {
            rows.Add(Ui.Secondary(!state.Sync.IsOnline ? "Offline · Showing circles saved on this device" : $"Couldn’t refresh. {error}"));
            rows.Add(Ui.ActionItem("Retry", null, Icons.Refresh, async (_, _) => await Run(() => Session.SyncAsync())));
        }
        else if (count == 0)
            rows.Add(Ui.Secondary(state.Sync.IsSyncing ? "Loading circles…" : "No circles yet. Your diary works on its own."));
        if (state.Group is null && count > 0)
            rows.Add(Ui.Secondary("Choose a circle and tap Make Active. Until then, new visits stay private."));
        foreach (var group in state.Groups)
        {
            var selected = group.MembershipId == state.Group?.MembershipId;
            var name = state.CircleLabel(group);
            var detail = $"{(group.OwnerId == state.IdentityId ? "Owner" : "Member")} · {Formats.Plural(group.Members.Count, "person", "people")}" +
                (selected ? " · Active" : "");
            var row = Ui.Pressable(Ui.ListItem(name, detail, Icons.Groups, selected
                ? Icons.Glyph(Icons.CheckCircle, Palette.Gold, filled: true) : Icons.Glyph(Icons.ChevronRight, Palette.OnSurfaceVariant)),
                $"{name}. {detail}", async (_, _) => await Nav.Go(Routes.CircleDetails, new ShellNavigationQueryParameters { ["target"] = group }));
            row.ActionAutomationId = $"ManageCircle{group.Id}";
            rows.Add(row);
        }
        var add = (PressableView)Ui.ActionItem("Create or join a circle", null, Icons.GroupAdd, async (_, _) => await Nav.Go(Routes.GroupSetup));
        add.ActionAutomationId = "AddCircle";
        rows.Add(Enabled(add, state.CanAddCircle));
        stack.Add(Ui.Section($"{count} of 5 circles", rows, state.IsDemo ? "Administration is unavailable in demo mode." :
            count >= 5 ? "You own or belong to five circles. Leave or delete one before creating or joining another." :
            !state.SupportsCircles && count > 0 ? "This server supports only one circle." : "Up to 20 people per circle."));
    }
}

public sealed partial class CircleDetailsPage(SessionHost host) : SettingsSurface(host, "Circle details"), IQueryAttributable
{
    private Group? target;

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("target", out var value)) target = value as Group;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        Host.Notifications.Changed += OnNotificationsChanged;
        _ = Host.Notifications.RefreshAsync();
    }

    protected override void OnDisappearing()
    {
        Host.Notifications.Changed -= OnNotificationsChanged;
        base.OnDisappearing();
    }

    private void OnNotificationsChanged(PushUiState state) => MainThread.BeginInvokeOnMainThread(Refresh);

    protected override void Render(SessionState state)
    {
        var group = state.Groups.FirstOrDefault(g => g.Id == target?.Id && g.MembershipId == target.MembershipId);
        var key = string.Join('|', state.Status, state.IdentityId, state.CircleRevision, group?.OwnerId, group?.JoinCode, DiaryMath.SharingSignature(group),
            group is null ? null : state.CircleLabel(group), state.Group?.MembershipId, group is null ? null : Host.Notifications.For(group));
        if (shown == key) return;
        shown = key;
        stack.Clear();
        if (group is null)
        {
            stack.Add(Ui.Secondary("Membership changed. Return to Manage Circles to review your circles."));
            return;
        }
        stack.Add(CircleSection(state, group));
        stack.Add(NotificationsSection(state, group));
        stack.Add(MembersSection(state, group));
    }

    private View NotificationsSection(SessionState state, Group group)
    {
        var settings = Host.Notifications.For(group);
        var enabled = state.CanEdit && !state.IsDemo && !settings.Busy;
        var logs = new Switch { IsToggled = settings.Logs, IsEnabled = enabled, AutomationId = "circleLogNotifications" };
        SemanticProperties.SetDescription(logs, "Notifications for new circle movie logs");
        logs.Toggled += async (_, args) => await Host.Notifications.SetAsync(
            args.Value, settings.Wishlist, settings.Replies, settings.Reactions, group);
        var wishlist = new Switch { IsToggled = settings.Wishlist, IsEnabled = enabled, AutomationId = "circleWishlistNotifications" };
        SemanticProperties.SetDescription(wishlist, "Notifications for circle wishlist additions");
        wishlist.Toggled += async (_, args) => await Host.Notifications.SetAsync(
            settings.Logs, args.Value, settings.Replies, settings.Reactions, group);
        var replies = new Switch { IsToggled = settings.Replies, IsEnabled = enabled, AutomationId = "circleReplyNotifications" };
        SemanticProperties.SetDescription(replies, "Notifications for new circle replies");
        replies.Toggled += async (_, args) => await Host.Notifications.SetAsync(
            settings.Logs, settings.Wishlist, args.Value, settings.Reactions, group);
        var reactions = new Switch { IsToggled = settings.Reactions, IsEnabled = enabled, AutomationId = "circleReactionNotifications" };
        SemanticProperties.SetDescription(reactions, "Notifications for reactions to your logs");
        reactions.Toggled += async (_, args) => await Host.Notifications.SetAsync(
            settings.Logs, settings.Wishlist, settings.Replies, args.Value, group);
        return Ui.Section("Circle notifications",
        [
            Ui.ListItem("New movie logs", null, Icons.Ticket, logs),
            Ui.ListItem("Wishlist additions", null, Icons.Schedule, wishlist),
            Ui.ListItem("New replies", null, Icons.Review, replies),
            Ui.ListItem("Reactions to your logs", null, Icons.Favorite, reactions),
            Ui.Secondary(settings.Status, TextRole.BodyMedium),
            Enabled(Ui.ActionItem("Retry notification setup", null, Icons.Refresh, async (_, _) =>
            {
                await Host.Notifications.InitializeAsync();
            }), !state.IsDemo && !settings.Busy),
            Ui.ActionItem("Open Android notification settings", null, Icons.CloudDone, (_, _) => AppInfo.Current.ShowSettingsUI())
        ], "Alerts are for this device and circle only and exclude your own activity. Names and movie titles can appear on your lock screen. Reviews and reply text stay in the app.");
    }

    private View CircleSection(SessionState state, Group group)
    {
        var demo = state.IsDemo;
        var owner = group.OwnerId == state.IdentityId;
        var label = state.CircleLabel(group);
        var rows = new List<View>
        {
            Ui.ListItem(label, group.MembershipId == state.Group?.MembershipId ? "Active circle" : "Inactive circle", Icons.Groups),
            Ui.ListItem("Your display name", group.Members.FirstOrDefault(m => m.IdentityId == state.IdentityId)?.DisplayName, Icons.Person),
            Ui.ListItem("People", group.Members.Count.ToString(System.Globalization.CultureInfo.CurrentCulture), Icons.Group),
            Ui.ListItem("Your role", owner ? "Owner" : "Member", owner ? Icons.Premium : Icons.Person)
        };
        if (group.MembershipId != state.Group?.MembershipId)
        {
            var select = Ui.Button("Make Active", ButtonKind.Filled, Icons.Check, async (_, _) =>
            {
                if (await Run(() => Session.SelectGroupAsync(group, state.CircleRevision)))
                    SemanticScreenReader.Default.Announce($"{label} is active");
            });
            select.AutomationId = "MakeCircleActive";
            rows.Add(Enabled(select, state.CanEdit));
        }
        var admin = state.CanEdit && !demo;
        if (owner)
        {
            rows.Add(Enabled(Ui.ActionItem("Rename circle", "Change the name everyone in the circle sees", Icons.Edit,
                async (_, _) => await Rename(group)), admin));
            if (group.JoinCode is { } code)
            {
                var codeLabel = Ui.Text(code, TextRole.TitleMedium, Palette.Gold);
                codeLabel.FontFamily = Fonts.Mono;
                var inviteActions = new HorizontalStackLayout { Spacing = 4 };
                inviteActions.Add(Enabled(Ui.IconButton(Icons.Copy, "Copy invite code", (_, _) =>
                {
                    if (State.Groups.Any(g => g.MembershipId == group.MembershipId && g.OwnerId == State.IdentityId && g.JoinCode == code))
                    {
                        if (!DeviceServices.CopySensitive("TheaterLog invite code", code)) Toast("Invite code copied.");
                    }
                }), admin));
                inviteActions.Add(Enabled(Ui.IconButton(Icons.Share, "Share invite link", async (_, _) =>
                {
                    if (State.Groups.Any(g => g.MembershipId == group.MembershipId && g.OwnerId == State.IdentityId && g.JoinCode == code))
                        await ShareInvite(group.Name, code);
                }), admin));
                rows.Add(Ui.ListItem("Invite code", null, Icons.Key, inviteActions));
                rows[^1] = WithSupportingView((Grid)rows[^1], codeLabel);
            }
            else
            {
                rows.Add(Ui.ListItem("Invites are disabled", "Rotate the invite code to let new people join", Icons.LinkOff));
            }
            rows.Add(Enabled(Ui.ActionItem("Rotate invite code", "The old code stops working", Icons.Autorenew,
                async (_, _) => await Destructive($"Rotate invite for {label}?", "The old code stops working.",
                    () => Session.SetInviteAsync(true, target: group), "New invite code ready", "Rotate")), admin));
            rows.Add(Enabled(Ui.ActionItem("Disable invites", null, Icons.LinkOff,
                async (_, _) => await Destructive($"Disable invites for {label}?", "New people won’t be able to join.",
                    () => Session.SetInviteAsync(false, target: group), "Invites disabled", "Disable")), admin && group.JoinCode is not null));
        }
        rows.Add(Enabled(Ui.ActionItem("Withdraw all my shares", null, Icons.VisibilityOff, async (_, _) => await Destructive(
            $"Withdraw my shares from {label}?",
            "Remove all your current visit and wishlist shares. Pending wishlist actions are cleared; your private wishlist stays on this device. Pending visit shares are blocked until you choose whether to keep them private. Other devices may keep downloaded copies until reconnecting.",
            async () => { await Session.WithdrawSharesAsync(target: group); await Nav.Back(); }, null, "Withdraw"), destructive: true), admin));
        if (!owner)
        {
            rows.Add(Enabled(Ui.ActionItem("Leave circle", null, Icons.Logout, async (_, _) => await Destructive($"Leave {label}?",
                "Your diary stays private. Your circle shares are removed. Previously downloaded copies may remain on other devices until they reconnect.",
                async () => { await Session.LeaveGroupAsync(target: group); await Nav.Back(); }, null, "Leave"), destructive: true), admin));
        }
        return Ui.Section("Your circle", rows, demo ? "Circle administration is disabled in demo mode." : null);
    }

    private View MembersSection(SessionState state, Group group)
    {
        var admin = state.CanEdit && !state.IsDemo;
        var rows = new List<View>();
        foreach (var member in group.Members.OrderByDescending(m => m.IdentityId == group.OwnerId).ThenBy(m => m.DisplayName, StringComparer.CurrentCultureIgnoreCase))
        {
            var isOwner = member.IdentityId == group.OwnerId;
            var isYou = member.IdentityId == state.IdentityId;
            View? trailing = isYou
                ? Ui.Secondary("You", TextRole.LabelLarge)
                : group.OwnerId == state.IdentityId && admin
                    ? Ui.IconButton(Icons.MoreVert, $"Manage {member.DisplayName}", async (_, _) => await Manage(group, member))
                    : null;
            var row = Ui.ListItem(member.DisplayName, null, isOwner ? Icons.Premium : Icons.Person, trailing, iconColor: isOwner ? Palette.Gold : null);
            if (isOwner) row = WithSupportingView(row, Ui.Text("Owner", TextRole.LabelMedium, Palette.Gold));
            rows.Add(row);
        }
        if (group.OwnerId == state.IdentityId)
        {
            rows.Add(Enabled(Ui.ActionItem("Delete circle", "Removes the circle and its feed for everyone", Icons.DeleteForever, async (_, _) =>
                await Destructive($"Delete {state.CircleLabel(group)}?", "Permanently delete the circle and its feed for everyone. Members keep their private diaries.",
                    async () => { await Session.LeaveGroupAsync(deleteGroup: true, target: group); await Nav.Back(); }, null, "Delete"), destructive: true), admin));
        }
        return Ui.Section("Members", rows);
    }

}

public sealed partial class SettingsPage
{
    private View SyncSection(SessionState state)
    {
        var demo = state.IsDemo;
        var active = state.Status == AccountStatus.Active;
        var pending = state.PendingCount + state.PendingWishlistCount;
        var rows = new List<View>
        {
            Ui.ListItem("Pending changes", pending == 0 ? "Nothing queued" : Formats.Plural(pending, "change", "changes") + " waiting on this device",
                pending == 0 ? Icons.CloudDone : Icons.Schedule)
        };
        if (state.AttentionCount > 0)
            rows.Add(Ui.ActionItem("Resolve conflicting changes", Formats.Plural(state.AttentionCount, "change needs", "changes need") + " your decision",
                Icons.Warning, async (_, _) => await Nav.Go(Routes.Conflicts), chevron: true));
        rows.Add(syncAction);
        rows.Add(Ui.ActionItem("Export local diary", "A JSON copy of every visit, including unsynced changes", Icons.Download,
            async (_, _) => await Run(() => DeviceServices.ShareExportAsync(Session.Export()))));
        if (state.IdentityId is not null)
            rows.Add(Enabled(Ui.ActionItem("Show recovery code", "The only way back into your diary on a new device", Icons.Key,
                async (_, _) => await Nav.Go(Routes.RecoveryCode), chevron: true), !demo));
        rows.Add(Enabled(Ui.ActionItem("Recover or switch identity", null, Icons.Swap, async (_, _) => await Nav.Go(Routes.Recover), chevron: true), !demo));
        var owned = state.Groups.Where(g => g.OwnerId == state.IdentityId).Select(state.CircleLabel).ToList();
        var reason = owned.Count > 0 ? "First transfer ownership or delete: " + string.Join(", ", owned)
            : state.HasUnsyncedWork ? "Sync pending visits and wishlist actions in all circles or resolve conflicts first." : null;
        if (reason is not null) rows.Add(Ui.Secondary(reason));
        rows.Add(Enabled(Ui.ActionItem("Delete identity and diary", null, Icons.PersonOff, async (_, _) => await Destructive("Delete my identity",
            "Permanently delete your server identity, diary and all memberships, then erase this device’s private cache. This cannot be undone.",
            () => State.HasUnsyncedWork ? throw new InvalidOperationException("Sync all changes first.") : Session.DeleteIdentityAsync(), null),
            destructive: true), active && !demo && reason is null));
        return Ui.Section("Sync & identity", rows);
    }

    private View OrphansSection(SessionState state)
    {
        var rows = state.OrphanedDiaries.Select(orphan => (View)Ui.ActionItem(
            $"Earlier diary · {Formats.Plural(orphan.Visits, "visit", "visits")}",
            orphan.Pending > 0 ? $"{Formats.Plural(orphan.Pending, "change was", "changes were")} never synced" : "Fully synced before you switched",
            Icons.Delete, async (_, _) => await Destructive("Remove this diary?",
                orphan.Pending > 0
                    ? "Its unsynced changes exist only on this device and will be lost. To keep them, recover that identity with its recovery code and sync first."
                    : "It is removed from this device only. Recover that identity with its recovery code to see it again.",
                () => Session.ForgetOrphanAsync(orphan.IdentityId), "Removed from this device", "Remove"), destructive: true)).ToList();
        return Ui.Section("Other diaries on this device", rows,
            "These belong to identities you used before on this phone. They stay private and are never shown in your current diary.");
    }

    private View AppearanceSection()
    {
        var rows = Themes.Options.Select(scheme =>
        {
            var selected = scheme.Kind == Themes.Selected;
            var glyph = scheme.Kind == AppThemeKind.RetroWeb ? Icons.Star : Icons.Theaters;
            var row = Ui.ListItem(scheme.Name, scheme.Tagline, glyph,
                selected ? Icons.Glyph(Icons.CheckCircle, Palette.Gold, filled: true) : null, iconColor: Palette.Gold);
            var description = $"{scheme.Name}. {scheme.Tagline}" + (selected ? ", selected" : "");
            var choice = Ui.Pressable(row, description, async (_, _) => await navigator.ChangeTheme(scheme.Kind),
                hint: selected ? null : "Switches the app theme");
            choice.ActionAutomationId = $"Appearance{scheme.Kind}";
            return (View)choice;
        });
        return Ui.Section("Appearance", rows);
    }

    private static View PrivacySection(SessionState state)
    {
        string[] paragraphs = state.IsDemo
            ?
            [
                "Demo mode uses fictional activity and an isolated in-memory diary. Your real diary and credentials are not read or changed. Search only covers the sample catalog; account and group administration are disabled."
            ]
            :
            [
                "Your credential and recovery code are kept in Android secure storage, protected by the device keystore, so you can review the code here. Save it in a password manager too: it is the only way back if this phone is lost.",
                "Private diary entries, group activity, and movie metadata are cached on this device for offline use. Leaving, removal, or deletion clears group data when a device reconnects; it cannot retract screenshots, exports, or copies on offline devices.",
                "Sync runs while the app is open and when connectivity returns. Background delivery is not guaranteed. Pending changes remain on this device until the server confirms them.",
                "Recovering the same identity keeps this device’s diary and unsynced changes and syncs them afterwards. Recovering a different identity moves the current diary to “Other diaries on this device”, where it stays until you remove it. A revoked credential does not erase your unsynced diary."
            ];
        var stack = new VerticalStackLayout { Spacing = 12 };
        foreach (var paragraph in paragraphs) stack.Add(Ui.Secondary(paragraph, TextRole.BodyMedium));
        return new VerticalStackLayout { Spacing = 10, Children = { Ui.Overline("Your privacy"), Ui.Card(stack) } };
    }

    private static View AboutSection(SessionState state)
    {
        var rows = new List<View>
        {
            Ui.ListItem("TheaterLog", $"Version {AppInfo.Current.VersionString} ({AppInfo.Current.BuildString})", Icons.Ticket, iconColor: Palette.Gold)
        };
        if (!state.IsDemo) rows.Add(Ui.ListItem("Server", AppConfig.Endpoint, Icons.CloudDone));
        rows.Add(Ui.ActionItem("Open-source licenses", "Fonts and libraries used by this app", Icons.Description,
            async (_, _) => await Nav.Go(Routes.Licenses), chevron: true));
        var about = new VerticalStackLayout { Spacing = 20, Children = { Ui.Section("About", rows), Ui.Attribution() } };
        if (Themes.Current.Kind == AppThemeKind.RetroWeb)
            about.Add(Ui.Text("🚧 Under construction since 1998 · Best viewed at 800×600 🚧", TextRole.LabelMedium, Palette.Outline).Centered());
        return about;
    }

    private static string LastSynced(SessionState state) => state.Sync switch
    {
        { IsOnline: false } => "Offline · changes wait on this device",
        { LastSyncedAt: { } at } => $"Last synced {Formats.Date(at.ToLocalTime(), at.Year != DateTimeOffset.Now.Year)} at {at.ToLocalTime():t}",
        _ => "Not synced yet"
    };
}

public sealed partial class CircleDetailsPage
{
    private async Task Rename(Group group)
    {
        var current = group.Name;
        var name = (await DisplayPromptAsync($"Rename {State.CircleLabel(group)}", "Everyone in the circle will see the new name.", "Rename", "Cancel",
            "Circle name", ClientSession.MaxGroupNameLength, Keyboard.Text, current))?.Trim();
        if (string.IsNullOrEmpty(name) || name == current) return;
        if (await Run(() => Session.RenameGroupAsync(name, target: group))) Toast("Circle renamed");
    }

    private async Task Manage(Group group, Member member)
    {
        const string transfer = "Transfer ownership", remove = "Remove member";
        var choice = await DisplayActionSheetAsync(member.DisplayName, "Cancel", remove, transfer);
        if (choice == transfer)
        {
            if (!await Confirm($"Transfer ownership of {State.CircleLabel(group)}?",
                "You will become a regular member. The new owner will control invites, membership, and circle deletion.", $"Make {member.DisplayName} owner"))
                return;
            if (await Run(() => Session.TransferOwnershipAsync(member.IdentityId, target: group))) Toast($"{member.DisplayName} is now the owner");
        }
        else if (choice == remove)
        {
            await Destructive($"Remove {member.DisplayName} from {State.CircleLabel(group)}?", "This person loses circle access and their shares are removed. Their private diary is not deleted.",
                () => Session.RemoveMemberAsync(member.IdentityId, target: group), $"{member.DisplayName} was removed", "Remove");
        }
    }

    private static async Task ShareInvite(string group, string code) =>
        await Share.Default.RequestAsync(new ShareTextRequest
        {
            Title = "Share invite link",
            Text = $"Join “{group}” on TheaterLog: {CircleInviteLink.Create(code)}"
        });

    /// <summary>Puts <paramref name="supporting"/> under the title of a <see cref="Ui.ListItem"/>.</summary>
    private static Grid WithSupportingView(Grid row, View supporting)
    {
        if (row.Children.OfType<VerticalStackLayout>().FirstOrDefault() is { } text) text.Add(supporting);
        return row;
    }
}
