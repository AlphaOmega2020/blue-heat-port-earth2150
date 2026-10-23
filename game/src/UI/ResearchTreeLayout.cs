namespace Earth2150.UI;

/// <summary>
/// Places one tab of the research tree (Chassis, Waffen, Munition or Spezialausrüstung) as a left-to-right forest: a
/// topic's parent is its first prerequisite in the same tab, its column the depth below the tab's root, and every leaf
/// gets a row of its own with its parent beside its first child, so a line of upgrades reads along one row and a branch
/// goes down. The original's research topics form chains with at most one prerequisite in the same tab (one LC topic
/// has two; the other is drawn as a second line). Engine-free (tests/Earth2150.Controls.Tests).
/// </summary>
public static class ResearchTreeLayout
{
    /// <summary>A topic of the tab: its id and its prerequisites (any tab), in the original's order.</summary>
    public readonly record struct Topic(int Id, IReadOnlyList<int> Requires);

    /// <summary>Where a topic sits: column (depth) and row; <see cref="Parent"/> is its in-tab prerequisite or -1.</summary>
    public readonly record struct Place(int Column, int Row, int Parent);

    /// <summary>Columns and rows of the topics, in the order given (roots and children keep that order).</summary>
    public static Dictionary<int, Place> Arrange(IReadOnlyList<Topic> topics)
    {
        var ids = new HashSet<int>(topics.Select(t => t.Id));
        var parent = new Dictionary<int, int>();
        var children = new Dictionary<int, List<int>>();
        foreach (var topic in topics)
        {
            var p = topic.Requires.FirstOrDefault(r => r != topic.Id && ids.Contains(r), -1);
            // A loop through the tab (never in the original's rules) would hang the walk: such a topic becomes a root.
            if (p >= 0 && Reaches(p, topic.Id, topics))
                p = -1;
            parent[topic.Id] = p;
            if (p >= 0)
                (children.TryGetValue(p, out var list) ? list : children[p] = []).Add(topic.Id);
        }

        var places = new Dictionary<int, Place>();
        var row = 0;
        foreach (var topic in topics.Where(t => parent[t.Id] < 0))
            Walk(topic.Id, 0);
        return places;

        int Walk(int id, int column)
        {
            var first = -1;
            if (children.TryGetValue(id, out var list))
            {
                foreach (var child in list)
                {
                    var childRow = Walk(child, column + 1);
                    if (first < 0)
                        first = childRow;
                }
            }

            if (first < 0)
                first = row++;
            places[id] = new Place(column, first, parent[id]);
            return first;
        }
    }

    /// <summary>Whether <paramref name="from"/> reaches <paramref name="target"/> through in-tab first prerequisites.</summary>
    private static bool Reaches(int from, int target, IReadOnlyList<Topic> topics)
    {
        var byId = topics.ToDictionary(t => t.Id);
        var seen = new HashSet<int>();
        var current = from;
        while (byId.TryGetValue(current, out var topic) && seen.Add(current))
        {
            if (current == target)
                return true;
            current = topic.Requires.FirstOrDefault(r => r != current && byId.ContainsKey(r), -1);
            if (current < 0)
                return false;
        }

        return false;
    }

    /// <summary>Rows used (the tallest column of leaves).</summary>
    public static int RowCount(IReadOnlyDictionary<int, Place> places) => places.Count == 0 ? 0 : places.Values.Max(p => p.Row) + 1;

    /// <summary>Columns used.</summary>
    public static int ColumnCount(IReadOnlyDictionary<int, Place> places) => places.Count == 0 ? 0 : places.Values.Max(p => p.Column) + 1;
}
