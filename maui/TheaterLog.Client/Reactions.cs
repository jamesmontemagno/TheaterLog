namespace TheaterLog.Client;

/// <summary>One emoji on a log with everyone who left it, ready for display.</summary>
public sealed record ReactionGroup(string Kind, string Emoji, string Label, IReadOnlyList<string> Names, bool Mine)
{
    public int Count => Names.Count;
    public string AccessibilityText => $"{Label}, {Count}: {string.Join(", ", Names)}";
}

/// <summary>Circle members' emoji reactions on a friend's log (distinct from the author's own verdict).</summary>
public static class ReactionPresentation
{
    public static IReadOnlyList<string> Kinds => ReactionKinds.All;

    public static string Emoji(string kind) => kind switch
    {
        ReactionKinds.Popcorn => "🍿",
        ReactionKinds.Heart => "❤️",
        ReactionKinds.Laugh => "😂",
        ReactionKinds.Wow => "😮",
        ReactionKinds.Sad => "😢",
        ReactionKinds.Clap => "👏",
        _ => ""
    };

    public static string Label(string kind) => kind switch
    {
        ReactionKinds.Popcorn => "Popcorn",
        ReactionKinds.Heart => "Love",
        ReactionKinds.Laugh => "Laugh",
        ReactionKinds.Wow => "Wow",
        ReactionKinds.Sad => "Sad",
        ReactionKinds.Clap => "Applause",
        _ => kind
    };

    /// <summary>Groups reactions in the fixed emoji order, ignoring kinds this build doesn't know.</summary>
    public static IReadOnlyList<ReactionGroup> Group(IReadOnlyList<FeedReaction>? reactions, string? me) =>
        Kinds.Select(kind =>
        {
            var matching = (reactions ?? []).Where(r => r.Kind == kind).ToList();
            return new ReactionGroup(kind, Emoji(kind), Label(kind),
                matching.Select(r => r.IdentityId == me ? "You" : r.DisplayName).ToList(), matching.Any(r => r.IdentityId == me));
        }).Where(g => g.Count > 0).ToList();

    public static string? Mine(IReadOnlyList<FeedReaction>? reactions, string? me) =>
        reactions?.FirstOrDefault(r => r.IdentityId == me)?.Kind;

    /// <summary>The next kind to send: tapping your current emoji clears it, any other swaps to it.</summary>
    public static string? Toggle(IReadOnlyList<FeedReaction>? reactions, string? me, string kind) =>
        Mine(reactions, me) == kind ? null : kind;

    /// <summary>Optimistically applies <paramref name="kind"/> (or clears it) for <paramref name="me"/>.</summary>
    public static IReadOnlyList<FeedReaction> Apply(IReadOnlyList<FeedReaction>? reactions, string me, string displayName, string? kind)
    {
        var others = (reactions ?? []).Where(r => r.IdentityId != me).ToList();
        if (kind is not null) others.Add(new FeedReaction(me, displayName, kind));
        return others;
    }
}
