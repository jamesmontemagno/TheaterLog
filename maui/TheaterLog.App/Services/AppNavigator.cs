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

    public void Attach(Window target)
    {
        window = target;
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

    public void ShowWelcome() => SetRoot(Onboarding(services.GetRequiredService<WelcomePage>()));

    /// <summary>Shows a newly issued recovery code; the user must acknowledge it before entering the app.</summary>
    public void ShowRecoveryCode(IdentityResult identity) =>
        SetRoot(Onboarding(RecoveryCodePage.ForOnboarding(host, this, identity)));

    public void ShowMain()
    {
        if (window?.Page is MainShell) return;
        SetRoot(services.GetRequiredService<MainShell>());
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

    private void Show(StartResult result)
    {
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
    }

    private static NavigationPage Onboarding(Page root)
    {
        var navigation = new NavigationPage(root);
        NavigationPage.SetHasNavigationBar(root, false);
        return navigation;
    }

    private void SetRoot(Page page)
    {
        if (window is not null) window.Page = page;
    }
}
