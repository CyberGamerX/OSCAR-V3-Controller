using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace RealtimeGraphs
{
    // Demo-only producer and acquisition controller. Replace/remove this component when connecting the
    // real external device; the graph and store do not depend on it.
    [DisallowMultipleComponent, RequireComponent(typeof(TimeSeriesManager))]
    public sealed class GraphTestSource : MonoBehaviour
    {
        // Simulated device sampling rate. A packet holds several samples, each with its own timestamp.
        [SerializeField, Range(1, 100)]
        int sampleHz = 100;

        // Number of samples per channel sent in one simulated packet.
        [SerializeField, Range(1, 100)]
        int samplesPerPacket = 5;
        [SerializeField]
        int seed = 12345;
        [SerializeField]
        bool acquiring = true;
        TimeSeriesManager manager;
        System.Random random;

        // Reuse the dictionary and sample arrays rather than allocating on every packet.
        readonly Dictionary<string, IReadOnlyList<GraphSample>> packet = new Dictionary<string, IReadOnlyList<GraphSample>>();

        // pa, pb and pc are the sensor 1, sensor 2 and average channel packet buffers.
        GraphSample[] pa, pb, pc;
        long index;
        double start, period;
        int packetSize;
        InputAction toggle;
        public bool Acquiring => acquiring;

        // Initialize the demo even if acquisition is initially disabled; preserve the Inspector flag.
        void Awake()
        {
            manager = GetComponent<TimeSeriesManager>();
            bool initial = acquiring;
            Restart();
            acquiring = initial;
        }

        void Start()
        {
            toggle = InputSystem.actions?.FindAction("Graph/ToggleTestAcquisition", false);
        }

        // Demo start command. This creates a fresh recording, resets the simulated clock and RNG, and
        // registers the channels. Your real controller will own its equivalent start command.
        public void Restart()
        {
            manager.NewRecording();
            manager.Store.Register("sensor1", "Sensor 1", "mm");
            manager.Store.Register("sensor2", "Sensor 2", "mm");
            manager.Store.Register("average", "Average", "mm");
            index = 0;
            start = Time.unscaledTimeAsDouble;
            period = 1.0 / Math.Max(1, sampleHz);
            packetSize = Math.Max(1, samplesPerPacket);
            random = new System.Random(seed);
            pa = new GraphSample[packetSize];
            pb = new GraphSample[packetSize];
            pc = new GraphSample[packetSize];
            packet["sensor1"] = pa;
            packet["sensor2"] = pb;
            packet["average"] = pc;
            acquiring = true;
        }

        // Demo stop command only stops producing samples; it deliberately leaves the recording
        // available for graph navigation.
        public void StopAcquisition()
        {
            acquiring = false;
        }

        void Update()
        {
            // The T action is only a convenience for the demo. Real acquisition controls should be
            // handled by the application, not GraphView.
            if (toggle != null && toggle.WasPressedThisFrame())
            {
                if (acquiring)
                    StopAcquisition();
                else
                    Restart();
            }
            if (!acquiring)
                return;
            double elapsed = Time.unscaledTimeAsDouble - start;
            // Model device-side timestamps and packets. Frame rate does not determine sample spacing.
            // Emit only complete packets whose final sample time has elapsed. Limit catch-up to 128
            // packets per Unity frame.
            int packets = 0;
            while ((index + packetSize - 1) * period <= elapsed && packets++ < 128)
            {
                for (int i = 0; i < packetSize; i++)
                {
                    // Sample timestamp is derived from sample index and device period, not the frame or
                    // packet arrival time.
                    double t = (index + i) * period;
                    double baseline = 50 + 20 * Math.Sin(t * 1.7) + 7 * Math.Sin(t * 5.1);
                    float v1 = (float)(baseline + (random.NextDouble() - .5) * 5),
                        v2 = (float)(baseline + 3 * Math.Sin(t * 3) + (random.NextDouble() - .5) * 5);
                    pa[i] = new GraphSample(t, v1);
                    pb[i] = new GraphSample(t, v2);
                    pc[i] = new GraphSample(t, (v1 + v2) * .5f);
                }

                // Integration boundary: real decoded packets enter the store here on the Unity thread.
                // No direct reference to any GraphView is needed.
                manager.Store.AppendPacket(packet);
                index += packetSize;
            }
        }
    }
}
