using UnityEngine;
using System;
using System.Collections.Generic;
using UnityEngine;
using RealtimeGraphs;

namespace RealtimeGraphs
{
    [DisallowMultipleComponent, RequireComponent(typeof(TimeSeriesManager))]
    public sealed class SensorSources : MonoBehaviour
    {
        [Header("References")]
        [SerializeField] private SerialCommunication communication;
        [SerializeField] private TimeSeriesManager graphData;

        private bool acquisitionRunning;
        private bool acceptingSamples;
        private bool commandPending;

        // SerialCommunication invokes this event on Unity's main thread.
        // Consequently, no additional thread synchronization is required.
        private void OnEnable()
        {
            //communication.RegisterChannel("Sensor1RealDistance", _ => { });
            communication.RegisterChannel("Sensor1Distance", _ => { });
            //communication.RegisterChannel("Sensor1MovingAverage", _ => { });
            communication.RegisterChannel("Sensor1ExponentialAverage", _ => { });
            communication.RegisterChannel("MotorAmplitude", _ => { });

            communication.OnDataReceived += OnDataReceived;
            communication.OnDisconnected += OnDisconnected;
        }

        private void OnDisable()
        {
            communication.OnDataReceived -= OnDataReceived;
            communication.OnDisconnected -= OnDisconnected;
        }

        // Connect to the Arduino and perform the protocol handshake.
        public async void Connect()
        {
            if (communication.IsConnected) return;

            try
            {
                await communication.ConnectAsync();
                Debug.Log("Arduino connected.");
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
            }
        }

        // Begin a new recording and tell the Arduino to start sampling.
        public async void StartAcquisition()
        {
            if (commandPending || acquisitionRunning || !communication.IsConnected) return;
            commandPending = true;

            try
            {
                // Create an independent recording and register the channels.
                graphData.NewRecording();

                graphData.Store.Register("Sensor1Distance", "Sensor1Distance", "mm");
                //graphData.Store.Register("Sensor1MovingAverage", "Sensor1MovingAverage", "mm");
                graphData.Store.Register("Sensor1ExponentialAverage", "Sensor1ExponentialAverage", "mm");
                graphData.Store.Register("MotorAmplitude", "MotorAmplitude", "mm");

                // Enable reception before sending the command so that samples
                // arriving before its completion response are not discarded.
                acceptingSamples = true;

                SerialCommunication.Response response = await communication.CallFunctionAsync("StartAcquisition");

                if (!response.Success)
                {
                    acceptingSamples = false;
                    Debug.LogError("Start failed: " + response.Error);
                    return;
                }

                acquisitionRunning = true;
                Debug.Log("Acquisition started.");
            }
            catch (Exception ex)
            {
                acceptingSamples = false;
                Debug.LogException(ex);
            }
            finally
            {
                commandPending = false;
            }
        }

        // Tell the Arduino to stop sampling without deleting the recording.
        public async void StopAcquisition()
        {
            if (commandPending || !acquisitionRunning || !communication.IsConnected) return;
            commandPending = true;

            try
            {
                SerialCommunication.Response response = await communication.CallFunctionAsync("StopAcquisition");

                if (!response.Success)
                {
                    Debug.LogError("Stop failed: " + response.Error);
                    return;
                }

                acquisitionRunning = false;

                // Keep acceptingSamples enabled. Already-transmitted packets
                // may arrive after the stop response.

                Debug.Log("Acquisition stopped. Recording preserved.");
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
            }
            finally
            {
                commandPending = false;
            }
        }

        public async void ZeroSensor()
        {
            if (commandPending || !acquisitionRunning || !communication.IsConnected) return;
            commandPending = true;

            try
            {
                SerialCommunication.Response response = await communication.CallFunctionAsync("ZeroSensor");

                if (!response.Success)
                {
                    Debug.LogError("Zero Failed: " + response.Error);
                    return;
                }

                acquisitionRunning = false;

                // Keep acceptingSamples enabled. Already-transmitted packets
                // may arrive after the stop response.

                Debug.Log("Sensor Zeroed.");
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
            }
            finally
            {
                commandPending = false;
            }
        }

        // One callback is invoked per received @D packet.
        // A packet may contain several measurements from several channels.
        private void OnDataReceived(SerialCommunication.Sample[] samples)
        {
            if (!acceptingSamples) return;

            // Group samples by channel for the graph's AppendPacket API.
            var grouped = new Dictionary<string, List<GraphSample>>(
                StringComparer.Ordinal
            );

            foreach (SerialCommunication.Sample sample in samples)
            {
                // Ignore channels that are not registered for this recording.
                if (!graphData.Store.TryGet(sample.Channel, out _)) continue;

                if (!grouped.TryGetValue(sample.Channel, out List<GraphSample> list))
                {
                    list = new List<GraphSample>();
                    grouped.Add(sample.Channel, list);
                }

                // Convert the Arduino's microseconds to graph seconds.
                double time = sample.TimestampUs * 0.000001;

                list.Add(new GraphSample(time, sample.Value));
            }

            // AppendPacket expects IReadOnlyList values.
            var packet = new Dictionary<string, IReadOnlyList<GraphSample>>(
                StringComparer.Ordinal
            );

            foreach (var channel in grouped)
                packet.Add(channel.Key, channel.Value);

            if (packet.Count == 0) return;

            // Appends all measurements after validating the entire packet.
            // GraphView automatically detects the new samples.
            try
            {
                graphData.Store.AppendPacket(packet);
            }
            catch (ArgumentException ex)
            {
                Debug.LogWarning("Invalid graph packet: " + ex.Message);
            }
        }

        private void OnDisconnected()
        {
            acquisitionRunning = false;
            acceptingSamples = false;
            Debug.LogWarning("Arduino disconnected.");
        }
    }

}