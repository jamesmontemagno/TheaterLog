using TheaterLog.App.Design;
using TheaterLog.App.Services;

namespace TheaterLog.App.Pages;

/// <summary>Bundled third-party notices, read from the app package.</summary>
public sealed class LicensesPage : AppPage
{
    private static readonly (string Name, string Detail, string File)[] Notices =
    [
        ("Material Symbols", "Google · Apache License 2.0", "MaterialSymbols-LICENSE.txt"),
        ("Roboto Serif", "Google · SIL Open Font License 1.1", "RobotoSerif-OFL.txt"),
        ("Firebase Messaging", "Google · Third-party notices", "Firebase-Messaging-NOTICES.txt"),
        ("Firebase Android bindings", "Microsoft · MIT and Apache License 2.0", "Firebase-Messaging-LICENSE.md")
    ];

    private readonly VerticalStackLayout stack = new() { Padding = new Thickness(Theme.PagePadding, 16, Theme.PagePadding, 40), Spacing = 24 };
    private bool loaded;

    public LicensesPage(SessionHost host) : base(host, "Open-source licenses", showStatus: false)
    {
        Body = new ScrollView { Content = stack };
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (loaded) return;
        loaded = true;
        stack.Add(Ui.Card(new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                Ui.Text("The Movie Database (TMDB)", TextRole.TitleMedium),
                Ui.Secondary("This application uses TMDB and the TMDB APIs but is not endorsed, certified, or otherwise approved by TMDB. Movie titles, artwork and details are provided by TMDB.")
            }
        }));
        foreach (var (name, detail, file) in Notices)
        {
            string text;
            try
            {
                await using var stream = await FileSystem.OpenAppPackageFileAsync(file);
                using var reader = new StreamReader(stream);
                text = await reader.ReadToEndAsync();
            }
            catch (Exception)
            {
                text = "The license text could not be loaded.";
            }
            var body = Ui.Secondary(text.Trim(), TextRole.BodySmall);
            body.FontFamily = Fonts.Mono;
            body.IsVisible = false;
            var toggle = Ui.Button("Show license", ButtonKind.Text, Icons.ExpandMore);
            toggle.HorizontalOptions = LayoutOptions.Start;
            toggle.Clicked += (_, _) =>
            {
                body.IsVisible = !body.IsVisible;
                toggle.Text = body.IsVisible ? "Hide license" : "Show license";
                toggle.ImageSource = Icons.Source(body.IsVisible ? Icons.ExpandLess : Icons.ExpandMore, ButtonStyles.ContentColor(ButtonKind.Text), 18);
            };
            stack.Add(Ui.Card(new VerticalStackLayout
            {
                Spacing = 8,
                Children = { Ui.Heading(name, TextRole.TitleMedium, SemanticHeadingLevel.Level2), Ui.Secondary(detail), toggle, body }
            }));
        }
    }
}
