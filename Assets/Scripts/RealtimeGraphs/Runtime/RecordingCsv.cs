using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace RealtimeGraphs
{
    // Long-form CSV supports channels with independent timestamps. No graph dependency.
    public static class RecordingCsv
    {
        // Use the same decimal separator and round-trip number format regardless of the machine's
        // regional settings.
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        // Write one row per raw sample, not the downsampled graph geometry. The caller owns the
        // supplied writer.
        public static void Export(TimeSeriesStore store, TextWriter writer)
        {
            writer.WriteLine("id,name,unit,time_seconds,value");
            foreach (var s in store.Series)
            {
                string prefix = Escape(s.Id) + "," + Escape(s.Name) + "," + Escape(s.Unit) + ",";
                for (int i = 0; i < s.Count; i++)
                {
                    var p = s[i];
                    writer.Write(prefix);
                    writer.Write(p.Time.ToString("R", Invariant));
                    writer.Write(',');
                    writer.WriteLine(p.Value.ToString("R", Invariant));
                }
            }
        }

        // Create an independent recording; this does not bind it to a graph or replace an existing
        // manager store.
        public static TimeSeriesStore Import(TextReader reader)
        {
            if (reader.ReadLine() != "id,name,unit,time_seconds,value")
                throw new FormatException("Unexpected CSV header.");
            var result = new TimeSeriesStore();
            string line;
            int number = 1;
            while ((line = reader.ReadLine()) != null)
            {
                number++;
                if (line.Length == 0)
                    continue;
                var f = Parse(line);
                if (f.Count != 5
                    || !double.TryParse(f[3], NumberStyles.Float, Invariant, out double time)
                    || !float.TryParse(f[4], NumberStyles.Float, Invariant, out float value))
                    throw new FormatException("Invalid CSV record at line " + number);
                result.Register(f[0], f[1], f[2]).Append(time, value);
            }
            return result;
        }

        // Quote metadata and escape embedded quotes. This simple format intentionally disallows
        // multiline metadata.
        static string Escape(string s)
        {
            if (s.IndexOfAny(new[] { '\r', '\n' }) >= 0)
                throw new ArgumentException("CSV channel metadata must be single-line.");
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }

        // Split a single CSV row while respecting quoted commas and escaped quotes. This parser expects
        // the export format above.
        static List<string> Parse(string line)
        {
            var fields = new List<string>(5);
            var field = new StringBuilder();
            bool quoted = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '\"')
                {
                    if (quoted && i + 1 < line.Length && line[i + 1] == '\"')
                    {
                        field.Append(c);
                        i++;
                    }
                    else
                        quoted = !quoted;
                }
                else if (c == ',' && !quoted)
                {
                    fields.Add(field.ToString());
                    field.Clear();
                }
                else
                    field.Append(c);
            }
            if (quoted)
                throw new FormatException("Unclosed CSV quote.");
            fields.Add(field.ToString());
            return fields;
        }
    }
}
