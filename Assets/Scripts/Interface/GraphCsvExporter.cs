
using System;
using System.IO;
using System.Text;
using System.Globalization;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using RealtimeGraphs;
using SimpleFileBrowser;

public class GraphCsvExporter : MonoBehaviour, IPopup
{
    [Header("References")]
    [SerializeField] private GraphView selectionGraph;

    private bool exportInProgress;
    private bool dialogOpen;
    private InterfaceController popupOwner;

    private static readonly CultureInfo Culture =
        CultureInfo.InvariantCulture;

    private sealed class ExportChannel
    {
        public string id;
        public GraphSample[] samples;
        public int index;
    }

    // --------------------------------------------------------
    // Called from the Unity UI button
    // --------------------------------------------------------

    public void ExportSelectedRegion()
    {
        if (exportInProgress || FileBrowser.IsOpen) return;

        if (!selectionGraph.TryGetExportInterval(out double start, out double end))
        {
            Debug.LogWarning("Select a graph region before exporting.");
            return;
        }

        try
        {
            // Capture the selected data before opening the popup.
            List<ExportChannel> channels = CaptureData(start, end);

            if (channels.Count == 0 || !ContainsSamples(channels))
            {
                Debug.LogWarning("No data in the selected region.");
                return;
            }

            exportInProgress = true;

            FileBrowser.SetFilters(false,
                new FileBrowser.Filter("CSV Files", ".csv"));

            FileBrowser.SetDefaultFilter(".csv");

            popupOwner = InterfaceController.Instance;
            popupOwner?.AddPopup(this);

            string filename =
                $"OSCAR_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.csv";

            dialogOpen = FileBrowser.ShowSaveDialog(
                paths => SaveFile(paths[0], channels),
                CancelExport,
                FileBrowser.PickMode.Files,
                false,
                null,
                filename,
                "Export Selected Graph Data",
                "Save"
            );

            if (!dialogOpen) CancelExport();
        }
        catch (Exception ex)
        {
            CancelExport();
            Debug.LogError($"CSV export failed: {ex.Message}");
        }
    }

    // --------------------------------------------------------
    // Capture all channels from the data store
    // --------------------------------------------------------

    private List<ExportChannel> CaptureData(double start, double end)
    {
        var result = new List<ExportChannel>();

        TimeSeriesStore store = selectionGraph.Store;

        if (store == null)
            return result;

        double minTime = Math.Min(start, end);
        double maxTime = Math.Max(start, end);

        foreach (TimeSeries channel in store.Series)
        {
            int first = channel.LowerBound(minTime);
            int last = channel.UpperBound(maxTime);

            int count = last - first;

            var samples = new GraphSample[count];

            for (int i = 0; i < count; i++)
                samples[i] = channel[first + i];

            result.Add(new ExportChannel
            {
                id = channel.Id,
                samples = samples,
                index = 0
            });
        }

        return result;
    }

    private static bool ContainsSamples(List<ExportChannel> channels)
    {
        foreach (var channel in channels)
            if (channel.samples.Length > 0) return true;

        return false;
    }

    // --------------------------------------------------------
    // Save the captured data without blocking Unity
    // --------------------------------------------------------

    private async void SaveFile(
        string path, List<ExportChannel> channels)
    {
        ClosePopup();

        try
        {
            if (!string.Equals(
                Path.GetExtension(path), ".csv",
                StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException("The file must have a .csv extension.");
            }

            // Only the copied data is accessed on this thread.
            await Task.Run(() => WriteCSV(path, channels));

            Debug.Log($"Graph data exported to: {path}");
        }
        catch (Exception ex)
        {
            Debug.LogError($"Failed to save CSV: {ex.Message}");
        }
        finally
        {
            exportInProgress = false;
        }
    }

    // --------------------------------------------------------
    // Generate CSV
    // --------------------------------------------------------

    private static void WriteCSV(
        string path, List<ExportChannel> channels)
    {
        using var writer = new StreamWriter(
            path, false, new UTF8Encoding(true));

        // Column headers.
        writer.Write("Time (s)");

        foreach (var channel in channels)
        {
            writer.Write(",");
            writer.Write(EscapeCSV(channel.id));
        }

        writer.WriteLine();

        // Merge all channels using their original timestamps.
        while (true)
        {
            double nextTime = double.PositiveInfinity;

            // Find the earliest remaining timestamp.
            foreach (var channel in channels)
            {
                if (channel.index >= channel.samples.Length) continue;

                nextTime = Math.Min(
                    nextTime,
                    channel.samples[channel.index].Time);
            }

            // All samples have been written.
            if (double.IsPositiveInfinity(nextTime)) break;

            writer.Write(nextTime.ToString("R", Culture));

            // Write each channel's value at this timestamp.
            foreach (var channel in channels)
            {
                writer.Write(",");

                if (channel.index >= channel.samples.Length)
                    continue;

                GraphSample sample =
                    channel.samples[channel.index];

                if (sample.Time == nextTime)
                {
                    writer.Write(
                        sample.Value.ToString("R", Culture));

                    channel.index++;
                }
            }

            writer.WriteLine();
        }
    }

    private static string EscapeCSV(string value)
    {
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    // --------------------------------------------------------
    // Popup management
    // --------------------------------------------------------

    private void CancelExport()
    {
        ClosePopup();
        exportInProgress = false;
    }

    private void ClosePopup()
    {
        dialogOpen = false;

        if (popupOwner != null)
            popupOwner.RemovePopup(this);

        popupOwner = null;
    }

    private void OnDisable()
    {
        if (dialogOpen)
        {
            FileBrowser.HideDialog(false);
            CancelExport();
        }
    }
}
