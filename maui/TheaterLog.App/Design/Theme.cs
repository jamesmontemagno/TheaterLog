namespace TheaterLog.App.Design;

/// <summary>
/// Dark Material 3 color roles for the black-and-gold TheaterLog identity. Keep in sync with
/// <c>Platforms/Android/Resources/values/colors.xml</c>, which themes native widgets and dialogs.
/// </summary>
public static class Palette
{
    public static readonly Color Canvas = Color.FromArgb("#090A0F");
    public static readonly Color SurfaceLow = Color.FromArgb("#111219");
    public static readonly Color Surface = Color.FromArgb("#181A22");
    public static readonly Color SurfaceHigh = Color.FromArgb("#21232C");
    public static readonly Color SurfaceHighest = Color.FromArgb("#2B2D37");
    public static readonly Color Gold = Color.FromArgb("#FFC25C");
    public static readonly Color OnGold = Color.FromArgb("#090A0F");
    public static readonly Color GoldContainer = Color.FromArgb("#3C2F1B");
    public static readonly Color OnGoldContainer = Color.FromArgb("#FFDEA8");
    public static readonly Color OnSurface = Color.FromArgb("#F5F5F7");
    public static readonly Color OnSurfaceVariant = Color.FromArgb("#BABCC7");
    public static readonly Color Outline = Color.FromArgb("#8E9099");
    public static readonly Color OutlineVariant = Color.FromArgb("#2E3039");
    public static readonly Color Error = Color.FromArgb("#FFB4AB");
    public static readonly Color OnError = Color.FromArgb("#690005");
    public static readonly Color ErrorContainer = Color.FromArgb("#93000A");
    public static readonly Color OnErrorContainer = Color.FromArgb("#FFDAD6");
    public static readonly Color DisabledContainer = OnSurface.WithAlpha(0.12f);
    public static readonly Color DisabledContent = OnSurface.WithAlpha(0.38f);
    public static readonly Color Hairline = Colors.White.WithAlpha(0.08f);
}

public static class Fonts
{
    public const string Serif = "Serif";
    public const string Medium = "sans-serif-medium";
    public const string Mono = "monospace";
    public const string Symbols = "Symbols";
    public const string SymbolsFilled = "SymbolsFilled";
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
                (VisualElement.BackgroundColorProperty, Palette.Canvas))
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
            ButtonKind.Filled => (Palette.Gold, Palette.OnGold, (Color?)null),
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
                new Setter { Property = Button.CornerRadiusProperty, Value = 24 },
                new Setter { Property = Button.PaddingProperty, Value = kind is ButtonKind.Text or ButtonKind.DestructiveText ? new Thickness(12, 0) : new Thickness(24, 0) },
                new Setter { Property = VisualElement.MinimumHeightRequestProperty, Value = 48d },
                new Setter { Property = VisualElement.MinimumWidthRequestProperty, Value = 48d },
                new Setter { Property = Button.BorderWidthProperty, Value = border is null ? 0d : 1d },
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
        ButtonKind.Filled => Palette.OnGold,
        ButtonKind.Tonal => Palette.OnGoldContainer,
        ButtonKind.Destructive => Palette.OnErrorContainer,
        ButtonKind.DestructiveText => Palette.Error,
        _ => Palette.Gold
    };
}
