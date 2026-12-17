using Microsoft.Maui.Controls.Shapes;
using TheaterLog.Client;

namespace TheaterLog.App.Design;

/// <summary>Factory helpers for the Material 3 building blocks every screen shares.</summary>
public static class Ui
{
    public static Label Text(string? text, TextRole role = TextRole.BodyLarge, Color? color = null)
    {
        var label = new Label { Text = text, TextColor = color ?? Palette.OnSurface };
        Typography.Apply(label, role);
        return label;
    }

    public static Label Secondary(string? text, TextRole role = TextRole.BodyMedium) => Text(text, role, Palette.OnSurfaceVariant);

    public static Label Heading(string text, TextRole role = TextRole.HeadlineMedium, SemanticHeadingLevel level = SemanticHeadingLevel.Level1)
    {
        var label = Text(text, role);
        SemanticProperties.SetHeadingLevel(label, level);
        return label;
    }

    public static Label Overline(string text)
    {
        var label = Text(null, TextRole.Overline, Palette.Heading);
        SemanticProperties.SetHeadingLevel(label, SemanticHeadingLevel.Level2);
        SetOverline(label, text);
        return label;
    }

    /// <summary>Sets an overline's text with the active scheme's decoration; screen readers hear only <paramref name="text"/>.</summary>
    public static void SetOverline(Label label, string text)
    {
        var scheme = Themes.Current;
        var decorated = scheme.OverlinePrefix.Length + scheme.OverlineSuffix.Length > 0 && text.Length > 0;
        label.Text = decorated ? scheme.OverlinePrefix + text.ToUpperInvariant() + scheme.OverlineSuffix : text.ToUpperInvariant();
        SemanticProperties.SetDescription(label, decorated ? text : null);
    }

    public static Button Button(string text, ButtonKind kind = ButtonKind.Filled, string? icon = null, EventHandler? clicked = null)
    {
        var button = new Button { Text = text, Style = ButtonStyles.Get(kind) };
        if (icon is not null)
        {
            var color = ButtonStyles.ContentColor(kind);
            button.ImageSource = Icons.Source(icon, color, 18);
            button.ContentLayout = new Microsoft.Maui.Controls.Button.ButtonContentLayout(Microsoft.Maui.Controls.Button.ButtonContentLayout.ImagePosition.Left, 8);
            button.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(VisualElement.IsEnabled))
                    button.ImageSource = Icons.Source(icon, button.IsEnabled ? color : Palette.DisabledContent, 18);
            };
        }
        if (clicked is not null) button.Clicked += clicked;
        return button;
    }

    public static ImageButton IconButton(string glyph, string description, EventHandler? clicked = null, Color? color = null,
        bool filled = false, Color? background = null)
    {
        var button = new ImageButton
        {
            Source = Icons.Source(glyph, color ?? Palette.OnSurfaceVariant, 24, filled),
            WidthRequest = 48,
            HeightRequest = 48,
            Padding = 12,
            CornerRadius = (int)Themes.Radius(24),
            BackgroundColor = background ?? Colors.Transparent
        };
        SemanticProperties.SetDescription(button, description);
        ToolTipProperties.SetText(button, description);
        if (clicked is not null) button.Clicked += clicked;
        return button;
    }

    /// <summary>
    /// Makes arbitrary content one activatable control: the content is hidden from accessibility and a transparent Material
    /// button on top supplies the ripple, focus and a single TalkBack description.
    /// </summary>
    public static PressableView Pressable(View content, string description, EventHandler clicked, double radius = 0, string? hint = null)
    {
        var pressable = new PressableView(radius) { Body = content, Description = description, Hint = hint };
        pressable.Clicked += clicked;
        return pressable;
    }

    public static Border Card(View content, Thickness? padding = null, Color? background = null, double radius = Theme.CardRadius) => new()
    {
        Content = content,
        Padding = padding ?? new Thickness(16),
        BackgroundColor = background ?? Palette.SurfaceLow,
        Stroke = Palette.Hairline,
        StrokeThickness = Themes.Current.CardStrokeThickness,
        StrokeShape = new RoundRectangle { CornerRadius = Themes.Radius(radius) }
    };

    public static BoxView Divider() => new() { HeightRequest = 1, Color = Palette.OutlineVariant, Margin = new Thickness(16, 0) };

    /// <summary>A grouped list section: an overline heading above a card of rows separated by dividers.</summary>
    public static View Section(string? title, IEnumerable<View> rows, string? footer = null)
    {
        var list = new VerticalStackLayout();
        foreach (var row in rows)
        {
            if (list.Count > 0) list.Add(Divider());
            list.Add(row);
        }
        var section = new VerticalStackLayout { Spacing = 10 };
        if (title is not null) section.Add(Overline(title));
        section.Add(Card(list, new Thickness(0, 4)));
        if (footer is not null) section.Add(Secondary(footer, TextRole.BodySmall).WithMargin(new Thickness(16, 0)));
        return section;
    }

    /// <summary>A Material list item with an optional leading icon, supporting text and trailing view.</summary>
    public static Grid ListItem(string title, string? supporting = null, string? icon = null, View? trailing = null,
        Color? titleColor = null, Color? iconColor = null)
    {
        var grid = new Grid
        {
            ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)],
            ColumnSpacing = 16,
            Padding = new Thickness(16, 12),
            MinimumHeightRequest = 56
        };
        if (icon is not null) grid.Add(Icons.Glyph(icon, iconColor ?? Palette.OnSurfaceVariant), 0);
        var text = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center };
        text.Add(Text(title, TextRole.BodyLarge, titleColor));
        if (!string.IsNullOrEmpty(supporting)) text.Add(Secondary(supporting));
        grid.Add(text, 1);
        if (trailing is not null)
        {
            trailing.VerticalOptions = LayoutOptions.Center;
            grid.Add(trailing, 2);
        }
        return grid;
    }

    /// <summary>A tappable list item; the whole row is one accessible button.</summary>
    public static View ActionItem(string title, string? supporting, string icon, EventHandler clicked, bool destructive = false,
        bool chevron = false)
    {
        var color = destructive ? Palette.Error : null;
        var row = ListItem(title, supporting, icon, chevron ? Icons.Glyph(Icons.ChevronRight, Palette.OnSurfaceVariant) : null, color,
            destructive ? Palette.Error : Palette.Gold);
        return Pressable(row, supporting is null ? title : $"{title}. {supporting}", clicked);
    }

    public static Button Chip(string text, bool selected, EventHandler clicked, string? icon = null)
    {
        var chip = new Button
        {
            Text = text,
            Style = ButtonStyles.Get(selected ? ButtonKind.Tonal : ButtonKind.Outlined),
            CornerRadius = (int)Themes.Radius(8),
            MinimumHeightRequest = 40,
            HeightRequest = 40,
            Padding = new Thickness(16, 0),
            FontSize = 14,
            TextColor = selected ? Palette.OnGoldContainer : Palette.OnSurface,
            BorderColor = selected ? Colors.Transparent : Palette.Outline
        };
        var glyph = selected ? Icons.Check : icon;
        if (glyph is not null)
        {
            chip.ImageSource = Icons.Source(glyph, selected ? Palette.OnGoldContainer : Palette.OnSurfaceVariant, 18);
            chip.ContentLayout = new Microsoft.Maui.Controls.Button.ButtonContentLayout(Microsoft.Maui.Controls.Button.ButtonContentLayout.ImagePosition.Left, 8);
        }
        if (selected) SemanticProperties.SetDescription(chip, text + ", selected");
        chip.Clicked += clicked;
        return chip;
    }

    /// <summary>Gold stars for a half-star rating, described as text for screen readers.</summary>
    public static Label Stars(int? halfStars, double size = 18)
    {
        var text = new FormattedString();
        for (var star = 1; star <= 5; star++)
        {
            var value = halfStars ?? 0;
            var (glyph, filled) = value >= star * 2 ? (Icons.Star, true) : value == star * 2 - 1 ? (Icons.StarHalf, true) : (Icons.Star, false);
            text.Spans.Add(new Span
            {
                Text = glyph,
                FontFamily = filled ? Fonts.SymbolsFilled : Fonts.Symbols,
                FontSize = size,
                TextColor = filled ? Palette.Gold : Palette.Outline
            });
        }
        var label = new Label { FormattedText = text, FontAutoScalingEnabled = false, LineHeight = 1 };
        SemanticProperties.SetDescription(label, DiaryMath.StarsText(halfStars));
        return label;
    }

    /// <summary>The compact "★ 3.5" rating used on feed cards.</summary>
    public static Label CompactRating(int halfStars)
    {
        var stars = DiaryMath.Stars(halfStars) ?? 0;
        var label = new Label
        {
            FormattedText = new FormattedString
            {
                Spans =
                {
                    new Span { Text = Icons.Star + " ", FontFamily = Fonts.SymbolsFilled, FontSize = 16, TextColor = Palette.Gold },
                    new Span { Text = stars.ToString("0.#", System.Globalization.CultureInfo.CurrentCulture), FontFamily = Fonts.Medium, FontSize = 14, TextColor = Palette.Gold }
                }
            },
            VerticalTextAlignment = TextAlignment.Center
        };
        SemanticProperties.SetDescription(label, DiaryMath.StarsText(halfStars));
        return label;
    }

    public static View EmptyState(string glyph, string title, string body, View? action = null)
    {
        var badge = new Border
        {
            WidthRequest = 88,
            HeightRequest = 88,
            HorizontalOptions = LayoutOptions.Center,
            BackgroundColor = Palette.GoldContainer,
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = Themes.Radius(44) },
            Content = Icons.Glyph(glyph, Palette.Gold, 40)
        };
        var stack = new VerticalStackLayout
        {
            Spacing = 12,
            Padding = new Thickness(24, 32),
            HorizontalOptions = LayoutOptions.Fill,
            Children =
            {
                badge,
                Heading(title, TextRole.HeadlineSmall, SemanticHeadingLevel.Level2).Centered(),
                Secondary(body, TextRole.BodyLarge).Centered()
            }
        };
        if (action is not null)
        {
            action.HorizontalOptions = LayoutOptions.Center;
            action.Margin = new Thickness(0, 8, 0, 0);
            stack.Add(action);
        }
        return stack;
    }

    public static View Attribution()
    {
        var link = Button("Visit The Movie Database", ButtonKind.Text, Icons.OpenInNew, async (_, _) =>
        {
            try { await Browser.Default.OpenAsync("https://www.themoviedb.org", BrowserLaunchMode.SystemPreferred); }
            catch (Exception) { /* No browser is installed; the text attribution still stands. */ }
        });
        link.HorizontalOptions = LayoutOptions.Start;
        link.Margin = new Thickness(-12, 0, 0, 0);
        return new VerticalStackLayout
        {
            Spacing = 4,
            Margin = new Thickness(0, 16, 0, 8),
            Children =
            {
                Text("Movie metadata & artwork by TMDB", TextRole.LabelLarge, Palette.OnSurfaceVariant),
                Secondary("This application uses TMDB and the TMDB APIs but is not endorsed, certified, or otherwise approved by TMDB.", TextRole.BodySmall),
                link
            }
        };
    }

    public static Label Centered(this Label label)
    {
        label.HorizontalTextAlignment = TextAlignment.Center;
        return label;
    }

    public static T WithMargin<T>(this T view, Thickness margin) where T : View
    {
        view.Margin = margin;
        return view;
    }

    public static T Lines<T>(this T label, int max) where T : Label
    {
        label.MaxLines = max;
        label.LineBreakMode = LineBreakMode.TailTruncation;
        return label;
    }
}

/// <summary>
/// Makes arbitrary content one activatable control: the content is hidden from accessibility and a transparent Material
/// button on top supplies the ripple, focus and a single TalkBack description. Views added after <see cref="Body"/>
/// sit above the overlay and stay independently tappable.
/// </summary>
public class PressableView : Grid
{
    private readonly int cornerRadius;
    private Button overlay;
    private View? body;

    public PressableView(double radius = 0)
    {
        cornerRadius = (int)Themes.Radius(radius);
        overlay = CreateOverlay();
        Add(overlay);
    }

    private Button CreateOverlay(string? automationId = null)
    {
        var button = new Button
        {
            AutomationId = automationId,
            BackgroundColor = Colors.Transparent,
            BorderWidth = 0,
            CornerRadius = cornerRadius,
            Padding = 0,
            MinimumHeightRequest = 0,
            MinimumWidthRequest = 0,
            Text = ""
        };
        button.Clicked += OnOverlayClicked;
        return button;
    }

    private void OnOverlayClicked(object? sender, EventArgs e) => Clicked?.Invoke(this, e);

    public event EventHandler? Clicked;

    public string? ActionAutomationId
    {
        set
        {
            if (overlay.AutomationId == value) return;
            if (overlay.AutomationId is null)
            {
                overlay.AutomationId = value;
                return;
            }

            // AutomationId is immutable; recycled cards need a new button when their target changes.
            var replacement = CreateOverlay(value);
            SemanticProperties.SetDescription(replacement, SemanticProperties.GetDescription(overlay));
            SemanticProperties.SetHint(replacement, SemanticProperties.GetHint(overlay));
            var index = Children.IndexOf(overlay);
            overlay.Clicked -= OnOverlayClicked;
            overlay = replacement;
            Children[index] = replacement;
        }
    }

    public View? Body
    {
        get => body;
        set
        {
            if (body is not null) Remove(body);
            body = value;
            if (value is null) return;
            AutomationProperties.SetExcludedWithChildren(value, true);
            Insert(0, value);
        }
    }

    public string? Description
    {
        set => SemanticProperties.SetDescription(overlay, value);
    }

    public string? Hint
    {
        set => SemanticProperties.SetHint(overlay, value);
    }
}

/// <summary>A labelled outlined text field: persistent label, focus ring and supporting or error text.</summary>
public sealed class Field : VerticalStackLayout
{
    private readonly Border frame;
    private readonly Label support;
    private readonly Label title;
    private readonly string? help;

    public Field(string label, View input, string? help = null)
    {
        this.help = help;
        Spacing = 6;
        frame = new Border
        {
            Content = input,
            Padding = new Thickness(12, 0),
            BackgroundColor = Palette.SurfaceLow,
            Stroke = Palette.Outline,
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = Themes.Radius(12) }
        };
        support = Ui.Secondary(help, TextRole.BodySmall);
        support.IsVisible = help is not null;
        title = Ui.Text(label, TextRole.LabelLarge, Palette.OnSurfaceVariant);
        Add(title);
        Add(frame);
        Add(support);
        input.Focused += (_, _) => { frame.Stroke = Palette.Gold; frame.StrokeThickness = 2; };
        input.Unfocused += (_, _) => { frame.Stroke = Palette.Outline; frame.StrokeThickness = 1; };
    }

    public string Label
    {
        get => title.Text;
        set => title.Text = value;
    }

    public string? Support
    {
        set
        {
            support.Text = value ?? help;
            support.TextColor = value is null ? Palette.OnSurfaceVariant : Palette.Error;
            support.IsVisible = support.Text is not null;
        }
    }
}

/// <summary>A Material 3 segmented button with single selection.</summary>
public sealed class SegmentedControl : Border
{
    private readonly List<Button> buttons = [];
    private string[] options = [];
    private int selected;

    public SegmentedControl(params string[] options)
    {
        Stroke = Palette.Outline;
        StrokeThickness = 1;
        StrokeShape = new RoundRectangle { CornerRadius = Themes.Radius(20) };
        HeightRequest = 44;
        SetOptions(options);
    }

    public IReadOnlyList<string> Options => options;

    /// <summary>Replaces the segments. A selection beyond the new range moves to the first segment and is reported.</summary>
    public void SetOptions(params string[] options)
    {
        if (this.options.SequenceEqual(options)) return;
        this.options = options;
        buttons.Clear();
        var grid = new Grid { ColumnSpacing = 0 };
        for (var i = 0; i < options.Length; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            var index = i;
            var button = new Button
            {
                Text = options[i],
                CornerRadius = 0,
                FontFamily = Fonts.Medium,
                FontSize = 14,
                Padding = new Thickness(8, 0),
                MinimumHeightRequest = 44,
                BorderWidth = 0
            };
            button.Clicked += (_, _) => SelectedIndex = index;
            buttons.Add(button);
            grid.Add(button, i);
            if (i > 0) grid.Add(new BoxView { WidthRequest = 1, Color = Palette.Outline, HorizontalOptions = LayoutOptions.Start }, i);
        }
        Content = grid;
        if (selected >= options.Length) SelectedIndex = 0;
        else Update();
    }

    public event EventHandler<int>? SelectionChanged;

    public int SelectedIndex
    {
        get => selected;
        set
        {
            if (value == selected) return;
            selected = value;
            Update();
            SelectionChanged?.Invoke(this, value);
        }
    }

    private void Update()
    {
        for (var i = 0; i < buttons.Count; i++)
        {
            var on = i == selected;
            var button = buttons[i];
            button.BackgroundColor = on ? Palette.GoldContainer : Colors.Transparent;
            button.TextColor = on ? Palette.OnGoldContainer : Palette.OnSurface;
            // Three segments leave no room for the check on narrow phones; the fill still marks the selection.
            button.ImageSource = on && buttons.Count <= 2 ? Icons.Source(Icons.Check, Palette.OnGoldContainer, 18) : null;
            button.ContentLayout = new Button.ButtonContentLayout(Button.ButtonContentLayout.ImagePosition.Left, 6);
            SemanticProperties.SetDescription(button, on ? options[i] + ", selected" : options[i]);
        }
    }
}

/// <summary>Poster or backdrop artwork over a tinted-to-canvas placeholder, clipped to a rounded rectangle.</summary>
public sealed class Artwork : Border
{
    private static Brush Placeholder() => new LinearGradientBrush(
        [new GradientStop(Themes.Current.ArtworkTint, 0), new GradientStop(Palette.Canvas, 1)], new Point(0, 0), new Point(1, 1));

    private readonly Image image = new() { Aspect = Aspect.AspectFill };
    private readonly Label glyph;
    private string? url;

    public Artwork(double radius = 16, double glyphSize = 32)
    {
        StrokeShape = new RoundRectangle { CornerRadius = Themes.Radius(radius) };
        Stroke = Palette.Hairline;
        StrokeThickness = 1;
        Background = Placeholder();
        glyph = Icons.Glyph(Icons.Movie, Palette.OnSurfaceVariant.WithAlpha(0.6f), glyphSize);
        Content = new Grid { Children = { glyph, image } };
        AutomationProperties.SetIsInAccessibleTree(this, false);
    }

    public string? Url
    {
        get => url;
        set
        {
            if (value == url) return;
            url = value;
            image.Source = value is null ? null : ImageSource.FromUri(new Uri(value));
        }
    }

    /// <summary>Height as a multiple of the available width; resolved during measure so list cells size in a single pass.</summary>
    public double AspectRatio { get; init; }

    protected override Size MeasureOverride(double widthConstraint, double heightConstraint)
    {
        if (AspectRatio <= 0 || double.IsInfinity(widthConstraint))
            return base.MeasureOverride(widthConstraint, heightConstraint);
        var height = Math.Round((widthConstraint - Margin.HorizontalThickness) * AspectRatio) + Margin.VerticalThickness;
        base.MeasureOverride(widthConstraint, height);
        return new Size(widthConstraint, height);
    }

    public static Artwork Poster(Movie? movie, double width, double radius = 12)
    {
        var art = new Artwork(radius, Math.Max(20, width / 3)) { WidthRequest = width, HeightRequest = width * 1.5 };
        art.Url = movie?.PosterUrl("w342");
        return art;
    }
}

/// <summary>A Material snackbar shown at the bottom of a page and announced to screen readers.</summary>
public sealed class Snackbar : Border
{
    private readonly Label message = Ui.Text(null, TextRole.BodyMedium, Palette.Canvas);
    private CancellationTokenSource? hide;

    public Snackbar()
    {
        IsVisible = false;
        Opacity = 0;
        BackgroundColor = Palette.OnSurface;
        StrokeThickness = 0;
        StrokeShape = new RoundRectangle { CornerRadius = Themes.Radius(8) };
        Padding = new Thickness(16, 14);
        Margin = new Thickness(16, 16, 16, 24);
        VerticalOptions = LayoutOptions.End;
        Content = message;
        InputTransparent = true;
    }

    public async void Show(string text)
    {
        hide?.Cancel();
        var cancel = hide = new CancellationTokenSource();
        message.Text = text;
        IsVisible = true;
        SemanticScreenReader.Default.Announce(text);
        await this.FadeToAsync(1, 150);
        try { await Task.Delay(4000, cancel.Token); }
        catch (TaskCanceledException) { return; }
        await this.FadeToAsync(0, 200);
        if (!cancel.IsCancellationRequested) IsVisible = false;
    }
}
