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
