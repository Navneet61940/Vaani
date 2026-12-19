namespace VAANI.Render.Hologram;

/// <summary>
/// HLSL of the hologram pipeline (compiled at startup with D3DCompiler, vs_5_0 / ps_5_0). One source, several entry points.
/// Registers: b0 HoloFrame (all stages), b1 HoloDraw (avatar), b2 HoloPost (post); t0/t1 morph position/normal deltas
/// (GpuMesh layout [target * VertexCount + vertex]), t2 glyph atlas, t3 joint palette StructuredBuffer&lt;float4x4&gt;
/// (no 128-joint cbuffer limit), t4/t5 post inputs; s0 linear clamp, s1 linear wrap (atlas).
/// Row-vector matrices, row_major everywhere (System.Numerics uploads untransposed).
/// </summary>
public static class HologramShaderSource
{
    public const string SourceName = "HologramShaderSource.hlsl";
    public const string VertexProfile = "vs_5_0";
    public const string PixelProfile = "ps_5_0";

    /// <summary>Shared part: cbuffers b0-b2, helpers, AvatarOut, every pixel shader, rain/floor/eye/post vertex shaders.</summary>
    public const string Hlsl = """
        // VAANI hologram pipeline. Keep in sync with VAANI.Render.Hologram.HologramConstants.
        #define MAX_MORPH_TARGETS 128
        #define TAG_BODY 0
        #define TAG_FACE 1
        #define TAG_HAIR 2
        #define TAG_EYE 3
        #define TAG_CLOTH 4
        #define TAG_OTHER 5
        #define TAG_FACE_DETAIL 6

        cbuffer HoloFrame : register(b0)
        {
            row_major float4x4 View;
            row_major float4x4 Projection;
            row_major float4x4 Mirror;      // identity, or reflection about the floor plane
            float3 CameraPosition; float Time;
            float4 RimColor;     // rgb, w = rim strength
            float4 FillLow;      // rgb, w = fill strength
            float4 FillHigh;     // rgb, w = glyph strength
            float4 GlyphColor;   // rgb, w = scanline strength
            float4 HairStreak;   // rgb, w = brightness (flicker applied)
            float4 EyeColor;     // rgb, w = eye glow
            float4 RainColor;    // rgb, w = rain time (speed-integrated)
            float4 FloorColor;   // rgb, w = floor radius (m)
            float4 Body;         // x min Y, y max Y, z floor Y, w reflection strength
            float4 Fx;           // x glitch amount, y glitch band centre (0..1 screen), z is-reflection, w glyph scroll time
            float4 Viewport;     // w, h, 1/w, 1/h
            float4 RainParams;   // x column count, y parallax px, z cell px (near), w head centre X (model)
            float4 FloorCentre;  // xyz, w pulse 0..1
            float4 EyeL;         // xyz, w size (m)
            float4 EyeR;         // xyz, w openness 0..1
        };

        cbuffer HoloDraw : register(b1)
        {
            int  Tag;
            int  MorphTargetCount;
            uint MorphVertexCount;
            uint PaletteOffset;
            float4 MorphWeights[MAX_MORPH_TARGETS / 4];
        };

        cbuffer HoloPost : register(b2)
        {
            float4 PostTexel;    // xy source texel size, z threshold, w knee
            float4 PostParams;   // x bloom intensity, y exposure, z vignette, w background mode (0 black, 1 night gradient, 2 premultiplied alpha)
        };

        Texture2D<float>           GlyphAtlas          : register(t2);   // PS only
        Texture2D<float4>          PostSource          : register(t4);
        Texture2D<float4>          PostSecond          : register(t5);
        SamplerState LinearClamp : register(s0);
        SamplerState LinearWrap  : register(s1);

        // ------------------------------------------------------------------ helpers
        float Hash11(float p) { p = frac(p * 0.1031f); p *= p + 33.33f; p *= p + p; return frac(p); }
        float Hash21(float2 p) { float3 p3 = frac(float3(p.xyx) * 0.1031f); p3 += dot(p3, p3.yzx + 33.33f); return frac((p3.x + p3.y) * p3.z); }
        float Hash31(float3 p) { p = frac(p * 0.1031f); p += dot(p, p.zyx + 31.32f); return frac((p.x + p.y) * p.z); }
        // integer hash (PCG-style) for per-instance / per-cell seeds: good distribution for small consecutive integers
        float HashU(uint v)
        {
            v = v * 747796405u + 2891336453u;
            uint w = ((v >> ((v >> 28u) + 4u)) ^ v) * 277803737u;
            w = (w >> 22u) ^ w;
            return (float)(w & 0x00FFFFFFu) / 16777216.0f;
        }
        float HashU2(uint a, uint b) { return HashU(a * 1664525u + b * 1013904223u + 0x9E3779B9u); }
        float Luma(float3 c) { return dot(c, float3(0.2126f, 0.7152f, 0.0722f)); }

        // One glyph cell lookup: uv in cell units. Returns coverage 0..1 of a (possibly empty) glyph.
        float GlyphAt(float2 uv, float density, float seed, float changeTime)
        {
            float2 cell = floor(uv);
            float2 local = frac(uv);
            float h = Hash21(cell + seed);
            if (h > density) return 0.0f;
            float epoch = floor(changeTime * (0.15f + 0.5f * Hash11(h * 91.7f)) + h * 13.0f);
            float pick = Hash21(cell * 1.37f + epoch + seed * 3.1f);
            float glyph = pick < 0.78f ? (pick < 0.40f ? 0.0f : 1.0f) : floor(Hash11(pick * 57.3f) * 16.0f);
            float bright = 0.35f + 0.65f * Hash11(h * 17.9f + epoch);
            float2 atlasUv = float2((glyph + local.x) / 16.0f, local.y);
            float2 dx = ddx(uv) / float2(16.0f, 1.0f);
            float2 dy = ddy(uv) / float2(16.0f, 1.0f);
            return GlyphAtlas.SampleGrad(LinearWrap, atlasUv, dx, dy) * bright;
        }

        // Thin circuit traces on a coarse grid with random on/off segments and dots at the joints.
        float Circuit(float2 uv, float seed)
        {
            float2 cell = floor(uv);
            float2 f = frac(uv);
            float2 w = fwidth(uv) * 1.2f;
            float h = Hash21(cell + seed * 7.0f);
            float hl = (h < 0.45f) ? 1.0f - smoothstep(0.0f, w.y, abs(f.y - 0.5f)) : 0.0f;  // horizontal trace
            float vl = (Hash11(h * 31.0f) < 0.35f) ? 1.0f - smoothstep(0.0f, w.x, abs(f.x - 0.5f)) : 0.0f;
            float dot_ = (h > 0.82f) ? 1.0f - smoothstep(0.08f, 0.08f + w.x * 2.0f, length(f - 0.5f)) : 0.0f;
            return saturate(max(max(hl, vl) * 0.55f, dot_));
        }

        // ------------------------------------------------------------------ avatar
        struct AvatarOut
        {
            float4 Clip      : SV_Position;
            float3 World     : TEXCOORD0;
            float3 Normal    : TEXCOORD1;
            float3 BindPos   : TEXCOORD2;
            float3 BindNrm   : TEXCOORD3;
        };

        float4 PSAvatar(AvatarOut input, bool isFront : SV_IsFrontFace) : SV_Target
        {
            float3 n = normalize(input.Normal);
            if (Fx.z > 0.5f) isFront = !isFront;   // mirrored winding
            if (!isFront) n = -n;
            float3 v = normalize(CameraPosition - input.World);
            float ndv = saturate(dot(n, v));
            float fres = pow(1.0f - ndv, 2.4f);
            float edge = pow(1.0f - ndv, 5.0f);

            float bodyH = max(Body.y - Body.x, 1e-3f);
            float h = saturate((input.BindPos.y - Body.x) / bodyH);
            float3 fill = lerp(FillLow.rgb, FillHigh.rgb, smoothstep(0.0f, 1.0f, h));
            // soft key light from upper front so concave shapes (mouth, eye sockets) read
            float3 l = normalize(float3(-0.25f, 0.55f, 0.8f));
            float wrap = saturate((dot(n, l) + 0.5f) / 1.5f);

            // tri-planar object-space glyph pattern (sticks to the body while it animates)
            float3 bn = abs(normalize(input.BindNrm + 1e-5f));
            bn = pow(bn, 4.0f); bn /= (bn.x + bn.y + bn.z);
            float3 p = input.BindPos;
            float2 cellSize = float2(0.0105f, 0.0150f);
            float density = 0.55f;
            float glyphGain = 1.0f;
            float fillGain = 0.30f;
            float rimGain = 1.0f;
            float alpha = 0.55f;
            int tag = Tag;
            if (tag == TAG_FACE) { density = 0.08f; fillGain = 0.62f; glyphGain = 0.35f; alpha = 0.85f; }
            else if (tag == TAG_HAIR) { density = 0.12f; fillGain = 0.45f; glyphGain = 0.4f; rimGain = 1.35f; alpha = 0.55f; }
            else if (tag == TAG_EYE) { density = 0.0f; fillGain = 0.2f; glyphGain = 0.0f; alpha = 0.9f; }
            else if (tag == TAG_OTHER) { density = 0.0f; fillGain = 0.10f; glyphGain = 0.0f; rimGain = 0.35f; alpha = 0.75f; }
            else if (tag == TAG_FACE_DETAIL) { density = 0.0f; fillGain = 0.0f; glyphGain = 0.0f; rimGain = 0.0f; alpha = 0.35f; }
            float scroll = Fx.w * 0.012f;
            float gx = GlyphAt(float2(p.z, p.y + scroll) / cellSize, density, 11.0f, Fx.w);
            float gy = GlyphAt(float2(p.x, p.z) / cellSize, density, 23.0f, Fx.w);
            float gz = GlyphAt(float2(p.x, p.y + scroll) / cellSize, density, 37.0f, Fx.w);
            float glyph = gx * bn.x + gy * bn.y + gz * bn.z;
            float2 circuitUv = (bn.x > bn.z) ? p.zy : p.xy;
            float circuit = (tag == TAG_BODY || tag == TAG_CLOTH) ? Circuit(circuitUv / 0.045f, 5.0f) * 0.35f : 0.0f;
            float sparkle = step(0.9965f, Hash31(floor(p * 260.0f))) * (0.6f + 0.4f * sin(Time * 3.0f + Hash31(floor(p * 260.0f) + 3.0f) * 40.0f));

            float3 color = fill * FillLow.w * fillGain * (0.35f + 0.65f * wrap);
            if (tag == TAG_FACE) color += lerp(fill, float3(0.75f, 0.9f, 1.0f), 0.35f) * 0.5f * wrap * wrap * ndv;  // soft light so features read
            float3 glyphTint = lerp(GlyphColor.rgb, HairStreak.rgb, step(0.86f, Hash31(floor(p / 0.05f))));
            color += glyphTint * (glyph * glyphGain + circuit) * FillHigh.w * (1.0f - 0.6f * fres);
            color += GlyphColor.rgb * sparkle * 0.8f;

            if (tag == TAG_HAIR)
            {
                // violet strand streaks: angular stripes around the head axis, wavy along the strand
                float ang = atan2(p.x - RainParams.w, p.z);
                float wave = sin(p.y * 23.0f + ang * 3.0f) * 0.6f + sin(p.y * 7.0f) * 0.8f;
                float s = sin(ang * 19.0f + wave + p.y * 4.0f) * 0.6f + sin(ang * 47.0f - p.y * 9.0f + 1.3f) * 0.4f;
                float streak = smoothstep(0.38f, 0.9f, s);
                float strand = 0.5f + 0.5f * sin(ang * 140.0f + p.y * 30.0f);
                float3 violet = HairStreak.rgb * float3(1.15f, 0.85f, 1.1f);
                color = lerp(color + RimColor.rgb * 0.10f * strand, violet * (0.55f + 0.35f * strand), streak * 0.85f);
                color += lerp(RimColor.rgb, violet, streak) * 0.12f * strand;
            }
            float3 rim = lerp(RimColor.rgb, float3(0.85f, 0.95f, 1.0f), edge * 0.6f);
            color += rim * fres * RimColor.w * rimGain + rim * edge * 0.9f * rimGain;

            // feature lineation: normal discontinuities (lip line, lid fold, nose, brow ridge) drawn as thin light strokes, so
            // expressions read through the flat translucent fill at a 512 px face crop
            if (tag == TAG_FACE || tag == TAG_EYE)
            {
                float crease = saturate((length(fwidth(n)) - 0.12f) * 2.2f);
                color += lerp(RimColor.rgb, float3(0.85f, 0.95f, 1.0f), 0.5f) * crease * 0.55f;
            }
            if (tag == TAG_FACE_DETAIL)
                color = lerp(RimColor.rgb, float3(0.9f, 0.97f, 1.0f), 0.4f) * 0.32f;   // soft brow strip (shape only from geometry)
            if (tag == TAG_EYE)
                color += EyeColor.rgb * EyeColor.w * (0.35f + 0.65f * ndv);   // HDR, bloom makes the halo

            // scanlines + glitch band
            float2 sp = input.Clip.xy;
            float scan = 1.0f - GlyphColor.w * (0.5f + 0.5f * sin(sp.y * 1.5708f + Time * 1.7f));
            float bandDist = abs(sp.y * Viewport.w - Fx.y);
            float band = Fx.x * (1.0f - smoothstep(0.0f, 0.012f, bandDist));
            color *= scan;
            color += band * RimColor.rgb * 0.6f;
            color *= HairStreak.w;

            float a = saturate(alpha + fres * 0.35f);
            if (Fx.z > 0.5f)
            {
                // reflection: fade with distance below the floor
                float below = max(Body.z - input.World.y, 0.0f);
                float fade = Body.w * exp(-below * 6.0f);
                return float4(color * fade, a * fade);
            }
            return float4(color * a, a);  // premultiplied
        }

        // ------------------------------------------------------------------ code rain (instanced columns)
        struct RainOut
        {
            float4 Clip   : SV_Position;
            float4 Params : TEXCOORD0;   // x column seed, y cell px, z layer brightness, w speed
            float2 Local  : TEXCOORD1;   // x 0..1 across the column, y pixel y
        };

        RainOut VSRain(uint vid : SV_VertexID, uint iid : SV_InstanceID)
        {
            float seed = (float)iid + 1.0f;
            uint layer = iid % 3u;
            float layerScale = layer == 0u ? 0.5f : (layer == 1u ? 0.7f : 1.0f);
            float cellPx = RainParams.z * layerScale;
            float bright = layer == 0u ? 0.13f : (layer == 1u ? 0.26f : 0.45f);
            float parallax = RainParams.y * (layer == 0u ? 0.25f : (layer == 1u ? 0.55f : 1.0f));
            float cx = (HashU2(iid, 1u) * 1.1f - 0.05f) * Viewport.x + parallax;
            float2 corner = float2((vid == 1u || vid == 2u || vid == 4u) ? 1.0f : 0.0f, (vid == 2u || vid == 4u || vid == 5u) ? 1.0f : 0.0f);
            float px = cx + (corner.x - 0.5f) * cellPx;
            float py = corner.y * Viewport.y;
            RainOut o;
            o.Clip = float4(px * Viewport.z * 2.0f - 1.0f, 1.0f - py * Viewport.w * 2.0f, 0.999f, 1.0f);
            o.Params = float4(seed, cellPx, bright, 0.35f + 0.9f * HashU2(iid, 2u));
            o.Local = float2(corner.x, py);
            return o;
        }

        float4 PSRain(RainOut input) : SV_Target
        {
            float seed = input.Params.x;
            uint iseed = (uint)seed;
            float cellPx = input.Params.y;
            float rowF = input.Local.y / (cellPx * 1.25f);
            float row = floor(rowF);
            float rows = Viewport.y / (cellPx * 1.25f);
            float trail = 8.0f + 22.0f * HashU2(iseed, 3u);
            float cycle = rows + trail + 25.0f * HashU2(iseed, 4u);
            float headRow = frac(RainColor.w * input.Params.w * 0.09f + HashU2(iseed, 5u)) * cycle;
            float d = headRow - row;
            float lit = (d >= 0.0f && d <= trail) ? pow(1.0f - d / trail, 1.6f) : 0.0f;
            float headBoost = (d >= 0.0f && d < 1.0f) ? 1.0f : 0.0f;
            uint irow = (uint)max(row, 0.0f);
            float baseline = 0.09f * step(0.35f, HashU2(iseed * 977u + irow, 6u));   // faint static glyphs along the column
            float epoch = floor(RainColor.w * 1.5f + HashU2(irow, iseed) * 7.0f);
            float pick = HashU2(iseed * 7919u + irow, (uint)epoch);
            float glyph = pick < 0.85f ? (pick < 0.45f ? 0.0f : 1.0f) : floor(HashU2(iseed + irow, 9u) * 16.0f);
            float2 local = float2(input.Local.x, frac(rowF) * 1.25f);
            if (local.y > 1.0f) return float4(0, 0, 0, 0);
            float cov = GlyphAtlas.SampleLevel(LinearClamp, float2((glyph + local.x) / 16.0f, local.y), 0.0f);
            float3 c = RainColor.rgb * input.Params.z * (baseline + lit * 0.9f) + float3(0.75f, 0.95f, 1.0f) * headBoost * input.Params.z * 1.4f;
            return float4(c * cov, 0.0f);
        }

        // ------------------------------------------------------------------ floor glow
        struct FloorOut { float4 Clip : SV_Position; float2 Local : TEXCOORD0; };

        FloorOut VSFloor(uint vid : SV_VertexID)
        {
            float2 corner = float2((vid == 1u || vid == 2u || vid == 4u) ? 1.0f : -1.0f, (vid == 2u || vid == 4u || vid == 5u) ? 1.0f : -1.0f);
            float r = FloorColor.w * 2.6f;
            float3 world = FloorCentre.xyz + float3(corner.x * r, 0.0f, corner.y * r);
            FloorOut o;
            o.Clip = mul(mul(float4(world, 1.0f), View), Projection);
            o.Local = corner * 2.6f;
            return o;
        }

        float4 PSFloor(FloorOut input) : SV_Target
        {
            float d = length(input.Local);
            float spot = exp(-d * d * 3.2f);
            float halo = exp(-d * d * 0.55f) * 0.22f;
            float ring = exp(-pow((d - 1.05f) / 0.06f, 2.0f)) * 0.04f * (0.7f + 0.3f * FloorCentre.w);
            float3 c = FloorColor.rgb * (spot * 0.9f + halo + ring) * HairStreak.w;
            c += float3(0.7f, 0.85f, 1.0f) * exp(-d * d * 14.0f) * 0.35f * HairStreak.w;
            return float4(c, 0.0f);
        }

        // ------------------------------------------------------------------ eye glow billboards
        struct EyeOut { float4 Clip : SV_Position; float2 Local : TEXCOORD0; };

        EyeOut VSEye(uint vid : SV_VertexID, uint iid : SV_InstanceID)
        {
            float2 corner = float2((vid == 1u || vid == 2u || vid == 4u) ? 1.0f : -1.0f, (vid == 2u || vid == 4u || vid == 5u) ? 1.0f : -1.0f);
            float3 centre = iid == 0u ? EyeL.xyz : EyeR.xyz;
            float size = EyeL.w;
            float4 viewPos = mul(float4(centre, 1.0f), View);
            viewPos.xy += corner * size;
            viewPos.z += size * 2.5f;   // toward the camera (right-handed view: camera looks down -Z); eye bones sit inside the head
            EyeOut o;
            o.Clip = mul(viewPos, Projection);
            o.Local = corner;
            return o;
        }

        float4 PSEye(EyeOut input) : SV_Target
        {
            float r2 = dot(input.Local, input.Local);
            float core = exp(-r2 * 22.0f);
            float halo = exp(-r2 * 5.0f) * 0.35f;
            float open = EyeR.w;
            float3 c = EyeColor.rgb * EyeColor.w * open * (core * 3.5f + halo) * HairStreak.w;
            return float4(c, 0.0f);
        }

        // ------------------------------------------------------------------ post
        struct FsOut { float4 Clip : SV_Position; float2 Uv : TEXCOORD0; };

        FsOut VSFullscreen(uint vid : SV_VertexID)
        {
            FsOut o;
            float2 uv = float2((vid << 1) & 2, vid & 2);
            o.Uv = uv;
            o.Clip = float4(uv * float2(2.0f, -2.0f) + float2(-1.0f, 1.0f), 0.0f, 1.0f);
            return o;
        }

        float4 PSBright(FsOut input) : SV_Target
        {
            float2 t = PostTexel.xy;
            float3 c = PostSource.SampleLevel(LinearClamp, input.Uv + t * float2(-0.5f, -0.5f), 0).rgb
                     + PostSource.SampleLevel(LinearClamp, input.Uv + t * float2( 0.5f, -0.5f), 0).rgb
                     + PostSource.SampleLevel(LinearClamp, input.Uv + t * float2(-0.5f,  0.5f), 0).rgb
                     + PostSource.SampleLevel(LinearClamp, input.Uv + t * float2( 0.5f,  0.5f), 0).rgb;
            c *= 0.25f;
            float l = max(c.r, max(c.g, c.b));
            float knee = PostTexel.w;
            float soft = clamp(l - PostTexel.z + knee, 0.0f, 2.0f * knee);
            soft = soft * soft / (4.0f * knee + 1e-4f);
            float contrib = max(soft, l - PostTexel.z) / max(l, 1e-4f);
            return float4(c * contrib, 1.0f);
        }

        float4 PSDown(FsOut input) : SV_Target
        {
            float2 t = PostTexel.xy;
            float3 c = PostSource.SampleLevel(LinearClamp, input.Uv, 0).rgb * 0.5f;
            c += PostSource.SampleLevel(LinearClamp, input.Uv + t * float2(-1.0f, -1.0f), 0).rgb * 0.125f;
            c += PostSource.SampleLevel(LinearClamp, input.Uv + t * float2( 1.0f, -1.0f), 0).rgb * 0.125f;
            c += PostSource.SampleLevel(LinearClamp, input.Uv + t * float2(-1.0f,  1.0f), 0).rgb * 0.125f;
            c += PostSource.SampleLevel(LinearClamp, input.Uv + t * float2( 1.0f,  1.0f), 0).rgb * 0.125f;
            return float4(c, 1.0f);
        }

        float4 PSUp(FsOut input) : SV_Target
        {
            float2 t = PostTexel.xy;
            float3 c = PostSource.SampleLevel(LinearClamp, input.Uv, 0).rgb * 4.0f;
            c += PostSource.SampleLevel(LinearClamp, input.Uv + t * float2(-1, 0), 0).rgb * 2.0f;
            c += PostSource.SampleLevel(LinearClamp, input.Uv + t * float2( 1, 0), 0).rgb * 2.0f;
            c += PostSource.SampleLevel(LinearClamp, input.Uv + t * float2( 0,-1), 0).rgb * 2.0f;
            c += PostSource.SampleLevel(LinearClamp, input.Uv + t * float2( 0, 1), 0).rgb * 2.0f;
            c += PostSource.SampleLevel(LinearClamp, input.Uv + t * float2(-1,-1), 0).rgb;
            c += PostSource.SampleLevel(LinearClamp, input.Uv + t * float2( 1,-1), 0).rgb;
            c += PostSource.SampleLevel(LinearClamp, input.Uv + t * float2(-1, 1), 0).rgb;
            c += PostSource.SampleLevel(LinearClamp, input.Uv + t * float2( 1, 1), 0).rgb;
            return float4(c / 16.0f, 1.0f);
        }

        float4 PSComposite(FsOut input) : SV_Target
        {
            float3 scene = PostSource.SampleLevel(LinearClamp, input.Uv, 0).rgb;
            float3 bloom = PostSecond.SampleLevel(LinearClamp, input.Uv, 0).rgb;
            float3 c = scene + bloom * PostParams.x;
            c = 1.0f - exp(-c * PostParams.y);                 // filmic-ish shoulder; hot cores go to white
            float2 q = input.Uv - 0.5f;
            if (PostParams.w < 0.5f)
            {
                c *= 1.0f - PostParams.z * dot(q, q) * 1.6f;       // soft vignette
                c = pow(saturate(c), 1.0f / 1.1f);
                return float4(c, 1.0f);
            }
            // Stage modes (scene cleared to 0): the light fades out at the outer edge so the frame has no visible border.
            float2 uv = input.Uv;
            float4 s4 = saturate(float4(uv.x, 1.0f - uv.x, uv.y, 1.0f - uv.y) / 0.09f);
            s4 = s4 * s4 * (3.0f - 2.0f * s4);
            float edge = s4.x * s4.y * s4.z * s4.w;
            c *= 1.0f - PostParams.z * dot(q, q) * 0.8f;
            float3 light = pow(saturate(c), 1.0f / 1.1f) * edge;
            if (PostParams.w > 1.5f)
            {
                float a = saturate(max(light.r, max(light.g, light.b)));
                return float4(light, a);                         // premultiplied: colour <= alpha
            }
            // Night gradient (mirrors HologramBackdrop.At): Night0, a soft centre lift and a floor band, all fading to Night0 at the edge.
            float3 night0 = float3(0.02745f, 0.04706f, 0.14902f);
            float2 d = float2((uv.x - 0.5f) / 0.42f, (uv.y - 0.42f) / 0.55f);
            float centre = exp(-dot(d, d) * 1.6f) * 0.55f;
            float2 f = float2((uv.x - 0.5f) / 0.36f, (uv.y - 0.93f) / 0.07f);
            float floorGlow = exp(-dot(f, f)) * 0.5f;
            float3 bg = saturate(night0 + (float3(0.085f, 0.095f, 0.30f) - night0) * centre * edge + float3(0.06f, 0.16f, 0.30f) * floorGlow * edge);
            return float4(1.0f - (1.0f - bg) * (1.0f - light), 1.0f);   // screen: the hologram light over the backdrop
        }
        """;

    /// <summary>
    /// Avatar vertex shader for a plain <see cref="Device.GpuMesh"/> (own skinning: palette StructuredBuffer t3, morph deltas t0/t1,
    /// morph weights in HoloDraw b1). Compiled as <see cref="Hlsl"/> + this.
    /// </summary>
    public const string GpuMeshVertexShader = """
        StructuredBuffer<float3>   MorphPositionDeltas : register(t0);
        StructuredBuffer<float3>   MorphNormalDeltas   : register(t1);
        StructuredBuffer<float4x4> JointPalette        : register(t3);

        struct AvatarIn
        {
            float3 Position : POSITION;
            float3 Normal   : NORMAL;
            float2 TexCoord : TEXCOORD0;
            uint4  Joints   : BLENDINDICES;
            float4 Weights  : BLENDWEIGHT;
            uint   VertexId : SV_VertexID;
        };

        AvatarOut VSAvatar(AvatarIn input)
        {
            float3 position = input.Position;
            float3 normal = input.Normal;
            if (MorphTargetCount > 0)
            {
                uint count = (uint)min(MorphTargetCount, MAX_MORPH_TARGETS);
                [loop]
                for (uint t = 0; t < count; ++t)
                {
                    float w = MorphWeights[t >> 2][t & 3];
                    if (w != 0.0f)
                    {
                        uint index = t * MorphVertexCount + input.VertexId;
                        position += w * MorphPositionDeltas[index];
                        normal += w * MorphNormalDeltas[index];
                    }
                }
            }
            float weightSum = input.Weights.x + input.Weights.y + input.Weights.z + input.Weights.w;
            float3 sp = position;
            float3 sn = normal;
            if (weightSum > 1e-6f)
            {
                float4x4 skin = JointPalette[PaletteOffset + input.Joints.x] * input.Weights.x
                              + JointPalette[PaletteOffset + input.Joints.y] * input.Weights.y
                              + JointPalette[PaletteOffset + input.Joints.z] * input.Weights.z
                              + JointPalette[PaletteOffset + input.Joints.w] * input.Weights.w;
                sp = mul(float4(position, 1.0f), skin).xyz;
                sn = mul(float4(normal, 0.0f), skin).xyz;
            }
            float4 world = mul(float4(sp, 1.0f), Mirror);
            AvatarOut o;
            o.Clip = mul(mul(world, View), Projection);
            o.World = world.xyz;
            o.Normal = mul(float4(sn, 0.0f), Mirror).xyz;
            o.BindPos = position;
            o.BindNrm = normal;
            return o;
        }

        """;

    /// <summary>
    /// Avatar vertex shader for a VRM scene drawn through <c>VrmGpuScene</c>. Compiled as
    /// <c>VrmShaderSource.SkinningLibrary</c> + <see cref="Hlsl"/> + this (VS registers t0..t2 and b3 belong to the library).
    /// </summary>
    public const string VrmVertexShader = """
        AvatarOut VSAvatarVrm(VrmVertexInput input)
        {
            VrmSkinnedVertex sv = VrmSkinVertex(input);
            float4 world = mul(float4(sv.Position, 1.0f), Mirror);
            AvatarOut o;
            o.Clip = mul(mul(world, View), Projection);
            o.World = world.xyz;
            o.Normal = mul(float4(sv.Normal, 0.0f), Mirror).xyz;
            o.BindPos = sv.BindPosition;
            o.BindNrm = input.Normal;
            return o;
        }
        """;
}
