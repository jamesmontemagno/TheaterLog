namespace TheaterLog.App.Design;

/// <summary>Persisted appearance choices. Automatic resolves only to Light or Midnight.</summary>
public enum AppThemeKind
{
    /// <summary>"The Midnight Marquee": black and gold Material 3, the original TheaterLog identity.</summary>
    Midnight,

    /// <summary>"Retro Web ’98": neon text on a starfield, square corners and system fonts, after ’90s GeoCities homepages.</summary>
    RetroWeb,
    Light,
    Automatic
}

/// <summary>Color roles, shapes and type faces for one <see cref="AppThemeKind"/>.</summary>
public sealed class ColorScheme
{
    public required AppThemeKind Kind { get; init; }
    public required string Name { get; init; }
    public required string Tagline { get; init; }
    public required Color Canvas { get; init; }
    public required Color SurfaceLow { get; init; }
    public required Color Surface { get; init; }
    public required Color SurfaceHigh { get; init; }
    public required Color SurfaceHighest { get; init; }
    public required Color Gold { get; init; }
    public required Color OnGold { get; init; }
    public required Color GoldContainer { get; init; }
    public required Color OnGoldContainer { get; init; }
    public required Color OnSurface { get; init; }
    public required Color OnSurfaceVariant { get; init; }
    public required Color Outline { get; init; }
    public required Color OutlineVariant { get; init; }
    public required Color Error { get; init; }
    public required Color OnError { get; init; }
    public required Color ErrorContainer { get; init; }
    public required Color OnErrorContainer { get; init; }
    public required Color Hairline { get; init; }
    public required Color Heading { get; init; }
    public required Color FilledButton { get; init; }
    public required Color OnFilledButton { get; init; }
    public Color? FilledButtonBorder { get; init; }
    public required Color ArtworkTint { get; init; }

    /// <summary>Multiplier for every corner radius; 0 gives the square corners of ’90s web pages.</summary>
    public double CornerScale { get; init; } = 1;
    public double CardStrokeThickness { get; init; } = 1;

    /// <summary>Draws a twinkling starfield behind every page instead of a flat canvas.</summary>
    public bool Starfield { get; init; }

    /// <summary>Text wrapped around section overlines, for example <c>★ </c> and <c> ★</c>.</summary>
    public string OverlinePrefix { get; init; } = "";
    public string OverlineSuffix { get; init; } = "";

    /// <summary>Type faces that replace the Material defaults per role group; null keeps the Material face.</summary>
    public string? HeadlineFont { get; init; }
    public string? TitleFont { get; init; }
    public string? BodyFont { get; init; }
    public string? LabelFont { get; init; }
    public bool BoldTitles { get; init; }

    /// <summary>Keep in sync with <c>Platforms/Android/Resources/values-night/colors.xml</c> for native widgets and dialogs.</summary>
    public static readonly ColorScheme Midnight = new()
    {
        Kind = AppThemeKind.Midnight,
        Name = "Dark",
        Tagline = "Midnight Marquee, with the lights down",
        Canvas = Color.FromArgb("#090A0F"),
        SurfaceLow = Color.FromArgb("#111219"),
        Surface = Color.FromArgb("#181A22"),
        SurfaceHigh = Color.FromArgb("#21232C"),
        SurfaceHighest = Color.FromArgb("#2B2D37"),
        Gold = Color.FromArgb("#FFC25C"),
        OnGold = Color.FromArgb("#090A0F"),
        GoldContainer = Color.FromArgb("#3C2F1B"),
        OnGoldContainer = Color.FromArgb("#FFDEA8"),
        OnSurface = Color.FromArgb("#F5F5F7"),
        OnSurfaceVariant = Color.FromArgb("#BABCC7"),
        Outline = Color.FromArgb("#8E9099"),
        OutlineVariant = Color.FromArgb("#2E3039"),
        Error = Color.FromArgb("#FFB4AB"),
        OnError = Color.FromArgb("#690005"),
        ErrorContainer = Color.FromArgb("#93000A"),
        OnErrorContainer = Color.FromArgb("#FFDAD6"),
        Hairline = Colors.White.WithAlpha(0.08f),
        Heading = Color.FromArgb("#FFC25C"),
        FilledButton = Color.FromArgb("#FFC25C"),
        OnFilledButton = Color.FromArgb("#090A0F"),
        ArtworkTint = Color.FromArgb("#2B2961")
    };

    public static readonly ColorScheme Light = new()
    {
        Kind = AppThemeKind.Light,
        Name = "Light",
        Tagline = "Warm ivory and gold, with the lights up",
        Canvas = Color.FromArgb("#FFFBF4"),
        SurfaceLow = Color.FromArgb("#FAF5ED"),
        Surface = Color.FromArgb("#F5EFE6"),
        SurfaceHigh = Color.FromArgb("#EEE7DD"),
        SurfaceHighest = Color.FromArgb("#E8E0D5"),
        Gold = Color.FromArgb("#734A00"),
        OnGold = Color.FromArgb("#FFFFFF"),
        GoldContainer = Color.FromArgb("#FFDEA8"),
        OnGoldContainer = Color.FromArgb("#281800"),
        OnSurface = Color.FromArgb("#201B14"),
        OnSurfaceVariant = Color.FromArgb("#534A3E"),
        Outline = Color.FromArgb("#7D7366"),
        OutlineVariant = Color.FromArgb("#CFC5B7"),
        Error = Color.FromArgb("#BA1A1A"),
        OnError = Color.FromArgb("#FFFFFF"),
        ErrorContainer = Color.FromArgb("#FFDAD6"),
        OnErrorContainer = Color.FromArgb("#410002"),
        Hairline = Color.FromArgb("#DAD0C2"),
        Heading = Color.FromArgb("#734A00"),
        FilledButton = Color.FromArgb("#734A00"),
        OnFilledButton = Color.FromArgb("#FFFFFF"),
        ArtworkTint = Color.FromArgb("#DDD9F0")
    };

    /// <summary>
    /// A tribute to hand-made ’90s homepages: navy night sky, yellow and hot-pink “font color” text, cyan links, lime table
    /// borders, grey bevelled buttons, Comic-style headlines and Times-style body copy. Contrast still meets WCAG AA on the canvas.
    /// </summary>
    public static readonly ColorScheme RetroWeb = new()
    {
        Kind = AppThemeKind.RetroWeb,
        Name = "Retro Web ’98",
        Tagline = "Neon on a starfield, like your first GeoCities homepage",
        Canvas = Color.FromArgb("#000020"),
        SurfaceLow = Color.FromArgb("#000040"),
        Surface = Color.FromArgb("#000050"),
        SurfaceHigh = Color.FromArgb("#101070"),
        SurfaceHighest = Color.FromArgb("#1C1C88"),
        Gold = Color.FromArgb("#FFFF00"),
        OnGold = Color.FromArgb("#000020"),
        GoldContainer = Color.FromArgb("#5A0070"),
        OnGoldContainer = Color.FromArgb("#FFA8FF"),
        OnSurface = Color.FromArgb("#FFFFFF"),
        OnSurfaceVariant = Color.FromArgb("#7FFFFF"),
        Outline = Color.FromArgb("#33FF33"),
        OutlineVariant = Color.FromArgb("#3838A8"),
        Error = Color.FromArgb("#FF6060"),
        OnError = Color.FromArgb("#300000"),
        ErrorContainer = Color.FromArgb("#8B0000"),
        OnErrorContainer = Color.FromArgb("#FFD0D0"),
        Hairline = Color.FromArgb("#C0C0C0"),
        Heading = Color.FromArgb("#FF66FF"),
        FilledButton = Color.FromArgb("#C0C0C0"),
        OnFilledButton = Color.FromArgb("#000080"),
        FilledButtonBorder = Color.FromArgb("#FFFFFF"),
        ArtworkTint = Color.FromArgb("#400080"),
        CornerScale = 0,
        CardStrokeThickness = 2,
        Starfield = true,
        OverlinePrefix = "★ ",
        OverlineSuffix = " ★",
        HeadlineFont = "casual",
        TitleFont = "serif",
        BodyFont = "serif",
        LabelFont = "monospace",
        BoldTitles = true
    };

    public static ColorScheme For(AppThemeKind kind, AppTheme systemTheme) => kind switch
    {
        AppThemeKind.RetroWeb => RetroWeb,
        AppThemeKind.Midnight => Midnight,
        AppThemeKind.Light => Light,
        _ => systemTheme == AppTheme.Dark ? Midnight : Light
    };
}

/// <summary>The persisted appearance choice and its resolved palette. Views read the palette when built.</summary>
public static class Themes
{
    private const string PreferenceKey = "app_theme";

    public static IReadOnlyList<(AppThemeKind Kind, string Name, string Tagline)> Options { get; } =
    [
        (AppThemeKind.Automatic, "Automatic", "Follows your device's Light and Dark appearance"),
        (AppThemeKind.Light, ColorScheme.Light.Name, ColorScheme.Light.Tagline),
        (AppThemeKind.Midnight, ColorScheme.Midnight.Name, ColorScheme.Midnight.Tagline),
        (AppThemeKind.RetroWeb, ColorScheme.RetroWeb.Name, ColorScheme.RetroWeb.Tagline)
    ];

    public static AppThemeKind Selected { get; private set; } = AppThemeKind.Automatic;
    public static ColorScheme Current { get; private set; } = ColorScheme.Midnight;

    public static AppTheme NativeTheme => Selected switch
    {
        AppThemeKind.Automatic => AppTheme.Unspecified,
        AppThemeKind.Light => AppTheme.Light,
        _ => AppTheme.Dark
    };

    public static void Load(AppTheme systemTheme)
    {
        Selected = Enum.TryParse<AppThemeKind>(Preferences.Default.Get(PreferenceKey, ""), out var kind) && Enum.IsDefined(kind)
            ? kind : AppThemeKind.Automatic;
        Refresh(systemTheme);
    }

    public static bool Refresh(AppTheme systemTheme)
    {
        var scheme = ColorScheme.For(Selected, systemTheme);
        if (scheme == Current) return false;
        Current = scheme;
        return true;
    }

    /// <summary>Selects and saves <paramref name="kind"/>; returns false when it is already active.</summary>
    public static bool Select(AppThemeKind kind)
    {
        if (kind == Selected) return false;
        Selected = kind;
        Preferences.Default.Set(PreferenceKey, kind.ToString());
        return true;
    }

    /// <summary>Scales a Material corner radius for the active scheme.</summary>
    public static double Radius(double radius) => radius * Current.CornerScale;
}

/// <summary>Color roles of the active scheme. Pages are rebuilt when the scheme changes, so read these while building views.</summary>
public static class Palette
{
    private static ColorScheme S => Themes.Current;

    public static Color Canvas => S.Canvas;
    public static Color SurfaceLow => S.SurfaceLow;
    public static Color Surface => S.Surface;
    public static Color SurfaceHigh => S.SurfaceHigh;
    public static Color SurfaceHighest => S.SurfaceHighest;
    public static Color Gold => S.Gold;
    public static Color OnGold => S.OnGold;
    public static Color GoldContainer => S.GoldContainer;
    public static Color OnGoldContainer => S.OnGoldContainer;
    public static Color OnSurface => S.OnSurface;
    public static Color OnSurfaceVariant => S.OnSurfaceVariant;
    public static Color Outline => S.Outline;
    public static Color OutlineVariant => S.OutlineVariant;
    public static Color Error => S.Error;
    public static Color OnError => S.OnError;
    public static Color ErrorContainer => S.ErrorContainer;
    public static Color OnErrorContainer => S.OnErrorContainer;
    public static Color DisabledContainer => OnSurface.WithAlpha(0.12f);
    public static Color DisabledContent => OnSurface.WithAlpha(0.38f);
    public static Color Hairline => S.Hairline;
    public static Color Heading => S.Heading;
}

public static class Fonts
{
    /// <summary>Alias of the bundled Roboto Serif registered in <c>MauiProgram</c>.</summary>
    public const string RobotoSerif = "Serif";
    public const string Mono = "monospace";
    public const string Symbols = "Symbols";
    public const string SymbolsFilled = "SymbolsFilled";

    /// <summary>Display and headline face of the active scheme.</summary>
    public static string Serif => Themes.Current.HeadlineFont ?? RobotoSerif;

    /// <summary>Label, button and emphasis face of the active scheme.</summary>
    public static string Medium => Themes.Current.LabelFont ?? "sans-serif-medium";
}

/// <summary>Material 3 type roles. Display and headline roles use the cinematic serif; everything else is system sans.</summary>
public enum TextRole
{
    Display, HeadlineLarge, HeadlineMedium, HeadlineSmall,
    TitleLarge, TitleMedium, TitleSmall,
    BodyLarge, BodyMedium, BodySmall,
    LabelLarge, LabelMedium, LabelSmall,
    Overline
}

public static class Typography
{
    public static void Apply(Label label, TextRole role)
    {
        (label.FontFamily, label.FontSize, label.LineHeight, label.CharacterSpacing) = role switch
        {
            TextRole.Display => (Fonts.Serif, 36d, 1.1, 0d),
            TextRole.HeadlineLarge => (Fonts.Serif, 32d, 1.12, 0d),
            TextRole.HeadlineMedium => (Fonts.Serif, 28d, 1.15, 0d),
            TextRole.HeadlineSmall => (Fonts.Serif, 24d, 1.18, 0d),
            TextRole.TitleLarge => ((string?)null, 22d, 1.25, 0d),
            TextRole.TitleMedium => (Fonts.Medium, 16d, 1.35, 0.15),
            TextRole.TitleSmall => (Fonts.Medium, 14d, 1.35, 0.1),
            TextRole.BodyLarge => (null, 16d, 1.45, 0.25),
            TextRole.BodyMedium => (null, 14d, 1.4, 0.2),
            TextRole.BodySmall => (null, 12d, 1.35, 0.3),
            TextRole.LabelLarge => (Fonts.Medium, 14d, 1.3, 0.1),
            TextRole.LabelMedium => (Fonts.Medium, 12d, 1.3, 0.4),
            TextRole.LabelSmall => (Fonts.Medium, 11d, 1.3, 0.4),
            TextRole.Overline => (Fonts.Medium, 12d, 1.3, 1.8),
            _ => (null, 14d, 1.4, 0d)
        };
        var scheme = Themes.Current;
        switch (role)
        {
            case TextRole.TitleLarge or TextRole.TitleMedium or TextRole.TitleSmall:
                label.FontFamily = scheme.TitleFont ?? label.FontFamily;
                if (scheme.BoldTitles) label.FontAttributes = FontAttributes.Bold;
                break;
            case TextRole.BodyLarge or TextRole.BodyMedium or TextRole.BodySmall:
                label.FontFamily = scheme.BodyFont ?? label.FontFamily;
                break;
        }
    }
}

public static class Theme
{
    public const double PagePadding = 20;
    public const double CardRadius = 20;

    /// <summary>Application-wide implicit styles. Pages are built in C#, so these only set native control defaults.</summary>
    public static ResourceDictionary CreateResources()
    {
        var resources = new ResourceDictionary
        {
            Implicit<ContentPage>(true, (VisualElement.BackgroundColorProperty, Palette.Canvas)),
            Implicit<NavigationPage>(true,
                (NavigationPage.BarBackgroundColorProperty, Palette.Canvas),
                (NavigationPage.BarTextColorProperty, Palette.OnSurface),
                (VisualElement.BackgroundColorProperty, Palette.Canvas)),
            Implicit<Label>(false, (Label.TextColorProperty, Palette.OnSurface), (Label.FontSizeProperty, 16d)),
            Implicit<Entry>(false,
                (Entry.TextColorProperty, Palette.OnSurface),
                (Entry.PlaceholderColorProperty, Palette.OnSurfaceVariant),
                (VisualElement.BackgroundColorProperty, Colors.Transparent),
                (Entry.FontSizeProperty, 16d),
                (VisualElement.MinimumHeightRequestProperty, 52d)),
            Implicit<Editor>(false,
                (Editor.TextColorProperty, Palette.OnSurface),
                (Editor.PlaceholderColorProperty, Palette.OnSurfaceVariant),
                (VisualElement.BackgroundColorProperty, Colors.Transparent),
                (Editor.FontSizeProperty, 16d)),
            Implicit<DatePicker>(false,
                (DatePicker.TextColorProperty, Palette.OnSurface),
                (VisualElement.BackgroundColorProperty, Colors.Transparent),
                (DatePicker.FontSizeProperty, 16d),
                (VisualElement.MinimumHeightRequestProperty, 52d)),
            Implicit<Switch>(false,
                (Switch.OnColorProperty, Palette.Gold),
                (Switch.ThumbColorProperty, Palette.OnSurface)),
            Implicit<ActivityIndicator>(false, (ActivityIndicator.ColorProperty, Palette.Gold)),
            Implicit<RefreshView>(false,
                (RefreshView.RefreshColorProperty, Palette.Gold),
                // Let the page's starfield show through; the flat canvas hides the native refresh layout's default fill.
                (VisualElement.BackgroundColorProperty, Themes.Current.Starfield ? Colors.Transparent : Palette.Canvas))
        };
        foreach (var kind in Enum.GetValues<ButtonKind>()) resources.Add(ButtonStyles.Key(kind), ButtonStyles.Create(kind));
        return resources;
    }

    private static Style Implicit<T>(bool derived, params (BindableProperty Property, object Value)[] setters)
    {
        var style = new Style(typeof(T)) { ApplyToDerivedTypes = derived };
        foreach (var (property, value) in setters) style.Setters.Add(new Setter { Property = property, Value = value });
        return style;
    }
}

public enum ButtonKind { Filled, Tonal, Outlined, Text, Destructive, DestructiveText }

public static class ButtonStyles
{
    public static string Key(ButtonKind kind) => "Button." + kind;

    public static Style Get(ButtonKind kind) => (Style)Application.Current!.Resources[Key(kind)];

    public static Style Create(ButtonKind kind)
    {
        var (background, text, border) = kind switch
        {
            ButtonKind.Filled => (Themes.Current.FilledButton, Themes.Current.OnFilledButton, Themes.Current.FilledButtonBorder),
            ButtonKind.Tonal => (Palette.GoldContainer, Palette.OnGoldContainer, null),
            ButtonKind.Outlined => (Colors.Transparent, Palette.Gold, Palette.Outline),
            ButtonKind.Destructive => (Palette.ErrorContainer, Palette.OnErrorContainer, null),
            ButtonKind.DestructiveText => (Colors.Transparent, Palette.Error, null),
            _ => (Colors.Transparent, Palette.Gold, null)
        };
        var flat = kind is ButtonKind.Text or ButtonKind.Outlined or ButtonKind.DestructiveText;
        var disabled = new VisualState
        {
            Name = VisualStateManager.CommonStates.Disabled,
            Setters =
            {
                new Setter { Property = VisualElement.BackgroundColorProperty, Value = flat ? Colors.Transparent : Palette.DisabledContainer },
                new Setter { Property = Button.TextColorProperty, Value = Palette.DisabledContent },
                new Setter { Property = Button.BorderColorProperty, Value = border is null ? Colors.Transparent : Palette.DisabledContainer }
            }
        };
        return new Style(typeof(Button))
        {
            Setters =
            {
                new Setter { Property = VisualElement.BackgroundColorProperty, Value = background },
                new Setter { Property = Button.TextColorProperty, Value = text },
                new Setter { Property = Button.FontFamilyProperty, Value = Fonts.Medium },
                new Setter { Property = Button.FontSizeProperty, Value = 15d },
                new Setter { Property = Button.CharacterSpacingProperty, Value = 0.1 },
                new Setter { Property = Button.CornerRadiusProperty, Value = (int)Themes.Radius(24) },
                new Setter { Property = Button.PaddingProperty, Value = kind is ButtonKind.Text or ButtonKind.DestructiveText ? new Thickness(12, 0) : new Thickness(24, 0) },
                new Setter { Property = VisualElement.MinimumHeightRequestProperty, Value = 48d },
                new Setter { Property = VisualElement.MinimumWidthRequestProperty, Value = 48d },
                new Setter { Property = Button.BorderWidthProperty, Value = border is null ? 0d : Themes.Current.CardStrokeThickness },
                new Setter { Property = Button.BorderColorProperty, Value = border ?? Colors.Transparent },
                new Setter
                {
                    Property = VisualStateManager.VisualStateGroupsProperty,
                    Value = new VisualStateGroupList
                    {
                        new VisualStateGroup
                        {
                            Name = nameof(VisualStateManager.CommonStates),
                            States = { new VisualState { Name = VisualStateManager.CommonStates.Normal }, disabled }
                        }
                    }
                }
            }
        };
    }

    public static Color ContentColor(ButtonKind kind) => kind switch
    {
        ButtonKind.Filled => Themes.Current.OnFilledButton,
        ButtonKind.Tonal => Palette.OnGoldContainer,
        ButtonKind.Destructive => Palette.OnErrorContainer,
        ButtonKind.DestructiveText => Palette.Error,
        _ => Palette.Gold
    };
}
