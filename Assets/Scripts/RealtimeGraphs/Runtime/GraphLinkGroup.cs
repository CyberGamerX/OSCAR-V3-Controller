using UnityEngine;

namespace RealtimeGraphs
{
    // Assign the same group to several graphs. First active member is live clock leader.
    public sealed class GraphLinkGroup : MonoBehaviour
    {
        // First active member controls live time progression so linked graphs do not compete to move
        // the shared time range.
        public bool IsLeader(GraphView graph)
        {
            foreach (var g in GraphView.Active)
                if (g && g.Group == this)
                    return g == graph;
            return true;
        }

        // Find the most recent displayed sample across all group members, even if their channels arrive
        // at different times.
        internal bool Latest(out double time)
        {
            time = double.NegativeInfinity;
            foreach (var g in GraphView.Active)
                if (g && g.Group == this && g.Bounds(out _, out double last))
                    time = System.Math.Max(time, last);
            return !double.IsNegativeInfinity(time);
        }

        // Share only time; each graph has its own Y scale and cursor value.
        internal void PublishCursor(GraphView source, double? time)
        {
            foreach (var g in GraphView.Active)
                if (g && g != source && g.Group == this)
                    g.ReceiveCursor(time);
        }

        // Broadcast time bounds and live-follow status. ReceiveTime does not publish again, preventing
        // feedback loops.
        internal void Publish(GraphView source)
        {
            foreach (var g in GraphView.Active)
                if (g && g != source && g.Group == this)
                    g.ReceiveTime(source.Viewport, source.FollowingLive);
        }
    }
}
