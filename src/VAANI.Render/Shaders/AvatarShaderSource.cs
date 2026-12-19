namespace VAANI.Render.Shaders;

/// <summary>
/// HLSL of the skinned avatar pass (compiled at runtime: VSMain vs_5_0, PSMain ps_5_0).
/// Register map: b0 FrameConstants (VS+PS), b1 MaterialConstants (VS+PS), b2 SkinConstants (VS, 128 row_major joints),
/// b3 MorphConstants (VS, 64 weights as float4[16] + vertex count), t0/t1 morph position/normal deltas (VS),
/// t2 base colour texture + s0 sampler (PS).
/// Conventions: row-vector matrices (mul(v, M)), every matrix row_major, so C# System.Numerics matrices upload untransposed.
/// Look: clean flat "hologram-lit" - soft wrapped key light on the base colour with a cool ambient, fresnel rim
/// #0B3CF2 -> #5B7BFF, a faint warm #FF8F3C hint near grazing on the light side, NO specular highlight, alpha 1.
/// </summary>
public static class AvatarShaderSource
{
    public const string VertexEntryPoint = "VSMain";
    public const string PixelEntryPoint = "PSMain";
    public const string VertexProfile = "vs_5_0";
    public const string PixelProfile = "ps_5_0";
    public const string SourceName = "AvatarShaderSource.hlsl";

    public const string Hlsl = """
        // VAANI avatar pass. Keep register / layout in sync with VAANI.Render.Device.AvatarDrawPass and ShaderConstants.cs.
        #define MAX_JOINTS 128
        #define MAX_MORPH_TARGETS 64

        cbuffer FrameConstants : register(b0)
        {
            row_major float4x4 View;
            row_major float4x4 Projection;
            float3 CameraPosition;
            float  TimeSeconds;
            float3 KeyLightDirection;   // surface -> light, unit length
            float  RimPower;
            float4 RimColor;            // #0B3CF2
            float4 RimColorHi;          // #5B7BFF
            float4 AccentColor;         // #FF8F3C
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

        cbuffer SkinConstants : register(b2)
        {
            row_major float4x4 Palette[MAX_JOINTS];
        };

        cbuffer MorphConstants : register(b3)
        {
            float4 MorphWeights[MAX_MORPH_TARGETS / 4];
            uint   MorphVertexCount;
            uint3  MorphPad;
        };

        StructuredBuffer<float3> MorphPositionDeltas : register(t0);
        StructuredBuffer<float3> MorphNormalDeltas   : register(t1);
        Texture2D    BaseColorTexture : register(t2);
        SamplerState BaseColorSampler : register(s0);

        struct VSInput
        {
            float3 Position : POSITION;
            float3 Normal   : NORMAL;
            float2 TexCoord : TEXCOORD0;
            uint4  Joints   : BLENDINDICES;
            float4 Weights  : BLENDWEIGHT;
            uint   VertexId : SV_VertexID;
        };

        struct VSOutput
        {
            float4 ClipPosition  : SV_Position;
            float3 WorldPosition : TEXCOORD0;
            float3 WorldNormal   : TEXCOORD1;
            float2 TexCoord      : TEXCOORD2;
        };

        VSOutput VSMain(VSInput input)
        {
            float3 position = input.Position;
            float3 normal = input.Normal;

            // Optional morph blend: deltas laid out [target * MorphVertexCount + vertex].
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

            // 4-bone linear blend skinning. Vertices with no weight stay in model space.
            float weightSum = input.Weights.x + input.Weights.y + input.Weights.z + input.Weights.w;
            float3 skinnedPosition = position;
            float3 skinnedNormal = normal;
            if (weightSum > 1e-6f)
            {
                float4x4 skin = Palette[input.Joints.x] * input.Weights.x
                              + Palette[input.Joints.y] * input.Weights.y
                              + Palette[input.Joints.z] * input.Weights.z
                              + Palette[input.Joints.w] * input.Weights.w;
                skinnedPosition = mul(float4(position, 1.0f), skin).xyz;
                skinnedNormal = mul(float4(normal, 0.0f), skin).xyz;
            }

            VSOutput output;
            float4 world = float4(skinnedPosition, 1.0f);
            output.ClipPosition = mul(mul(world, View), Projection);
            output.WorldPosition = skinnedPosition;
            output.WorldNormal = skinnedNormal;
            output.TexCoord = input.TexCoord;
            return output;
        }

        float4 PSMain(VSOutput input, bool isFrontFace : SV_IsFrontFace) : SV_Target
        {
            float3 n = normalize(input.WorldNormal);
            if (!isFrontFace) n = -n;                       // double-sided material: light the back face too
            float3 v = normalize(CameraPosition - input.WorldPosition);
            float3 l = normalize(KeyLightDirection);

            float3 baseColor = BaseColorFactor.rgb;
            if (HasBaseColorTexture != 0)
                baseColor *= BaseColorTexture.Sample(BaseColorSampler, input.TexCoord).rgb;

            // Soft wrapped key light (no hard terminator) + cool hologram ambient tinted toward the light brand blue.
            float ndl = dot(n, l);
            float wrapped = saturate((ndl + 0.6f) / 1.6f);
            float3 ambient = baseColor * AmbientStrength * lerp(float3(1.0f, 1.0f, 1.0f), RimColorHi.rgb, 0.45f);
            float3 diffuse = baseColor * (1.0f - AmbientStrength) * wrapped * 0.9f;

            // Fresnel rim: deep blue at moderate grazing, light blue at full grazing. The rim REPLACES the lit base toward
            // grazing (lerp, not add) so edges stay a clean brand blue instead of blowing out to white. No specular term.
            float facing = saturate(dot(n, v));
            float fresnel = pow(1.0f - facing, max(RimPower, 0.01f));
            float3 rimColor = lerp(RimColor.rgb, RimColorHi.rgb, saturate(fresnel * 1.25f));
            float rimMix = saturate(fresnel * RimStrength);

            // Faint warm accent hint near grazing, only on the side facing the key light.
            float3 accent = AccentColor.rgb * fresnel * saturate(ndl) * AccentStrength;

            float3 color = lerp(ambient + diffuse, rimColor, rimMix) + accent;
            return float4(saturate(color), 1.0f);
        }
        """;
}
