namespace TheaterLog.Client;

/// <summary>Session-only circle summaries, discarded whenever the current access scope changes.</summary>
public sealed class CircleWrappedCache
{
    private string? scope;
    private readonly Dictionary<int, Wrapped> years = [];

    public void SetScope(string current)
    {
        if (scope == current) return;
        years.Clear();
        scope = current;
    }

    public Wrapped? Get(string current, int year)
    {
        SetScope(current);
        return current.Length > 0 && years.TryGetValue(year, out var summary) ? summary : null;
    }

    public void Store(string current, int year, Wrapped summary)
    {
        SetScope(current);
        if (current.Length > 0) years[year] = summary;
    }
}
