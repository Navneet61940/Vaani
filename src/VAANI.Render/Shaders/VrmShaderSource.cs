namespace VAANI.Render.Shaders;

/// <summary>
/// HLSL for VRM avatars. <see cref="SkinningLibrary"/> is shared by every pass that draws VRM geometry (AV-c's hologram passes
/// prepend it to their own code); <see cref="LitHlsl"/> is the built-in non-hologram pass (<see cref="Vrm.VrmLitPipeline"/>).
/// <para>Reserved VS registers (bound by <see cref="Vrm.VrmGpuScene.BindDraw"/>): t0 palette (StructuredBuffer of 4 float4
/// rows per joint, row-vector convention), t1/t2 morph position/normal deltas ([target * VertexCount + vertex]), b3 the ACTIVE
/// morph list (only non-zero weights; 2 entries per float4: index, weight, index, weight).</para>
/// </summary>
public static class VrmShaderSource
{
    public const int MaxActiveMorphs = 256;
    public const string VertexProfile = "vs_5_0";
    public const string PixelProfile = "ps_5_0";

    public const string SkinningLibrary = """
        // ---- VAANI VRM skinning library (keep in sync with VAANI.Render.Vrm.VrmGpuScene) ----
        #define VRM_MAX_ACTIVE_MORPHS 256

        struct VrmPaletteEntry { float4 r0; float4 r1; float4 r2; float4 r3; };
        StructuredBuffer<VrmPaletteEntry> VrmPalette : register(t0);
        StructuredBuffer<float3> VrmMorphPositionDeltas : register(t1);
        StructuredBuffer<float3> VrmMorphNormalDeltas   : register(t2);

        cbuffer VrmMorphConstants : register(b3)
        {
            uint   VrmActiveMorphCount;
            uint   VrmMorphVertexCount;
            uint2  VrmMorphPad;
            float4 VrmActiveMorphs[VRM_MAX_ACTIVE_MORPHS / 2];   // (index, weight, index, weight)
        };

        struct VrmVertexInput
        {
            float3 Position : POSITION;
            float3 Normal   : NORMAL;
            float2 TexCoord : TEXCOORD0;
            uint4  Joints   : BLENDINDICES;
            float4 Weights  : BLENDWEIGHT;
            uint   VertexId : SV_VertexID;
        };

        struct VrmSkinnedVertex
        {
            float3 Position;      // scene space
            float3 Normal;        // scene space, not normalised
            float3 BindPosition;  // file bind space, un-morphed (stable object-space coordinate)
            float2 TexCoord;
        };

        float4x4 VrmJoint(uint j)
        {
            VrmPaletteEntry e = VrmPalette[j];
            return float4x4(e.r0, e.r1, e.r2, e.r3);
        }

        VrmSkinnedVertex VrmSkinVertex(VrmVertexInput input)
        {
            float3 p = input.Position;
            float3 n = input.Normal;
            [loop]
            for (uint k = 0; k < VrmActiveMorphCount; ++k)
            {
                float4 e = VrmActiveMorphs[k >> 1];
                float2 iw = (k & 1) ? e.zw : e.xy;
                uint index = (uint)iw.x * VrmMorphVertexCount + input.VertexId;
                p += iw.y * VrmMorphPositionDeltas[index];
                n += iw.y * VrmMorphNormalDeltas[index];
            }
            float4x4 skin = VrmJoint(input.Joints.x) * input.Weights.x
                          + VrmJoint(input.Joints.y) * input.Weights.y
                          + VrmJoint(input.Joints.z) * input.Weights.z
                          + VrmJoint(input.Joints.w) * input.Weights.w;
            VrmSkinnedVertex o;
            o.Position = mul(float4(p, 1.0f), skin).xyz;
            o.Normal = mul(float4(n, 0.0f), skin).xyz;
            o.BindPosition = input.Position;
            o.TexCoord = input.TexCoord;
            return o;
        }
        // ---- end of VRM skinning library ----
        """;

    /// <summary>Built-in lit VRM pass: same look as the clay pass (wrapped key light, brand blue fresnel rim), b0/b1 like
    /// <see cref="AvatarShaderSource"/>; alpha = BaseColorFactor.a.</summary>
    public static readonly string LitHlsl = SkinningLibrary + """

        cbuffer FrameConstants : register(b0)
        {
            row_major float4x4 View;
            row_major float4x4 Projection;
            float3 CameraPosition;
            float  TimeSeconds;
            float3 KeyLightDirection;
            float  RimPower;
            float4 RimColor;
            float4 RimColorHi;
            float4 AccentColor;
            float  RimStrength;
            float  AccentStrength;
            float  AmbientStrength;
            float  FramePad0;
        };

        cbuffer MaterialConstants : register(b1)
        {
            float4 BaseColorFactor;
            int    HasBaseColorTexture;
            int    MorphTargetCount;
            int    MaterialPad0;
            int    MaterialPad1;
        };

        struct VSOutput
        {
            float4 ClipPosition  : SV_Position;
            float3 WorldPosition : TEXCOORD0;
            float3 WorldNormal   : TEXCOORD1;
        };

        VSOutput VSMain(VrmVertexInput input)
        {
            VrmSkinnedVertex s = VrmSkinVertex(input);
            VSOutput o;
            o.ClipPosition = mul(mul(float4(s.Position, 1.0f), View), Projection);
            o.WorldPosition = s.Position;
            o.WorldNormal = s.Normal;
            return o;
        }

        float4 PSMain(VSOutput input, bool isFrontFace : SV_IsFrontFace) : SV_Target
        {
            float3 n = normalize(input.WorldNormal);
            if (!isFrontFace) n = -n;
            float3 v = normalize(CameraPosition - input.WorldPosition);
            float3 l = normalize(KeyLightDirection);
            float3 baseColor = BaseColorFactor.rgb;
            float ndl = dot(n, l);
            float wrapped = saturate((ndl + 0.6f) / 1.6f);
            float3 ambient = baseColor * AmbientStrength * lerp(float3(1.0f, 1.0f, 1.0f), RimColorHi.rgb, 0.45f);
            float3 diffuse = baseColor * (1.0f - AmbientStrength) * wrapped * 0.9f;
            float facing = saturate(dot(n, v));
            float fresnel = pow(1.0f - facing, max(RimPower, 0.01f));
            float3 rimColor = lerp(RimColor.rgb, RimColorHi.rgb, saturate(fresnel * 1.25f));
            float rimMix = saturate(fresnel * RimStrength);
            float3 accent = AccentColor.rgb * fresnel * saturate(ndl) * AccentStrength;
            float3 color = lerp(ambient + diffuse, rimColor, rimMix) + accent;
            return float4(saturate(color), saturate(BaseColorFactor.a));
        }
        """;
}
