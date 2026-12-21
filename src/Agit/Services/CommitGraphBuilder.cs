using Agit.Models;

namespace Agit.Services;

public sealed record GraphEdge(int FromLane, int ToLane, int ColorIndex, bool IsDashed = false);

public sealed record CommitGraphRow(
    int CommitLane,
    int CommitColorIndex,
    int MaxLaneCount,
    bool IsMerge,
    bool IsUncommitted,
    bool IsIncoming,
    IReadOnlyList<GraphEdge> TopEdges,
    IReadOnlyList<GraphEdge> BottomEdges);

public static class CommitGraphBuilder
{
    private const int PaletteSize = 7;

    private sealed record ActiveLane(string ExpectedSha, int ColorIndex, bool IsDashed = false);

    public static IReadOnlyList<CommitGraphRow> Build(IReadOnlyList<CommitEntry> commits)
    {
        if (commits.Count == 0)
        {
            return [];
        }

        var rows = new List<CommitGraphRow>(commits.Count);
        var activeLanes = new List<ActiveLane?>();
        var nextColor = 0;

        int AllocateColor()
        {
            var color = nextColor % PaletteSize;
            nextColor++;
            return color;
        }

        int FindOrAllocateLane(int? preferredLane = null)
        {
            if (preferredLane is int pref && pref >= 0 && pref < activeLanes.Count && activeLanes[pref] is null)
            {
                return pref;
            }

            for (var i = 0; i < activeLanes.Count; i++)
            {
                if (activeLanes[i] is null)
                {
                    return i;
                }
            }

            activeLanes.Add(null);
            return activeLanes.Count - 1;
        }

        for (var idx = 0; idx < commits.Count; idx++)
        {
            var commit = commits[idx];
            var topEdges = new List<GraphEdge>();
            var bottomEdges = new List<GraphEdge>();

            // Determine effective parents (virtual "Not committed" connects down to HEAD commit).
            IReadOnlyList<string> parents;
            if (commit.IsUncommitted)
            {
                var headCommit = commits.Skip(idx + 1).FirstOrDefault(c => !c.IsUncommitted && !c.IsIncoming);
                parents = headCommit is not null ? [headCommit.FullSha] : [];
            }
            else
            {
                parents = commit.Parents;
            }

            // 1. Find lanes expecting this commit.
            var matchingLanes = new List<int>();
            for (var lane = 0; lane < activeLanes.Count; lane++)
            {
                var state = activeLanes[lane];
                if (state is not null && string.Equals(state.ExpectedSha, commit.FullSha, StringComparison.Ordinal))
                {
                    matchingLanes.Add(lane);
                }
            }

            int commitLane;
            int commitColor;

            if (matchingLanes.Count > 0)
            {
                commitLane = matchingLanes[0];
                commitColor = activeLanes[commitLane]!.ColorIndex;

                // All matching lanes enter from top into commitLane.
                foreach (var lane in matchingLanes)
                {
                    var state = activeLanes[lane]!;
                    topEdges.Add(new GraphEdge(lane, commitLane, state.ColorIndex, state.IsDashed));
                    activeLanes[lane] = null;
                }
            }
            else
            {
                commitLane = FindOrAllocateLane();
                commitColor = AllocateColor();
            }

            // Pass-through lanes that are NOT expecting this commit continue from top to center.
            var passThroughLanes = new List<(int Lane, ActiveLane State)>();
            for (var lane = 0; lane < activeLanes.Count; lane++)
            {
                var state = activeLanes[lane];
                if (state is not null)
                {
                    passThroughLanes.Add((lane, state));
                    topEdges.Add(new GraphEdge(lane, lane, state.ColorIndex, state.IsDashed));
                }
            }

            // 2. Connect commit to its parents going downward.
            var isDashedOut = commit.IsUncommitted || commit.IsIncoming;

            if (parents.Count > 0)
            {
                var firstParent = parents[0];
                var existingFirstParentLane = FindLaneExpecting(activeLanes, firstParent);

                if (existingFirstParentLane >= 0)
                {
                    // Merge/converge into an already-active lane expecting the first parent.
                    var targetColor = activeLanes[existingFirstParentLane]!.ColorIndex;
                    bottomEdges.Add(new GraphEdge(commitLane, existingFirstParentLane, commitColor, isDashedOut));
                    // Keep existing lane as-is (it will be added below via pass-through).
                    _ = targetColor;
                }
                else
                {
                    // Continue straight down on commitLane.
                    activeLanes[commitLane] = new ActiveLane(firstParent, commitColor, isDashedOut);
                    bottomEdges.Add(new GraphEdge(commitLane, commitLane, commitColor, isDashedOut));
                }

                // Additional parents (merge commits!) branch out to other lanes.
                for (var p = 1; p < parents.Count; p++)
                {
                    var parentSha = parents[p];
                    var existingLane = FindLaneExpecting(activeLanes, parentSha);
                    if (existingLane >= 0)
                    {
                        var targetColor = activeLanes[existingLane]!.ColorIndex;
                        bottomEdges.Add(new GraphEdge(commitLane, existingLane, targetColor, isDashedOut));
                    }
                    else
                    {
                        var newLane = FindOrAllocateLane();
                        var newColor = AllocateColor();
                        activeLanes[newLane] = new ActiveLane(parentSha, newColor, isDashedOut);
                        bottomEdges.Add(new GraphEdge(commitLane, newLane, newColor, isDashedOut));
                    }
                }
            }

            // Pass-through lanes also continue from center to bottom.
            foreach (var (lane, state) in passThroughLanes)
            {
                bottomEdges.Add(new GraphEdge(lane, lane, state.ColorIndex, state.IsDashed));
            }

            var rowLaneCount = Math.Max(commitLane + 1, activeLanes.Count);
            foreach (var e in topEdges)
            {
                rowLaneCount = Math.Max(rowLaneCount, Math.Max(e.FromLane, e.ToLane) + 1);
            }

            foreach (var e in bottomEdges)
            {
                rowLaneCount = Math.Max(rowLaneCount, Math.Max(e.FromLane, e.ToLane) + 1);
            }

            rows.Add(new CommitGraphRow(
                CommitLane: commitLane,
                CommitColorIndex: commitColor,
                MaxLaneCount: rowLaneCount,
                IsMerge: commit.IsMerge,
                IsUncommitted: commit.IsUncommitted,
                IsIncoming: commit.IsIncoming,
                TopEdges: topEdges,
                BottomEdges: bottomEdges));

            // Trim trailing null lanes so graph width stays compact.
            while (activeLanes.Count > 0 && activeLanes[^1] is null)
            {
                activeLanes.RemoveAt(activeLanes.Count - 1);
            }
        }

        // Normalize MaxLaneCount across all rows so graph column width aligns consistently.
        var globalMaxLanes = Math.Clamp(rows.Max(r => r.MaxLaneCount), 1, 8);
        return rows.Select(r => r with { MaxLaneCount = globalMaxLanes }).ToList();
    }

    /// <summary>
    /// Builds single-lane graph nodes without connecting edges (used for filtered/search results
    /// where intermediate parent commits may not be visible).
    /// </summary>
    public static IReadOnlyList<CommitGraphRow> BuildFlat(IReadOnlyList<CommitEntry> commits)
    {
        if (commits.Count == 0)
        {
            return [];
        }

        var rows = new List<CommitGraphRow>(commits.Count);
        foreach (var commit in commits)
        {
            rows.Add(new CommitGraphRow(
                CommitLane: 0,
                CommitColorIndex: 0,
                MaxLaneCount: 1,
                IsMerge: commit.IsMerge,
                IsUncommitted: commit.IsUncommitted,
                IsIncoming: commit.IsIncoming,
                TopEdges: [],
                BottomEdges: []));
        }

        return rows;
    }

    private static int FindLaneExpecting(List<ActiveLane?> lanes, string sha)
    {
        for (var i = 0; i < lanes.Count; i++)
        {
            if (lanes[i] is { } state && string.Equals(state.ExpectedSha, sha, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }
}
