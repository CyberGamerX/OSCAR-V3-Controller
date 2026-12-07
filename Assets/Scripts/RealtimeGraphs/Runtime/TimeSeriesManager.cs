using UnityEngine;

namespace RealtimeGraphs
{
    // Optional scene bridge. Graphs may also bind to any independent TimeSeriesStore.
    public sealed class TimeSeriesManager : MonoBehaviour
    {
        // Scene-owned recording. GraphView.SetSource(manager) resolves this property dynamically,
        // including after replacement.
        public TimeSeriesStore Store { get; private set; } = new TimeSeriesStore();

        // External acquisition controller: call at the start of a NEW recording only. Replaces the
        // store; register channels again. Do not call on stop if the user needs to inspect existing
        // data.
        public void NewRecording()
        {
            Store = new TimeSeriesStore();
        }
    }
}
