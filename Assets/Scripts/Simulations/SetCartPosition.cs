
using UnityEngine;

namespace RealtimeGraphs
{
    public class GraphPositionDriver : MonoBehaviour
    {
        public enum MovementAxis
        {
            X,
            Y,
            Z
        }

        [Header("Data Source")]
        [SerializeField] private TimeSeriesManager dataSource;
        [SerializeField] private string channelID = "Sensor1Distance";

        [Header("Movement")]
        [SerializeField] private Transform target;
        [SerializeField] private MovementAxis axis = MovementAxis.X;

        [SerializeField] private float scale = 0.001f;
        [SerializeField] private float offset = 0f;
        [SerializeField] private bool invert = false;
        [SerializeField] private bool useLocalPosition = true;

        // Cache the previous sample so we do not repeatedly
        // update the Transform when no new data has arrived.
        private int lastSampleIndex = -1;

        private TimeSeriesStore lastStore;

        private void Awake()
        {
            if (target == null)
                target = transform;
        }

        private void LateUpdate()
        {
            if (dataSource == null || target == null)
                return;

            TimeSeriesStore store = dataSource.Store;

            if (store == null)
                return;

            // Detect when a new recording has replaced the data store.
            if (!ReferenceEquals(store, lastStore))
            {
                lastStore = store;
                lastSampleIndex = -1;
            }

            // Find the requested measurement channel.
            if (!store.TryGet(channelID, out var series))
                return;

            if (series.Count == 0)
                return;

            int sampleIndex = series.Count - 1;

            // Only move when a new measurement is available.
            if (sampleIndex == lastSampleIndex)
                return;

            lastSampleIndex = sampleIndex;

            // Read the latest stored measurement.
            float measurement = series[sampleIndex].Value;

            SetPosition(measurement);
        }

        private void SetPosition(float measurement)
        {
            // Convert measurement into a position along the selected axis.
            float position = measurement * scale;

            if (invert)
                position = -position;

            position += offset;

            // Preserve the position of the other two axes.
            Vector3 currentPosition = useLocalPosition
                ? target.localPosition
                : target.position;

            switch (axis)
            {
                case MovementAxis.X:
                    currentPosition.x = position;
                    break;

                case MovementAxis.Y:
                    currentPosition.y = position;
                    break;

                case MovementAxis.Z:
                    currentPosition.z = position;
                    break;
            }

            if (useLocalPosition)
                target.localPosition = currentPosition;
            else
                target.position = currentPosition;
        }
    }
}
