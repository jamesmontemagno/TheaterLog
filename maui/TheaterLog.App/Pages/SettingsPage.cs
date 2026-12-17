using TheaterLog.App.Design;
using TheaterLog.App.Services;
using TheaterLog.Client;

namespace TheaterLog.App.Pages;

/// <summary>Circle administration, sync and identity, privacy and about.</summary>
public sealed class SettingsPage : AppPage
{
    private readonly VerticalStackLayout stack = new()
    {
        Padding = new Thickness(Theme.PagePadding, 16, Theme.PagePadding, 40),
        Spacing = 28
    };
    private readonly AppNavigator navigator;
    private string? shown;

    public SettingsPage(SessionHost host, AppNavigator navigator) : base(host, "Settings")
    {
        this.navigator = navigator;
        Body = new ScrollView { Content = stack };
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
        var signature = string.Join('|', state.Status, state.IdentityId, state.IsDemo, DiaryMath.SharingSignature(state.Group),
            state.Group?.JoinCode, state.Group?.OwnerId, state.Group?.Name, state.PendingCount, state.AttentionCount, state.Sync.IsSyncing,
            state.Sync.IsOnline, state.Sync.LastSyncedAt,
            state.Diary.Count, string.Join(',', state.OrphanedDiaries.Select(o => $"{o.IdentityId}:{o.Visits}:{o.Pending}")),
            Host.Notifications.State);
        if (signature == shown) return;
        shown = signature;
        stack.Clear();
        if (state.IsDemo) stack.Add(DemoSection());
        stack.Add(CircleSection(state));
        stack.Add(NotificationsSection(state));
        if (state.Group is { } group) stack.Add(MembersSection(state, group));
        stack.Add(SyncSection(state));
        if (state.OrphanedDiaries.Count > 0) stack.Add(OrphansSection(state));
        stack.Add(AppearanceSection());
        stack.Add(PrivacySection(state));
        stack.Add(AboutSection(state));
    }

    private View NotificationsSection(SessionState state)
    {
        var settings = Host.Notifications.State;
        var enabled = state.CanEdit && !state.IsDemo && state.Group is not null && !settings.Busy;
        var logs = new Switch { IsToggled = settings.Logs, IsEnabled = enabled, AutomationId = "circleLogNotifications" };
        SemanticProperties.SetDescription(logs, "Notifications for new circle movie logs");
        logs.Toggled += async (_, args) => await Host.Notifications.SetAsync(
            args.Value, Host.Notifications.State.Wishlist, Host.Notifications.State.Replies, Host.Notifications.State.Reactions);
        var wishlist = new Switch { IsToggled = settings.Wishlist, IsEnabled = enabled, AutomationId = "circleWishlistNotifications" };
        SemanticProperties.SetDescription(wishlist, "Notifications for circle wishlist additions");
        wishlist.Toggled += async (_, args) => await Host.Notifications.SetAsync(
            Host.Notifications.State.Logs, args.Value, Host.Notifications.State.Replies, Host.Notifications.State.Reactions);
        var replies = new Switch { IsToggled = settings.Replies, IsEnabled = enabled, AutomationId = "circleReplyNotifications" };
        SemanticProperties.SetDescription(replies, "Notifications for new circle replies");
        replies.Toggled += async (_, args) => await Host.Notifications.SetAsync(
            Host.Notifications.State.Logs, Host.Notifications.State.Wishlist, args.Value, Host.Notifications.State.Reactions);
        var reactions = new Switch { IsToggled = settings.Reactions, IsEnabled = enabled, AutomationId = "circleReactionNotifications" };
        SemanticProperties.SetDescription(reactions, "Notifications for reactions to your logs");
        reactions.Toggled += async (_, args) => await Host.Notifications.SetAsync(
            Host.Notifications.State.Logs, Host.Notifications.State.Wishlist, Host.Notifications.State.Replies, args.Value);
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

    private View DemoSection() => Ui.Section("Demo mode",
    [
        Ui.ListItem("Sample movies and friends",
            "Logs and edits stay in memory and reset when the app restarts. No server or secure storage is used.", Icons.Slideshow, iconColor: Palette.Gold),
        Ui.ActionItem("Reset demo data", "Start over with the original sample diary", Icons.Restart, async (_, _) =>
        {
            if (await Run(() => Session.ResetDemoAsync())) Toast("Demo data reset");
        })
    ]);

    private View CircleSection(SessionState state)
    {
        var demo = state.IsDemo;
        if (state.Group is not { } group)
        {
            return Ui.Section("Your circle",
            [
                Enabled(Ui.ActionItem("Create or join a circle", "Share visits with the people you go to the movies with", Icons.GroupAdd,
                    async (_, _) => await Nav.Go(Routes.GroupSetup), chevron: true), state.CanEdit && !demo)
            ], demo ? "Circle administration is disabled in demo mode." : null);
        }
        var rows = new List<View>
        {
            Ui.ListItem("Name", group.Name, Icons.Groups),
            Ui.ListItem("People", group.Members.Count.ToString(System.Globalization.CultureInfo.CurrentCulture), Icons.Group),
            Ui.ListItem("Your role", state.IsOwner ? "Owner" : "Member", state.IsOwner ? Icons.Premium : Icons.Person)
        };
        var admin = state.CanEdit && !demo;
        if (state.IsOwner)
        {
            rows.Add(Enabled(Ui.ActionItem("Rename circle", "Change the name everyone in the circle sees", Icons.Edit,
                async (_, _) => await Rename(group.Name)), admin));
            if (group.JoinCode is { } code)
            {
                var codeLabel = Ui.Text(code, TextRole.TitleMedium, Palette.Gold);
                codeLabel.FontFamily = Fonts.Mono;
                rows.Add(Ui.ListItem("Invite code", null, Icons.Key,
                    Ui.IconButton(Icons.Share, "Share invite code", async (_, _) => await ShareInvite(group.Name, code))));
                rows[^1] = WithSupportingView((Grid)rows[^1], codeLabel);
            }
            else
            {
                rows.Add(Ui.ListItem("Invites are disabled", "Rotate the invite code to let new people join", Icons.LinkOff));
            }
            rows.Add(Enabled(Ui.ActionItem("Rotate invite code", "The old code stops working", Icons.Autorenew,
                async (_, _) => { if (await Run(() => Session.SetInviteAsync(true))) Toast("New invite code ready"); }), admin));
            rows.Add(Enabled(Ui.ActionItem("Disable invites", null, Icons.LinkOff,
                async (_, _) => { if (await Run(() => Session.SetInviteAsync(false))) Toast("Invites disabled"); }), admin && group.JoinCode is not null));
        }
        rows.Add(Enabled(Ui.ActionItem("Withdraw all my shares", null, Icons.VisibilityOff, async (_, _) => await Destructive(
            "Withdraw all my shares",
            "Remove all your current visit and wishlist shares. Pending wishlist actions are cleared; your private wishlist stays on this device. Pending visit shares are blocked until you choose whether to keep them private. Other devices may keep downloaded copies until reconnecting.",
            () => Session.WithdrawSharesAsync(), "Your shares were withdrawn"), destructive: true), admin));
        if (!state.IsOwner)
        {
            rows.Add(Enabled(Ui.ActionItem("Leave circle", null, Icons.Logout, async (_, _) => await Destructive("Leave circle",
                "Your diary stays private. Your circle shares are removed. Previously downloaded copies may remain on other devices until they reconnect.",
                () => Session.LeaveGroupAsync(), "You left the circle"), destructive: true), admin));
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
                : state.IsOwner && admin
                    ? Ui.IconButton(Icons.MoreVert, $"Manage {member.DisplayName}", async (_, _) => await Manage(member))
                    : null;
            var row = Ui.ListItem(member.DisplayName, null, isOwner ? Icons.Premium : Icons.Person, trailing, iconColor: isOwner ? Palette.Gold : null);
            if (isOwner) row = WithSupportingView(row, Ui.Text("Owner", TextRole.LabelMedium, Palette.Gold));
            rows.Add(row);
        }
        if (state.IsOwner)
        {
            rows.Add(Enabled(Ui.ActionItem("Delete circle", "Removes the circle and its feed for everyone", Icons.DeleteForever, async (_, _) =>
                await Destructive("Delete circle", "Permanently delete the circle and its feed for everyone. Members keep their private diaries.",
                    () => Session.LeaveGroupAsync(deleteGroup: true), "Circle deleted"), destructive: true), admin));
        }
        return Ui.Section("Members", rows);
    }

    private View SyncSection(SessionState state)
    {
        var demo = state.IsDemo;
        var active = state.Status == AccountStatus.Active;
        var rows = new List<View>
        {
            Ui.ListItem("Pending changes", state.PendingCount == 0 ? "Everything is synced" : Formats.Plural(state.PendingCount, "change", "changes") + " waiting on this device",
                state.PendingCount == 0 ? Icons.CloudDone : Icons.Schedule)
        };
        if (state.AttentionCount > 0)
            rows.Add(Ui.ActionItem("Resolve conflicting changes", Formats.Plural(state.AttentionCount, "change needs", "changes need") + " your decision",
                Icons.Warning, async (_, _) => await Nav.Go(Routes.Conflicts), chevron: true));
        rows.Add(Enabled(Ui.ActionItem(state.Sync.IsSyncing ? "Syncing…" : "Sync now", LastSynced(state), Icons.Refresh,
            async (_, _) => await Run(() => Session.SyncAsync())), active && !state.Sync.IsSyncing && !demo));
        rows.Add(Ui.ActionItem("Export local diary", "A JSON copy of every visit, including unsynced changes", Icons.Download,
            async (_, _) => await Run(() => DeviceServices.ShareExportAsync(Session.Export()))));
        if (state.IdentityId is not null)
            rows.Add(Enabled(Ui.ActionItem("Show recovery code", "The only way back into your diary on a new device", Icons.Key,
                async (_, _) => await Nav.Go(Routes.RecoveryCode), chevron: true), !demo));
        rows.Add(Enabled(Ui.ActionItem("Recover or switch identity", null, Icons.Swap, async (_, _) => await Nav.Go(Routes.Recover), chevron: true), !demo));
        rows.Add(Enabled(Ui.ActionItem("Delete identity and diary", null, Icons.PersonOff, async (_, _) => await Destructive("Delete my identity",
            "Permanently delete your server identity and diary, then erase this device’s private cache and pending work. This cannot be undone. Owners must transfer ownership or delete their circle first.",
            () => Session.DeleteIdentityAsync(), null), destructive: true), active && !demo));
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

    private async Task Rename(string current)
    {
        var name = (await DisplayPromptAsync("Rename circle", "Everyone in the circle will see the new name.", "Rename", "Cancel",
            "Circle name", ClientSession.MaxGroupNameLength, Keyboard.Text, current))?.Trim();
        if (string.IsNullOrEmpty(name) || name == current) return;
        if (await Run(() => Session.RenameGroupAsync(name))) Toast("Circle renamed");
    }

    private async Task Manage(Member member)
    {
        const string transfer = "Transfer ownership", remove = "Remove member";
        var choice = await DisplayActionSheetAsync(member.DisplayName, "Cancel", remove, transfer);
        if (choice == transfer)
        {
            if (!await Confirm("Transfer ownership?",
                "You will become a regular member. The new owner will control invites, membership, and circle deletion.", $"Make {member.DisplayName} owner"))
                return;
            if (await Run(() => Session.TransferOwnershipAsync(member.IdentityId))) Toast($"{member.DisplayName} is now the owner");
        }
        else if (choice == remove)
        {
            await Destructive($"Remove {member.DisplayName}", "This person loses circle access and their shares are removed. Their private diary is not deleted.",
                () => Session.RemoveMemberAsync(member.IdentityId), $"{member.DisplayName} was removed");
        }
    }

    private async Task Destructive(string title, string message, Func<Task> work, string? done, string accept = "")
    {
        if (!await Confirm(title, message, accept.Length > 0 ? accept : title)) return;
        if (await Run(work) && done is not null) Toast(done);
    }

    private static async Task ShareInvite(string group, string code) =>
        await Share.Default.RequestAsync(new ShareTextRequest
        {
            Title = "Share invite code",
            Text = $"Join “{group}” on TheaterLog with the invite code {code}"
        });

    private static string LastSynced(SessionState state) => state.Sync switch
    {
        { IsOnline: false } => "Offline · changes wait on this device",
        { LastSyncedAt: { } at } => $"Last synced {Formats.Date(at.ToLocalTime(), at.Year != DateTimeOffset.Now.Year)} at {at.ToLocalTime():t}",
        _ => "Not synced yet"
    };

    private static T Enabled<T>(T view, bool enabled) where T : View
    {
        view.IsEnabled = enabled;
        view.Opacity = enabled ? 1 : 0.38;
        return view;
    }

    /// <summary>Puts <paramref name="supporting"/> under the title of a <see cref="Ui.ListItem"/>.</summary>
    private static Grid WithSupportingView(Grid row, View supporting)
    {
        if (row.Children.OfType<VerticalStackLayout>().FirstOrDefault() is { } text) text.Add(supporting);
        return row;
    }
}
