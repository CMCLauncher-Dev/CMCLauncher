// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 皮肤  3D  预览渲染器：以  CPU  软件方式从  2D  纹理图集绘制  Minecraft  皮肤的  3D 
// 预览，执行正交投影、逐像素深度测试与叠加层（帽子、外套、袖子、裤子）的  alpha  混合，无  GPU  依赖。
//
// Skin  3D  preview  renderer:  a  CPU  software  renderer  that  draws  a  3D 
// preview  of  a  Minecraft  skin  from  its  2D  texture  atlas,  performing 
// orthographic  projection,  per-pixel  depth  testing,  and  alpha  blending 
// for  overlay  layers  (hat,  jacket,  sleeves,  pants)  without  any  GPU 
// dependency.
// ============================================================================

using System.Numerics;

namespace CMCLauncher;

/// <summary>
/// A software (CPU) renderer that draws a 3D preview of a Minecraft skin
/// from its 2D texture atlas. It performs perspective-free orthographic
/// projection, per-pixel depth testing, and alpha blending for overlay
/// layers (hat, jacket, sleeves, pants) without any GPU dependency.
/// </summary>
static class SkinPreviewRenderer
{
    /// <summary>
    /// Fixed width of the Minecraft skin texture atlas in pixels.
    /// Classic skins are 64×32; modern skins are 64×64.
    /// </summary>
    const int AtlasWidth = 64;

    /// <summary>RGBA — four bytes per pixel in both the source texture and the output buffer.</summary>
    const int BytesPerPixel = 4;

    /// <summary>
    /// Describes a single quadrilateral face to be rasterized.
    /// <para>
    /// <see cref="Origin"/> is the 3D world position of the top-left corner of the quad.
    /// <see cref="Across"/> is the 3D vector from that corner along the quad's width.
    /// <see cref="Down"/> is the 3D vector from that corner along the quad's height.
    /// <see cref="U"/>/<see cref="V"/> are the top-left atlas texture coordinates.
    /// <see cref="Width"/>/<see cref="Height"/> are the texture region dimensions in atlas pixels.
    /// <see cref="Light"/> is a per-face brightness multiplier (simulates directional lighting).
    /// <see cref="Overlay"/> marks semi-transparent "layer 1" faces (hat, jacket, etc.).
    /// <see cref="Mirror"/> flips the sampled texture horizontally (used for right-side limbs
    /// on classic skins where the atlas only stores one arm/leg).
    /// </para>
    /// </summary>
    readonly record struct Face(
        Vector3 Origin, Vector3 Across, Vector3 Down,
        int U, int V, int Width, int Height, float Light, bool Overlay, bool Mirror
    );

    /// <summary>
    /// Renders a skin preview into an RGBA byte buffer of <paramref name="size"/>×<paramref name="size"/> pixels.
    /// <para>
    /// <paramref name="texture"/> — the raw RGBA skin atlas (64×32 or 64×64).
    /// <paramref name="height"/> — atlas height: 32 (classic) or 64 (modern).
    /// <paramref name="slim"/> — whether the skin uses the "slim" (Alex) arm width of 3 px.
    /// <paramref name="size"/> — output image dimension in pixels (square).
    /// <paramref name="yaw"/> / <paramref name="pitch"/> — camera rotation in radians.
    /// <paramref name="pose"/> — optional limb animation pose (Idle, Walking, Running, Waving).
    /// </para>
    /// </summary>
    public static byte[] Render(byte[] texture, int height, bool slim, int size, float yaw, float pitch, SkinPose pose)
    {
        // Validate that the texture dimensions match the declared atlas height.
        if (height is not (32 or 64) || texture.Length != AtlasWidth * height * BytesPerPixel)
            throw new ArgumentException("Invalid skin texture.", nameof(texture));

        // Modern (64×64) skins have a second layer for hat/jacket/sleeves/pants.
        var modern = height == 64;
        // Arm width in atlas pixels: 3 for slim (Alex) modern skins, 4 otherwise.
        var arm = modern && slim ? 3 : 4;
        var faces = new List<Face>();

        // --- Base body parts (layer 0) ---
        // Head: 8×8×8 cube at y=28 (top of the 32-unit tall model).
        AddBox(0, 28, 0, 8, 8, 8, 0, 0);
        // Head overlay (hat layer): same geometry, sampled from the hat region (u=32, v=0),
        // rendered with 50 % opacity so the base head shows through.
        AddBox(0, 28, 0, 8, 8, 8, 32, 0, overlay: .5f);
        // Body/torso: 8 wide × 12 tall × 4 deep, centered at y=18.
        AddBox(0, 18, 0, 8, 12, 4, 16, 16);
        // Left arm: attached at x = -(4 + arm/2), 12 tall × 4 deep.
        AddBox(-4 - arm / 2f, 18, 0, arm, 12, 4, 40, 16);
        // Right arm: on classic skins the atlas stores only the left arm, so the right arm
        // reuses the same region (u=40, v=16) with mirroring; modern skins have a dedicated
        // right-arm region (u=32, v=48).
        AddBox(4 + arm / 2f, 18, 0, arm, 12, 4, modern ? 32 : 40, modern ? 48 : 16, mirror: !modern);
        // Left leg: 4 wide × 12 tall × 4 deep, centered at x=-2, y=6.
        AddBox(-2, 6, 0, 4, 12, 4, 0, 16);
        // Right leg: same mirroring logic as the right arm.
        AddBox(2, 6, 0, 4, 12, 4, modern ? 16 : 0, modern ? 48 : 16, mirror: !modern);

        // --- Overlay body parts (layer 1, modern skins only) ---
        // These are semi-transparent "clothing" layers rendered on top of the base body.
        if (modern)
        {
            // Jacket (torso overlay): sampled from u=16, v=32, 25 % opacity.
            AddBox(0, 18, 0, 8, 12, 4, 16, 32, overlay: .25f);
            // Left sleeve: sampled from u=40, v=32.
            AddBox(-4 - arm / 2f, 18, 0, arm, 12, 4, 40, 32, overlay: .25f);
            // Right sleeve: sampled from u=48, v=48.
            AddBox(4 + arm / 2f, 18, 0, arm, 12, 4, 48, 48, overlay: .25f);
            // Left pants: sampled from u=0, v=32.
            AddBox(-2, 6, 0, 4, 12, 4, 0, 32, overlay: .25f);
            // Right pants: sampled from u=0, v=48.
            AddBox(2, 6, 0, 4, 12, 4, 0, 48, overlay: .25f);
        }

        // --- Camera setup ---
        // View direction derived from yaw (horizontal) and pitch (vertical) angles.
        var view = new Vector3(MathF.Sin(yaw) * MathF.Cos(pitch), MathF.Sin(pitch), MathF.Cos(yaw) * MathF.Cos(pitch));
        // Camera right vector: perpendicular to both world-up and the view direction.
        var right = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, view));
        // Camera up vector: completes the orthonormal basis.
        var up = Vector3.Cross(view, right);
        // Scale factor: the full model is ~41 units tall; fit it into the output size.
        var scale = size / 41f;
        // Output pixel buffer (RGBA) and per-pixel depth buffer for z-testing.
        var pixels = new byte[size * size * BytesPerPixel];
        var depths = new float[size * size];
        Array.Fill(depths, float.NegativeInfinity);

        // --- Draw loop ---
        // Sort faces: base (non-overlay) faces first, then overlays on top.
        // Within each group, sort back-to-front by the face center's depth along the view axis
        // so that nearer faces are painted last (painter's algorithm).
        foreach (var face in faces.OrderBy(face => face.Overlay)
                     .ThenBy(face => Vector3.Dot(face.Origin + (face.Across + face.Down) / 2, view)))
            // Back-face culling: skip faces whose normal points away from the camera.
            if (Vector3.Dot(Vector3.Cross(face.Down, face.Across), view) > .001f)
                Paint(face);
        return pixels;

        /// <summary>
        /// Adds all six faces of an axis-aligned box (a Minecraft body part) to the face list.
        /// <para>
        /// <paramref name="x"/>/<paramref name="y"/>/<paramref name="z"/> — center of the box in model space.
        /// <paramref name="w"/>/<paramref name="h"/>/<paramref name="d"/> — box dimensions in atlas pixels.
        /// <paramref name="u"/>/<paramref name="v"/> — top-left atlas coordinates of the box's "net" (unfolded texture).
        /// <paramref name="overlay"/> — expansion in pixels for overlay layers (creates a slight gap so the
        ///    base layer remains visible at the edges); also used as the overlay flag.
        /// <paramref name="mirror"/> — mirror the texture horizontally (for right-side limbs on classic skins).
        /// </para>
        /// Applies pose-based limb rotations around the joint pivot (top of the box, offset 1 unit down):
        /// <list type="bullet">
        /// <item><b>Walking</b>: legs swing forward, arms swing backward (stride = 0.52 rad).</item>
        /// <item><b>Running</b>: larger swing (stride = 0.96 rad).</item>
        /// <item><b>Waving</b>: left arm rolls outward at the shoulder (−2.36 rad ≈ −135°).</item>
        /// </list>
        /// </summary>
        void AddBox(float x, float y, float z, int w, int h, int d, int u, int v, float overlay = 0, bool mirror = false)
        {
            // Compute the six bounding planes of the box, expanded by the overlay margin.
            var left = x - w / 2f - overlay;
            var top = y + h / 2f + overlay;
            var front = z + d / 2f + overlay;
            var back = z - d / 2f - overlay;
            var width = w + 2 * overlay;
            var vertical = new Vector3(0, -h - 2 * overlay, 0);
            var horizontal = new Vector3(width, 0, 0);
            var depth = new Vector3(0, 0, d + 2 * overlay);

            // Pose-driven limb swing amplitude (radians).
            var stride = pose == SkinPose.Running ? .96f : pose == SkinPose.Walking ? .52f : 0;
            // Side sign: +1 for right-side parts, −1 for left-side, 0 for center.
            var side = MathF.Sign(x);
            // Legs (y=6) swing in the same direction as the side; arms (y=18, x≠0) swing opposite.
            var limbPitch = y == 6 ? side * stride : x != 0 && y == 18 ? -side * stride : 0;
            // Waving pose: roll the left arm outward at the shoulder.
            var shoulderRoll = pose == SkinPose.Waving && x < -4 && y == 18 ? -2.36f : 0;
            var rotation = Quaternion.CreateFromYawPitchRoll(0, limbPitch, shoulderRoll);
            // Joint pivot: top-center of the box, shifted 1 unit down (mimics Minecraft's joint offset).
            var pivot = new Vector3(x, y + h / 2f - 1, z);

            // Helper: registers one face, rotating its geometry around the pivot.
            void AddFace(Vector3 origin, Vector3 across, Vector3 down, int atlasX, int atlasY, int sw, int sh,
                float light, bool flip)
            {
                faces.Add(new(pivot + Vector3.Transform(origin - pivot, rotation),
                    Vector3.Transform(across, rotation), Vector3.Transform(down, rotation),
                    atlasX, atlasY, sw, sh, light, overlay > 0, flip));
            }

            var right = left + width;
            var bottom = top + vertical.Y;

            // Six faces with per-face brightness to simulate directional lighting:
            // Front (facing camera) = 1.0, sides = 0.76, back = 0.83, top = 0.91, bottom = 0.63.
            // Atlas UV layout for a box net: [left | front | right | back] across, top/bottom above/below front.
            AddFace(new(left, top, front), horizontal, vertical, u + d, v + d, w, h, 1, mirror);       // front
            AddFace(new(right, top, front), -depth, vertical, mirror ? u : u + d + w, v + d, d, h, .76f, false); // right
            AddFace(new(left, top, back), depth, vertical, mirror ? u + d + w : u, v + d, d, h, .76f, false);   // left
            AddFace(new(right, top, back), -horizontal, vertical, u + d * 2 + w, v + d, w, h, .83f, mirror);   // back
            AddFace(new(left, top, back), horizontal, depth, u + d, v, w, d, .91f, mirror);                   // top
            AddFace(new(left, bottom, front), horizontal, -depth, u + d + w, v, w, d, .63f, mirror);          // bottom
        }

        /// <summary>
        /// Orthographic projection: maps a 3D model-space point to 2D screen coordinates.
        /// The model is centered at (0, 16, 0) — roughly the midpoint of the 32-unit tall character —
        /// and scaled to fit the output image.
        /// </summary>
        Vector2 Project(Vector3 point)
        {
            var centered = point - new Vector3(0, 16, 0);
            return new Vector2(size / 2f + Vector3.Dot(centered, right) * scale,
                size / 2f - Vector3.Dot(centered, up) * scale);
        }

        /// <summary>
        /// Rasterizes a single face (quad) into the output pixel buffer using per-pixel
        /// inverse mapping, depth testing, and alpha blending.
        /// <para>
        /// Algorithm:
        /// <ol>
        /// <li>Project the face's three corners (origin, origin+across, origin+down) to screen space.</li>
        /// <li>Compute the 2×2 Jacobian determinant for the inverse screen→UV transform.</li>
        /// <li>Iterate over the face's axis-aligned bounding box in screen space.</li>
        /// <li>For each pixel center, solve for (u, v) in [0,1)² via the inverse transform; skip if outside.</li>
        /// <li>Compute the interpolated view-space depth; skip if behind an already-painted pixel (z-test).</li>
        /// <li>Sample the atlas texture at the corresponding UV, apply per-face lighting,
        ///     and alpha-blend (for overlay faces) into the destination pixel.</li>
        /// </ol>
        /// </para>
        /// </summary>
        void Paint(Face face)
        {
            // Project the face's top-left corner and its two edge vectors to screen space.
            var a = Project(face.Origin);
            var across = Project(face.Origin + face.Across) - a;
            var down = Project(face.Origin + face.Down) - a;
            // Determinant of the 2×2 screen-space basis; used for the inverse transform.
            var det = across.X * down.Y - across.Y * down.X;
            // Axis-aligned bounding box of the projected quad (clamped later to the image).
            var min = a + Vector2.Min(across, Vector2.Zero) + Vector2.Min(down, Vector2.Zero);
            var max = a + Vector2.Max(across, Vector2.Zero) + Vector2.Max(down, Vector2.Zero);
            // View-space depth components for linear interpolation across the face.
            var startDepth = Vector3.Dot(face.Origin, view);
            var acrossDepth = Vector3.Dot(face.Across, view);
            var downDepth = Vector3.Dot(face.Down, view);

            // Iterate over every pixel in the face's bounding box (clamped to the image bounds).
            for (var y = Math.Max(0, (int)MathF.Floor(min.Y)); y < Math.Min(size, (int)MathF.Ceiling(max.Y)); y++)
            for (var x = Math.Max(0, (int)MathF.Floor(min.X)); x < Math.Min(size, (int)MathF.Ceiling(max.X)); x++)
            {
                // Vector from the face origin to this pixel center (half-pixel offset for center sampling).
                var offset = new Vector2(x + .5f, y + .5f) - a;
                // Inverse 2×2 transform: screen offset → (u, v) in [0,1)².
                var u = (offset.X * down.Y - offset.Y * down.X) / det;
                var v = (across.X * offset.Y - across.Y * offset.X) / det;
                // Reject pixels outside the quad.
                if (u < 0 || u >= 1 || v < 0 || v >= 1)
                    continue;
                var index = y * size + x;
                // Interpolated view-space depth for this pixel.
                var z = startDepth + acrossDepth * u + downDepth * v;
                // Depth test: skip if a nearer face has already claimed this pixel.
                if (z < depths[index])
                    continue;
                // Map (u, v) to atlas texture coordinates.
                var tx = (int)(u * face.Width);
                if (face.Mirror)
                    tx = face.Width - 1 - tx;
                var source = ((face.V + (int)(v * face.Height)) * AtlasWidth + face.U + tx) * BytesPerPixel;
                // Overlay faces use the texture's alpha channel; base faces are fully opaque.
                var alpha = face.Overlay ? texture[source + 3] / 255f : 1f;
                if (alpha == 0)
                    continue;
                var dest = index * BytesPerPixel;
                // Premultiplied alpha blend: combine the source (lit) color with what's already behind.
                var behind = pixels[dest + 3] / 255f * (1 - alpha);
                var combined = alpha + behind;
                for (var channel = 0; channel < 3; channel++)
                    pixels[dest + channel] = (byte)MathF.Round(
                        (texture[source + channel] * face.Light * alpha + pixels[dest + channel] * behind) / combined);
                pixels[dest + 3] = (byte)MathF.Round(combined * 255);
                depths[index] = z;
            }
        }
    }
}