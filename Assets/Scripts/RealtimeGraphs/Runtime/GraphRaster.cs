using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealtimeGraphs
{
    // CPU-built, pixel-space triangle mesh. All geometry is clipped before submission.
    internal sealed class GraphRaster : IDisposable
    {
        // Reusable CPU-side buffers for the current batch of triangles. Begin() clears counts without
        // discarding list capacity.
        readonly List<Vector3> vertices = new List<Vector3>(8192);
        readonly List<Color32> colors = new List<Color32>(8192);
        readonly List<int> indices = new List<int>(12288);

        // Scratch polygons for clipping thick line quads. The algorithm alternates between these
        // arrays, avoiding a per-segment allocation.
        readonly Vector2[] a = new Vector2[12], b = new Vector2[12];
        readonly Mesh mesh;
        readonly Material material;
        readonly CommandBuffer command;
        readonly MaterialPropertyBlock props = new MaterialPropertyBlock();
        static readonly int Projection = Shader.PropertyToID("_GraphProjection");

        // Allocate one dynamic mesh, material and command buffer per rasterizer. The shader lives in
        // Resources so builds retain it.
        public GraphRaster()
        {
            var shader = Resources.Load<Shader>("GraphRaster");
            if (!shader)
                throw new InvalidOperationException("Missing Resources/GraphRaster.shader");
            material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            mesh = new Mesh { name = "Graph raster mesh", indexFormat = IndexFormat.UInt32, hideFlags = HideFlags.HideAndDontSave };
            mesh.MarkDynamic();
            command = new CommandBuffer { name = "Realtime graph raster" };
        }

        // Start collecting geometry; this does not clear the render texture.
        public void Begin()
        {
            vertices.Clear();
            colors.Clear();
            indices.Clear();
        }

        // Triangulate a convex polygon into a fan. Vertices are already expressed in texture pixel
        // coordinates.
        void Polygon(Vector2[] points, int count, Color color)
        {
            if (count < 3)
                return;
            int start = vertices.Count;
            Color32 c = color;
            for (int i = 0; i < count; i++)
            {
                vertices.Add(points[i]);
                colors.Add(c);
            }
            for (int i = 1; i < count - 1; i++)
            {
                indices.Add(start);
                indices.Add(start + i);
                indices.Add(start + i + 1);
            }
        }

        // A filled rectangle becomes two triangles; also used for grid lines, bitmap glyph pixels and
        // dirty strip clearing.
        public void Rect(float x, float y, float w, float h, Color c)
        {
            if (w <= 0 || h <= 0)
                return;
            a[0] = new Vector2(x, y);
            a[1] = new Vector2(x + w, y);
            a[2] = new Vector2(x + w, y + h);
            a[3] = new Vector2(x, y + h);
            Polygon(a, 4, c);
        }

        public void Line(Vector2 p, Vector2 q, float width, Color color, Rect clip)
        {
            // Clip the center line using double-precision intersection arithmetic. The input
            // coordinates are floats; GraphDataRenderer also clips before casting to float.
            if (!ClipSegment(ref p, ref q, clip))
                return;

            // Expand a center line into a constant-width quad using a perpendicular vector. A
            // zero-length segment becomes a small square.
            Vector2 d = q - p;
            if (d.sqrMagnitude < 0.000001f)
            {
                d = Vector2.right;
                p.x -= width * .5f;
                q.x += width * .5f;
            }
            Vector2 n = new Vector2(-d.y, d.x).normalized * (width * .5f);
            a[0] = p - n;
            a[1] = q - n;
            a[2] = q + n;
            a[3] = p + n;

            // Clip the thick polygon against all four rectangle edges (Sutherland-Hodgman). Clipping
            // the center line alone would not constrain stroke thickness.
            int count = 4;
            Vector2[] src = a, dst = b;
            for (int side = 0; side < 4; side++)
            {
                if (count == 0)
                    return;
                int output = 0;
                Vector2 prev = src[count - 1];
                float pd = Distance(prev, clip, side);
                for (int i = 0; i < count; i++)
                {
                    Vector2 cur = src[i];
                    float cd = Distance(cur, clip, side);
                    if ((pd >= 0) != (cd >= 0))
                        dst[output++] = Vector2.LerpUnclamped(prev, cur, pd / (pd - cd));
                    if (cd >= 0)
                        dst[output++] = cur;
                    prev = cur;
                    pd = cd;
                }
                count = output;
                var tmp = src;
                src = dst;
                dst = tmp;
            }
            Polygon(src, count, color);
        }

        // Signed distance to one clip edge: nonnegative means the point is inside.
        static float Distance(Vector2 p, Rect r, int side) => side == 0 ? p.x - r.xMin : side == 1 ? r.xMax - p.x : side == 2 ? p.y - r.yMin : r.yMax - p.y;

        // Clip center line against the rectangle first, using double arithmetic for the intersection
        // parameters.
        static bool ClipSegment(ref Vector2 p, ref Vector2 q, Rect r)
        {
            double x = p.x, y = p.y, dx = (double)q.x - x, dy = (double)q.y - y, lo = 0, hi = 1;
            if (!Bound(-dx, x - r.xMin, ref lo, ref hi)
                || !Bound(dx, r.xMax - x, ref lo, ref hi)
                || !Bound(-dy, y - r.yMin, ref lo, ref hi)
                || !Bound(dy, r.yMax - y, ref lo, ref hi))
                return false;
            p = new Vector2((float)(x + lo * dx), (float)(y + lo * dy));
            q = new Vector2((float)(x + hi * dx), (float)(y + hi * dy));
            return true;
        }

        static bool Bound(double p, double q, ref double lo, ref double hi)
        {
            if (p == 0)
                return q >= 0;
            double t = q / p;
            if (p < 0)
            {
                if (t > hi)
                    return false;
                lo = Math.Max(lo, t);
            }
            else
            {
                if (t < lo)
                    return false;
                hi = Math.Min(hi, t);
            }
            return true;
        }

        // Upload one mesh and execute one command buffer for this batch; no camera, compute shader or
        // GPU readback.
        public void Submit(RenderTexture target, bool clear, Color clearColor)
        {
            if (vertices.Count == 0 && !clear)
                return;
            mesh.Clear(false);
            mesh.SetVertices(vertices);
            mesh.SetColors(colors);
            mesh.SetTriangles(indices, 0, false);
            mesh.bounds = new Bounds(new Vector3(target.width * .5f, target.height * .5f, 0), new Vector3(target.width, target.height, 1));

            // Convert pixel coordinates to clip space using Unity's platform-specific GPU projection
            // for rendering to a texture.
            props.SetMatrix(Projection, GL.GetGPUProjectionMatrix(Matrix4x4.Ortho(0, target.width, 0, target.height, -1, 1), true));
            command.Clear();

            // Load existing pixels for partial updates, or discard their contents for a full redraw.
            // Store the result for UGUI and the next update.
            command.SetRenderTarget(target, clear ? RenderBufferLoadAction.DontCare : RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
            command.SetViewport(new Rect(0, 0, target.width, target.height));
            if (clear)
                command.ClearRenderTarget(false, true, clearColor);
            if (vertices.Count > 0)
                command.DrawMesh(mesh, Matrix4x4.identity, material, 0, 0, props);
            Graphics.ExecuteCommandBuffer(command);
        }

        // Create a lightweight color-only target: point filtering, no depth, mipmaps or MSAA. Only the
        // plot uses horizontal repeat.
        public static RenderTexture CreateTexture(int width, int height, string name, bool repeat)
        {
            var rt = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default)
            {
                name = name,
                filterMode = FilterMode.Point,
                wrapModeU = repeat ? TextureWrapMode.Repeat : TextureWrapMode.Clamp,
                wrapModeV = TextureWrapMode.Clamp,
                useMipMap = false,
                autoGenerateMips = false,
                antiAliasing = 1,
                hideFlags = HideFlags.HideAndDontSave
            };
            rt.Create();
            return rt;
        }

        // Release native texture storage and destroy the Unity object; safe to call with null.
        public static void Release(RenderTexture rt)
        {
            if (!rt)
                return;
            rt.Release();
            UnityEngine.Object.Destroy(rt);
        }

        public void Dispose()
        {
            command.Release();
            UnityEngine.Object.Destroy(mesh);
            UnityEngine.Object.Destroy(material);
        }
    }
}
