namespace TheaterLog.App.Design;

/// <summary>
/// Material Symbols Rounded glyphs. Both bundled fonts are subsets: add the name to the subsetting list in
/// <c>docs/android-design.md</c> and rebuild the fonts before using a new glyph.
/// </summary>
public static class Icons
{
    public const string Groups = "\uf233";
    public const string Search = "\uef7a";
    public const string AddCircle = "\ue990";
    public const string Ticket = "\ue638";
    public const string Settings = "\ue8b8";
    public const string Star = "\uf09a";
    public const string StarHalf = "\ue839";
    public const string Favorite = "\ue87e";
    public const string Gift = "\ue8f6";
    public const string Lock = "\ue899";
    public const string Group = "\uea21";
    public const string Share = "\ue80d";
    public const string Sync = "\ue627";
    public const string Schedule = "\uefd6";
    public const string Warning = "\uf083";
    public const string Error = "\uf8b6";
    public const string CloudDone = "\ue2bf";
    public const string CloudOff = "\ue2c1";
    public const string WifiOff = "\ue648";
    public const string Edit = "\uf097";
    public const string Delete = "\ue92e";
    public const string DeleteForever = "\ue92b";
    public const string Save = "\ue161";
    public const string Check = "\ue668";
    public const string Close = "\ue5cd";
    public const string Refresh = "\ue5d5";
    public const string Key = "\ue73c";
    public const string KeyOff = "\ueb84";
    public const string Visibility = "\ue8f4";
    public const string VisibilityOff = "\ue8f5";
    public const string Copy = "\ue14d";
    public const string PersonOff = "\ue510";
    public const string Movie = "\ue404";
    public const string Theaters = "\ue8da";
    public const string Location = "\uf1db";
    public const string Home = "\ue9b2";
    public const string Calendar = "\ue935";
    public const string Review = "\ue560";
    public const string Slideshow = "\ue41b";
    public const string Restart = "\uf053";
    public const string Info = "\ue88e";
    public const string CheckCircle = "\uf0be";
    public const string Description = "\ue873";
    public const string OpenInNew = "\ue89e";
    public const string Autorenew = "\ue863";
    public const string LinkOff = "\ue16f";
    public const string Logout = "\ue9ba";
    public const string PersonRemove = "\uef66";
    public const string Swap = "\ue8d4";
    public const string Premium = "\ue7af";
    public const string PersonAdd = "\uea4d";
    public const string GroupAdd = "\ue7f0";
    public const string Person = "\uf0d3";
    public const string MoreVert = "\ue5d4";
    public const string ExpandMore = "\ue5cf";
    public const string ExpandLess = "\ue5ce";
    public const string ChevronRight = "\ue5cc";
    public const string ArrowForward = "\ue5c8";
    public const string History = "\ue8b3";
    public const string Upcoming = "\uf07e";
    public const string Download = "\uf090";
    public const string ArrowBack = "\ue5c4";
    public const string Add = "\ue145";

    public static FontImageSource Source(string glyph, Color? color = null, double size = 24, bool filled = false) => new()
    {
        Glyph = glyph,
        FontFamily = filled ? Fonts.SymbolsFilled : Fonts.Symbols,
        Color = color ?? Palette.OnSurface,
        Size = size,
        FontAutoScalingEnabled = false
    };

    /// <summary>A decorative glyph. It is hidden from accessibility; describe the surrounding control instead.</summary>
    public static Label Glyph(string glyph, Color? color = null, double size = 24, bool filled = false)
    {
        var label = new Label
        {
            Text = glyph,
            FontFamily = filled ? Fonts.SymbolsFilled : Fonts.Symbols,
            FontSize = size,
            FontAutoScalingEnabled = false,
            TextColor = color ?? Palette.OnSurface,
            HorizontalTextAlignment = TextAlignment.Center,
            VerticalTextAlignment = TextAlignment.Center,
            LineHeight = 1
        };
        AutomationProperties.SetIsInAccessibleTree(label, false);
        return label;
    }
}
