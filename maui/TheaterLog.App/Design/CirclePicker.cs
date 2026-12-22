namespace TheaterLog.App.Design;

/// <summary>One row per circle with a switch, used to pick which circles a log or wishlist share goes to.</summary>
public sealed class CirclePicker : ContentView
{
    public sealed record Option(string Id, string Label, string? Supporting);

    private readonly VerticalStackLayout rows = new() { Spacing = 0 };
    private readonly Dictionary<string, Switch> toggles = new(StringComparer.Ordinal);
    private IReadOnlyList<Option> options = [];
    private bool quiet;

    public CirclePicker() => Content = rows;

    public event EventHandler? Changed;

    /// <summary>Selected circle IDs in display order.</summary>
    public IReadOnlyList<string> Selected => options.Where(o => IsSelected(o.Id)).Select(o => o.Id).ToList();

    public bool IsSelected(string id) => toggles.TryGetValue(id, out var toggle) && toggle.IsToggled;

    /// <summary>Rebuilds rows only when the circles or their text change; selections survive a rebuild.</summary>
    public void SetOptions(IReadOnlyList<Option> next)
    {
        if (options.SequenceEqual(next)) return;
        var selected = Selected.ToHashSet(StringComparer.Ordinal);
        options = next;
        toggles.Clear();
        rows.Clear();
        for (var i = 0; i < next.Count; i++)
        {
            var option = next[i];
            var toggle = new Switch { IsToggled = selected.Contains(option.Id), AutomationId = $"ShareCircle-{i}" };
            SemanticProperties.SetDescription(toggle, $"Share with {option.Label}");
            toggle.Toggled += (_, _) => { if (!quiet) Changed?.Invoke(this, EventArgs.Empty); };
            toggles[option.Id] = toggle;
            var row = Ui.ListItem(option.Label, option.Supporting, Icons.Group, toggle, iconColor: Palette.Gold);
            var tap = new TapGestureRecognizer();
            tap.Tapped += (_, _) => { if (toggle.IsEnabled) toggle.IsToggled = !toggle.IsToggled; };
            row.GestureRecognizers.Add(tap);
            if (i > 0) rows.Add(Ui.Divider());
            rows.Add(row);
        }
    }

    /// <summary>Replaces the selection without raising <see cref="Changed"/>.</summary>
    public void Select(IEnumerable<string> ids)
    {
        var wanted = ids.ToHashSet(StringComparer.Ordinal);
        quiet = true;
        try { foreach (var (id, toggle) in toggles) toggle.IsToggled = wanted.Contains(id); }
        finally { quiet = false; }
    }

    public void Deselect(string id)
    {
        if (toggles.TryGetValue(id, out var toggle)) toggle.IsToggled = false;
    }
}
