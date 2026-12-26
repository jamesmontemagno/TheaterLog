using TheaterLog.App.Design;
using TheaterLog.App.Pages;
using TheaterLog.Client;

namespace TheaterLog.App.Services;

/// <summary>
/// Chooses the window's root: launch, failure screens, onboarding or the main shell. Pages inside the shell navigate
/// with Shell routes; only account-level transitions replace the root.
/// </summary>
public sealed class AppNavigator(SessionHost host, IServiceProvider services)
{
    private Window? window;
    private bool changingTheme;
    private string? pendingMembership;
    private string? pendingInvite;
    private bool pendingInvalidInvite;
    private bool routing;

    public void InviteTapped(string link)
    {
        if (host.IsDemo) return;
        if (!CircleInviteLink.TryParse(link, out var code))
        {
            pendingInvalidInvite = true;
            RetryInvite();
            return;
        }
        pendingInvite = code;
        RetryInvite();
    }

    private async Task RouteInviteAsync(MainShell shell)
    {
        if (routing || window?.Page != shell || !shell.CanOpenInvite || !host.State.CanEdit) return;
        if (pendingInvalidInvite)
        {
            pendingInvalidInvite = false;
            routing = true;
            try
            {
                await shell.DisplayAlertAsync("TheaterLog", "This invite link is invalid. Ask the circle owner for a new link.", "OK");
            }
            finally
            {
                routing = false;
                RetryInvite();
            }
            return;
        }
        if (pendingInvite is not { } code) return;
        pendingInvite = null;
        routing = true;
        try
        {
            await shell.Navigation.PushAsync(new GroupSetupPage(host, code));
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        {
            pendingInvite ??= code;
            await shell.DisplayAlertAsync("TheaterLog", "Couldn’t open the invite. Close the current screen and try again.", "OK");
        }
        finally
        {
            routing = false;
        }
    }

    public void NotificationTapped(string membershipId)
    {
        if (window?.Page is not (MainShell or LaunchPage or null)) return;
        pendingMembership = membershipId;
        if (window?.Page is MainShell { IsLoaded: true } shell) _ = RouteNotificationAsync(shell);
    }

    private async Task RouteNotificationAsync(MainShell shell)
    {
        if (routing || pendingMembership is not { } membershipId || window?.Page != shell) return;
        // Keep the tap while a form is open; leaving the form (navigation or modal pop) retries.
        if (!shell.CanOpenAlert) return;
        pendingMembership = null;
        routing = true;
        try
        {
            var page = shell.CurrentPage;
            bool Ready() => window?.Page == shell && shell.CurrentPage == page && shell.CanOpenAlert;
            // The tap is the user's choice of circle: switch without asking, then say so.
            var open = await host.Session.OpenNotificationAsync(membershipId, Ready);
            if (open.Outcome == NotificationOutcome.Deferred)
            {
                pendingMembership ??= membershipId;
                return;
            }
            if (open.Outcome is NotificationOutcome.Unavailable || window?.Page != shell || !shell.CanOpenAlert ||
                host.State.Group?.MembershipId != membershipId) return;
            await shell.GoToAsync("//circle/circleroot");
            if (open is { Outcome: NotificationOutcome.Switched, Circle: { } circle } && shell.CurrentPage is AppPage circlePage)
                circlePage.Toast($"Switched to {host.State.CircleLabel(circle)}");
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        {
            // Navigation changed while the notification was being resolved. Never replace an open form.
        }
        finally
        {
            routing = false;
            RetryInvite();
            if (pendingMembership is not null) _ = RouteNotificationAsync(shell);
        }
    }

    public void Attach(Window target)
    {
        if (window is not null) window.ModalPopped -= OnModalPopped;
        window = target;
        window.ModalPopped += OnModalPopped;
        host.Changed -= OnChanged;
        host.Changed += OnChanged;
    }

    public async Task StartAsync()
    {
        var result = await host.StartAsync();
        MainThread.BeginInvokeOnMainThread(() => Show(result));
    }

    public async Task RetryAsync()
    {
        SetRoot(new LaunchPage());
        Show(await host.RestartAsync());
    }

    public void ShowWelcome()
    {
        pendingMembership = null;
        PrepareAppearance();
        SetRoot(Onboarding(services.GetRequiredService<WelcomePage>()));
    }

    /// <summary>Shows a newly issued recovery code; the user must acknowledge it before entering the app.</summary>
    public void ShowRecoveryCode(IdentityResult identity)
    {
        PrepareAppearance();
        SetRoot(Onboarding(RecoveryCodePage.ForOnboarding(host, this, identity)));
    }

    public void ShowMain()
    {
        if (window?.Page is MainShell) return;
        PrepareAppearance();
        var shell = services.GetRequiredService<MainShell>();
        shell.Loaded += OnLoaded;
        SetRoot(shell);
        void OnLoaded(object? sender, EventArgs e)
        {
            shell.Loaded -= OnLoaded;
            RetryInvite();
            _ = RouteNotificationAsync(shell);
        }
    }

    /// <summary>
    /// Switches the color scheme. Pages are built in code from the active palette, so the main shell is rebuilt and
    /// reopened on Settings, where the switch is made.
    /// </summary>
    public async Task ChangeTheme(AppThemeKind kind)
    {
        if (changingTheme || !Themes.Select(kind) || Application.Current is not { } app) return;
        changingTheme = true;
        try
        {
            app.UserAppTheme = Themes.NativeTheme;
            Themes.Refresh(app.RequestedTheme);
            app.Resources = Theme.CreateResources();
            if (window?.Page is not MainShell oldShell) return;
            await oldShell.FlushEditorsAsync();
            if (window?.Page != oldShell) return;
            var shell = services.GetRequiredService<MainShell>();
            async void Reopen(object? sender, EventArgs e)
            {
                shell.Loaded -= Reopen;
                await Nav.Go(Routes.Settings);
            }
            shell.Loaded += Reopen;
            SetRoot(shell);
        }
        finally
        {
            changingTheme = false;
        }
    }

    /// <summary>Rebuild at a navigation boundary, never while a form or detail flow is open.</summary>
    public async Task RefreshSystemThemeAsync()
    {
        if (changingTheme || Themes.Selected != AppThemeKind.Automatic || Application.Current is not { } app) return;
        if (ColorScheme.For(Themes.Selected, app.RequestedTheme) == Themes.Current) return;
        if (window?.Page is NavigationPage { CurrentPage: WelcomePage { CanRefreshAppearance: true } })
        {
            ShowWelcome();
            return;
        }
        if (window?.Page is not MainShell shell || shell.Navigation.ModalStack.Count != 0 ||
            (shell.CurrentPage is not SettingsPage && shell.Navigation.NavigationStack.Count > 1)) return;
        await RefreshShellAsync(shell);
    }

    private async Task RefreshShellAsync(MainShell oldShell)
    {
        changingTheme = true;
        try
        {
            var tab = oldShell.CurrentItem?.CurrentItem?.Route ?? "circle";
            var route = $"//{tab}" + (oldShell.CurrentPage is SettingsPage ? $"/{Routes.Settings}" : "");
            await oldShell.FlushEditorsAsync();
            if (window?.Page != oldShell || Application.Current is not { } app) return;
            Themes.Refresh(app.RequestedTheme);
            app.Resources = Theme.CreateResources();
            var shell = services.GetRequiredService<MainShell>();
            async void Restore(object? sender, EventArgs e)
            {
                shell.Loaded -= Restore;
                await shell.GoToAsync(route, false);
            }
            shell.Loaded += Restore;
            SetRoot(shell);
        }
        finally
        {
            changingTheme = false;
        }
    }

    private void Show(StartResult result)
    {
        PrepareAppearance();
        switch (result)
        {
            case StartResult.InvalidEndpoint:
                SetRoot(new EndpointPage(host, this));
                break;
            case StartResult.StorageFailure:
                SetRoot(new StoreFailurePage(host, this));
                break;
            default:
                if (host.State.Status == AccountStatus.Onboarding) ShowWelcome();
                else ShowMain();
                break;
        }
    }

    private void OnChanged(SessionState state)
    {
        // Deleting the identity returns to onboarding from anywhere inside the app.
        if (state.Status == AccountStatus.Onboarding && window?.Page is MainShell) ShowWelcome();
        else RetryInvite();
    }

    private static NavigationPage Onboarding(Page root)
    {
        var navigation = new NavigationPage(root);
        NavigationPage.SetHasNavigationBar(root, false);
        return navigation;
    }

    private void SetRoot(Page page)
    {
        if (window is null) return;
        if (window.Page is MainShell oldShell) oldShell.Navigated -= OnNavigated;
        if (window.Page is NavigationPage oldNavigation) oldNavigation.Popped -= OnPopped;
        window.Page = page;
        if (page is MainShell shell) shell.Navigated += OnNavigated;
        if (page is NavigationPage navigation) navigation.Popped += OnPopped;
    }

    private async void OnNavigated(object? sender, ShellNavigatedEventArgs e) =>
        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            await RefreshSystemThemeAsync();
            RetryInvite();
            RetryNotification();
        });

    private void OnModalPopped(object? sender, ModalPoppedEventArgs e) => MainThread.BeginInvokeOnMainThread(() =>
    {
        RetryInvite();
        RetryNotification();
    });

    private void RetryInvite()
    {
        if (window?.Page is MainShell { IsLoaded: true } shell) _ = RouteInviteAsync(shell);
    }

    private void RetryNotification()
    {
        if (window?.Page is MainShell { IsLoaded: true } shell) _ = RouteNotificationAsync(shell);
    }

    private async void OnPopped(object? sender, NavigationEventArgs e) =>
        await MainThread.InvokeOnMainThreadAsync(RefreshSystemThemeAsync);

    private static void PrepareAppearance()
    {
        if (Application.Current is { } app && Themes.Refresh(app.RequestedTheme))
            app.Resources = Theme.CreateResources();
    }
}
