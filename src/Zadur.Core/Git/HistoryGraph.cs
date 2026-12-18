namespace Zadur.Core.Git;

public sealed record GraphRow(
    GitCommit Commit,
    int Lane,
    List<int> Passing,
    List<int> Incoming,
    List<int> Outgoing,
    bool IsMain,
    List<string> Branches,
    List<Milestone> Milestones)
{
    public string Id => Commit.Hash;
    public bool IsMerge => Commit.Parents.Count > 1;
}

public static class HistoryLayout
{
    public static List<(int Lane, List<int> Passing, List<int> Incoming, List<int> Outgoing)> ComputeRows(
        IReadOnlyList<GitCommit> commits,
        string? reservedMainTip = null)
    {
        var lanes = new List<string?>();
        if (reservedMainTip is not null)
            lanes.Add(reservedMainTip);

        var waitingForReserved = reservedMainTip is not null;
        var result = new List<(int, List<int>, List<int>, List<int>)>(commits.Count);

        foreach (var commit in commits)
        {
            var before = lanes.ToList();
            var incoming = new List<int>();
            for (var i = 0; i < before.Count; i++)
                if (before[i] == commit.Hash) incoming.Add(i);

            int lane;
            if (incoming.Count > 0)
            {
                lane = incoming[0];
            }
            else
            {
                var freeIdx = before.FindIndex(x => x is null);
                lane = freeIdx >= 0 ? freeIdx : before.Count;
            }

            var passing = new List<int>();
            for (var i = 0; i < before.Count; i++)
                if (before[i] is not null && before[i] != commit.Hash) passing.Add(i);

            if (waitingForReserved)
            {
                passing.Remove(0);
                if (commit.Hash == reservedMainTip)
                {
                    incoming.Remove(0);
                    waitingForReserved = false;
                }
            }

            var after = before.ToList();
            foreach (var idx in incoming) after[idx] = null;
            while (after.Count <= lane) after.Add(null);

            var outgoing = new List<int>();
            for (var pIdx = 0; pIdx < commit.Parents.Count; pIdx++)
            {
                var parent = commit.Parents[pIdx];
                if (pIdx == 0)
                {
                    after[lane] = parent;
                    outgoing.Add(lane);
                }
                else
                {
                    var existing = after.FindIndex(x => x == parent);
                    if (existing >= 0)
                    {
                        outgoing.Add(existing);
                    }
                    else
                    {
                        var free = after.FindIndex(x => x is null);
                        if (free >= 0)
                        {
                            after[free] = parent;
                            outgoing.Add(free);
                        }
                        else
                        {
                            after.Add(parent);
                            outgoing.Add(after.Count - 1);
                        }
                    }
                }
            }

            while (after.Count > 0 && after[^1] is null)
                after.RemoveAt(after.Count - 1);

            lanes = after;
            result.Add((lane, passing, incoming, outgoing));
        }

        return result;
    }
}
