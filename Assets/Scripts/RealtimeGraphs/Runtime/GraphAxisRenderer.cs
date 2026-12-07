using System;
using System.Globalization;
using UnityEngine;

namespace RealtimeGraphs
{
    // Small dependency-free bitmap font for axis texture. ASCII labels, not a general UI font.
    internal sealed class GraphAxisRenderer : IDisposable
    {
        readonly GraphRaster raster = new GraphRaster();

        // The fixed-UV overlay covers the full graph, including margins. It is independent of the plot
        // texture and its circular head.
        public RenderTexture Texture { get; private set; }
        public void Resize(int w, int h)
        {
            if (Texture && Texture.width == w && Texture.height == h && Texture.IsCreated())
                return;
            GraphRaster.Release(Texture);
            Texture = GraphRaster.CreateTexture(w, h, "Graph axes", false);
        }

        // Choose a human-readable tick interval from 1, 2, 5 or 10 times a power of ten, based on
        // visible span and desired pixel spacing.
        static double Nice(double span, int pixels, int target)
        {
            double raw = span / Math.Max(1.0, (double)pixels / Math.Max(40, target));
            double pow = Math.Pow(10, Math.Floor(Math.Log10(raw)));
            double n = raw / pow;
            return (n <= 1 ? 1 : n <= 2 ? 2 : n <= 5 ? 5 : 10) * pow;
        }

        // Format numerical tick labels using invariant culture. Snap near-zero values to zero, choose
        // decimals from the step, and switch to scientific notation for extremes.
        static string Format(double x, double step)
        {
            if (Math.Abs(x) < step * 1e-8)
                x = 0;
            int digits = Math.Max(0, (int)Math.Ceiling(-Math.Log10(step) - 1e-9));
            if (digits > 6 || Math.Abs(x) >= 1e6 || (x != 0 && Math.Abs(x) < 1e-5))
                return x.ToString("0.##E+0", CultureInfo.InvariantCulture);
            return x.ToString("F" + digits, CultureInfo.InvariantCulture);
        }

        // Rebuild transparent overlay: grid, ticks, numbers and axis titles. Coordinates are in
        // full-overlay pixels, with Y increasing upwards.
        public void Render(GraphViewport v, Rect plot, GraphSettings s)
        {
            if (!Texture || !v.IsValid)
                return;
            raster.Begin();
            int width = Texture.width, height = Texture.height;
            int scale = Math.Max(1, Mathf.RoundToInt(s.fontPixels / 7f));
            // Keep text within narrow axis margins when graph is small.
            scale = Math.Min(scale, Math.Max(1, Mathf.FloorToInt((plot.yMin - 5) / 18)));
            double dx = Nice(v.Duration, (int)plot.width, s.majorTickPixels), dy = Nice(v.ValueSpan, (int)plot.height, s.majorTickPixels);

            // First tick is a multiple of the selected interval; this keeps the grid aligned to actual
            // data coordinates as the viewport pans.
            double tx = Math.Ceiling(v.TimeMin / dx - 1e-10) * dx, ty = Math.Ceiling(v.ValueMin / dy - 1e-10) * dy;

            // X ticks: convert time to plot pixel position, draw vertical grid lines and center their
            // labels.
            for (int i = 0; i < 256; i++)
            {
                double t = tx + i * dx;
                if (t > v.TimeMax + dx * 1e-9)
                    break;
                float x = plot.xMin + (float)((t - v.TimeMin) / v.Duration * plot.width);
                if (x < plot.xMin - .1f || x > plot.xMax + .1f)
                    continue;
                raster.Rect(x - .5f, plot.yMin, 1, plot.height, s.grid);
                raster.Rect(x - .5f, plot.yMin - 5, 1, 5, s.axis);
                string label = Format(t, dx);
                float lx = Mathf.Clamp(x - TextWidth(label, scale) * .5f, 0, Mathf.Max(0, width - TextWidth(label, scale)));
                Text(label, lx, plot.yMin - 8 - 7 * scale, scale, s.text);
            }

            // Y ticks: convert values to plot pixel position, draw horizontal grid lines, and shrink
            // labels if the left margin is narrow.
            for (int i = 0; i < 256; i++)
            {
                double value = ty + i * dy;
                if (value > v.ValueMax + dy * 1e-9)
                    break;
                float y = plot.yMin + (float)((value - v.ValueMin) / v.ValueSpan * plot.height);
                if (y < plot.yMin - .1f || y > plot.yMax + .1f)
                    continue;
                raster.Rect(plot.xMin, y - .5f, plot.width, 1, s.grid);
                raster.Rect(plot.xMin - 5, y - .5f, 5, 1, s.axis);
                string label = Format(value, dy);
                int ls = scale;
                while (ls > 1 && TextWidth(label, ls) > plot.xMin - 8)
                    ls--;
                Text(label, Mathf.Max(0, plot.xMin - 8 - TextWidth(label, ls)), Mathf.Clamp(y - 3.5f * ls, 0, height - 7 * ls), ls, s.text);
            }
            raster.Rect(plot.xMin - 1, plot.yMin - 1, 1, plot.height + 1, s.axis);
            raster.Rect(plot.xMin - 1, plot.yMin - 1, plot.width + 1, 1, s.axis);
            string xTitle = "TIME (S)";
            Text(xTitle, plot.center.x - TextWidth(xTitle, scale) * .5f, 2, scale, s.text);
            string yTitle = string.IsNullOrEmpty(s.valueUnit) ? "VALUE" : "VALUE (" + s.valueUnit + ")";
            Text(yTitle, Mathf.Max(0, plot.xMin), Mathf.Min(height - 7 * scale, plot.yMax + 3), scale, s.text);

            // Clear to transparent each redraw. The data RawImage remains visible through the overlay
            // outside the grid and text.
            raster.Submit(Texture, true, Color.clear);
        }

        // Each 5x7 glyph occupies five columns plus one column of spacing; omit the final spacing from
        // the measured width.
        static int TextWidth(string text, int scale) => Math.Max(0, text.Length * 6 - 1) * scale;

        // Render each set glyph bit as a rectangle. Bitmap rows run top-to-bottom, but texture Y
        // increases upwards.
        void Text(string text, float x, float y, int scale, Color color)
        {
            foreach (char raw in text)
            {
                string bits = Glyph(char.ToUpperInvariant(raw));
                for (int row = 0; row < 7; row++)
                    for (int col = 0; col < 5; col++)
                        if (bits[row * 5 + col] == '1')
                            raster.Rect(Mathf.Round(x) + col * scale, Mathf.Round(y) + (6 - row) * scale, scale, scale, color);
                x += 6 * scale;
            }
        }

        // 5 columns x 7 rows per character. Each group of five bits represents one row, starting at the
        // top; 1 draws a pixel, 0 leaves it transparent.
        static string Glyph(char c)
        {
            switch (c)
            {
            case '0':
                return "01110" +
                       "10001" +
                       "10011" +
                       "10101" +
                       "11001" +
                       "10001" +
                       "01110";
            case '1':
                return "00100" +
                       "01100" +
                       "00100" +
                       "00100" +
                       "00100" +
                       "00100" +
                       "01110";
            case '2':
                return "01110" +
                       "10001" +
                       "00001" +
                       "00010" +
                       "00100" +
                       "01000" +
                       "11111";
            case '3':
                return "11110" +
                       "00001" +
                       "00001" +
                       "01110" +
                       "00001" +
                       "00001" +
                       "11110";
            case '4':
                return "00010" +
                       "00110" +
                       "01010" +
                       "10010" +
                       "11111" +
                       "00010" +
                       "00010";
            case '5':
                return "11111" +
                       "10000" +
                       "10000" +
                       "11110" +
                       "00001" +
                       "00001" +
                       "11110";
            case '6':
                return "01110" +
                       "10000" +
                       "10000" +
                       "11110" +
                       "10001" +
                       "10001" +
                       "01110";
            case '7':
                return "11111" +
                       "00001" +
                       "00010" +
                       "00100" +
                       "01000" +
                       "01000" +
                       "01000";
            case '8':
                return "01110" +
                       "10001" +
                       "10001" +
                       "01110" +
                       "10001" +
                       "10001" +
                       "01110";
            case '9':
                return "01110" +
                       "10001" +
                       "10001" +
                       "01111" +
                       "00001" +
                       "00001" +
                       "01110";
            case 'A':
                return "01110" +
                       "10001" +
                       "10001" +
                       "11111" +
                       "10001" +
                       "10001" +
                       "10001";
            case 'B':
                return "11110" +
                       "10001" +
                       "10001" +
                       "11110" +
                       "10001" +
                       "10001" +
                       "11110";
            case 'C':
                return "01111" +
                       "10000" +
                       "10000" +
                       "10000" +
                       "10000" +
                       "10000" +
                       "01111";
            case 'D':
                return "11110" +
                       "10001" +
                       "10001" +
                       "10001" +
                       "10001" +
                       "10001" +
                       "11110";
            case 'E':
                return "11111" +
                       "10000" +
                       "10000" +
                       "11110" +
                       "10000" +
                       "10000" +
                       "11111";
            case 'F':
                return "11111" +
                       "10000" +
                       "10000" +
                       "11110" +
                       "10000" +
                       "10000" +
                       "10000";
            case 'G':
                return "01111" +
                       "10000" +
                       "10000" +
                       "10111" +
                       "10001" +
                       "10001" +
                       "01111";
            case 'H':
                return "10001" +
                       "10001" +
                       "10001" +
                       "11111" +
                       "10001" +
                       "10001" +
                       "10001";
            case 'I':
                return "01110" +
                       "00100" +
                       "00100" +
                       "00100" +
                       "00100" +
                       "00100" +
                       "01110";
            case 'J':
                return "00111" +
                       "00010" +
                       "00010" +
                       "00010" +
                       "00010" +
                       "10010" +
                       "01100";
            case 'K':
                return "10001" +
                       "10010" +
                       "10100" +
                       "11000" +
                       "10100" +
                       "10010" +
                       "10001";
            case 'L':
                return "10000" +
                       "10000" +
                       "10000" +
                       "10000" +
                       "10000" +
                       "10000" +
                       "11111";
            case 'M':
                return "10001" +
                       "11011" +
                       "10101" +
                       "10101" +
                       "10001" +
                       "10001" +
                       "10001";
            case 'N':
                return "10001" +
                       "11001" +
                       "10101" +
                       "10011" +
                       "10001" +
                       "10001" +
                       "10001";
            case 'O':
                return "01110" +
                       "10001" +
                       "10001" +
                       "10001" +
                       "10001" +
                       "10001" +
                       "01110";
            case 'P':
                return "11110" +
                       "10001" +
                       "10001" +
                       "11110" +
                       "10000" +
                       "10000" +
                       "10000";
            case 'Q':
                return "01110" +
                       "10001" +
                       "10001" +
                       "10001" +
                       "10101" +
                       "10010" +
                       "01101";
            case 'R':
                return "11110" +
                       "10001" +
                       "10001" +
                       "11110" +
                       "10100" +
                       "10010" +
                       "10001";
            case 'S':
                return "01111" +
                       "10000" +
                       "10000" +
                       "01110" +
                       "00001" +
                       "00001" +
                       "11110";
            case 'T':
                return "11111" +
                       "00100" +
                       "00100" +
                       "00100" +
                       "00100" +
                       "00100" +
                       "00100";
            case 'U':
                return "10001" +
                       "10001" +
                       "10001" +
                       "10001" +
                       "10001" +
                       "10001" +
                       "01110";
            case 'V':
                return "10001" +
                       "10001" +
                       "10001" +
                       "10001" +
                       "10001" +
                       "01010" +
                       "00100";
            case 'W':
                return "10001" +
                       "10001" +
                       "10001" +
                       "10101" +
                       "10101" +
                       "11011" +
                       "10001";
            case 'X':
                return "10001" +
                       "10001" +
                       "01010" +
                       "00100" +
                       "01010" +
                       "10001" +
                       "10001";
            case 'Y':
                return "10001" +
                       "10001" +
                       "01010" +
                       "00100" +
                       "00100" +
                       "00100" +
                       "00100";
            case 'Z':
                return "11111" +
                       "00001" +
                       "00010" +
                       "00100" +
                       "01000" +
                       "10000" +
                       "11111";
            case '-':
                return "00000" +
                       "00000" +
                       "00000" +
                       "11111" +
                       "00000" +
                       "00000" +
                       "00000";
            case '+':
                return "00000" +
                       "00100" +
                       "00100" +
                       "11111" +
                       "00100" +
                       "00100" +
                       "00000";
            case '.':
                return "00000" +
                       "00000" +
                       "00000" +
                       "00000" +
                       "00000" +
                       "00110" +
                       "00110";
            case '/':
                return "00001" +
                       "00001" +
                       "00010" +
                       "00100" +
                       "01000" +
                       "10000" +
                       "10000";
            case '(':
                return "00010" +
                       "00100" +
                       "01000" +
                       "01000" +
                       "01000" +
                       "00100" +
                       "00010";
            case ')':
                return "01000" +
                       "00100" +
                       "00010" +
                       "00010" +
                       "00010" +
                       "00100" +
                       "01000";
            case ' ':
                return "00000" +
                       "00000" +
                       "00000" +
                       "00000" +
                       "00000" +
                       "00000" +
                       "00000";
            default :
                return "01110" +
                       "10001" +
                       "00001" +
                       "00010" +
                       "00100" +
                       "00000" +
                       "00100";
            }
        }

        public void Dispose()
        {
            GraphRaster.Release(Texture);
            Texture = null;
            raster.Dispose();
        }
    }
}
