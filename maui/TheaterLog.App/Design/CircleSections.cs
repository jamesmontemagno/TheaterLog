namespace TheaterLog.App.Design;

/// <summary>Android's native Material segmented single-selection control.</summary>
public sealed class CircleSections : View
{
    public static readonly BindableProperty SelectedIndexProperty = BindableProperty.Create(
        nameof(SelectedIndex), typeof(int), typeof(CircleSections), 0,
        propertyChanged: (view, _, value) => ((CircleSections)view).SelectionChanged?.Invoke(view, (int)value));

    public CircleSections() => MinimumHeightRequest = 48;
    public event EventHandler<int>? SelectionChanged;
    public int SelectedIndex
    {
        get => (int)GetValue(SelectedIndexProperty);
        set => SetValue(SelectedIndexProperty, value);
    }
}
