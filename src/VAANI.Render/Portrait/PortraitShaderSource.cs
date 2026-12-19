namespace VAANI.Render.Portrait;

/// <summary>
/// HLSL of the portrait pass (vs_5_0 / ps_5_0). One shader, a material mode per draw: 0 skin (scan maps + painted scalp hair), 1 eyeball (procedural iris),
/// 2 eyelid, 3 hair lock (Kajiya-Kay), 4 crystal, 5 teeth. Row-vector matrices, row_major, so System.Numerics matrices upload untransposed.
/// Light: warm key from the upper left, cool soft fill from the right, warm rim from behind; wrapped diffuse with a red terminator for skin. No blue hologram tint.
/// </summary>
public static class PortraitShaderSource
{
    public const string Name = "PortraitShader.hlsl";

    public const string Hlsl = """
        cbuffer Frame : register(b0)
        {
            row_major float4x4 ViewProj;
            float3 CamPos;   float Time;
            float3 KeyDir;   float JawAngle;
            float3 FillDir;  float MouthWide;
            float3 RimDir;   float MouthRound;
            float3 Hinge;    float ExprWeight;
            float4 Misc;     // x hair sway, y lip tint, z breath, w -
        };
        cbuffer Obj : register(b1)
        {
            row_major float4x4 World;
            float4 P0;       // x mode
            float4 P1;       // colour a
            float4 P2;       // colour b
            float4 P3;
        };
        Texture2D TexD : register(t0);   // diffuse (sRGB view)
        Texture2D TexN : register(t1);   // tangent normal map
        Texture2D TexS : register(t2);   // specular map
        SamplerState Samp : register(s0);

        struct VIn { float3 p : POSITION; float3 n : NORMAL; float2 uv : TEXCOORD0; float3 a3 : TEXCOORD1; float4 a4 : TEXCOORD2; };
        struct VOut { float4 pos : SV_Position; float3 wp : TEXCOORD0; float3 wn : TEXCOORD1; float2 uv : TEXCOORD2; float4 a4 : TEXCOORD3; float3 lp : TEXCOORD4; float3 wt : TEXCOORD5; };

        float3 RotX(float3 d, float s, float c) { return float3(d.x, d.y * c - d.z * s, d.y * s + d.z * c); }

        VOut VSMain(VIn i)
        {
            VOut o;
            int mode = (int)P0.x;
            float3 p = i.p, n = i.n, t = float3(0, 0, 0);
            if (mode == 0 || mode == 5)
            {
                if (mode == 0) p += i.a3 * ExprWeight;
                float mw = (mode == 0) ? i.a4.y : 0.0;
                p.x *= 1.0 + mw * (MouthWide * 0.12 - MouthRound * 0.20);
                p.z += mw * MouthRound * 0.45;
                float s, c; sincos(JawAngle * i.a4.x, s, c);
                p = Hinge + RotX(p - Hinge, s, c);
                n = RotX(n, s, c);
            }
            if (mode == 3)
            {
                t = i.a3;
                float sw = Misc.x * i.uv.y * i.uv.y;
                p.x += sin(Time * 1.15 + i.a4.w * 6.2831) * 0.10 * sw;
                p.z += cos(Time * 0.9 + i.a4.w * 5.1) * 0.08 * sw;
            }
            float4 wp = mul(float4(p, 1), World);
            o.wp = wp.xyz;
            o.wn = normalize(mul(n, (float3x3)World));
            o.wt = normalize(mul(t, (float3x3)World));
            o.uv = i.uv; o.a4 = i.a4; o.lp = i.p;
            o.pos = mul(wp, ViewProj);
            return o;
        }

        float Hash(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }
        float Noise(float2 p)
        {
            float2 i = floor(p), f = frac(p); f = f * f * (3 - 2 * f);
            return lerp(lerp(Hash(i), Hash(i + float2(1, 0)), f.x), lerp(Hash(i + float2(0, 1)), Hash(i + float2(1, 1)), f.x), f.y);
        }
        float3 Srgb(float3 c) { return pow(saturate(c), 1.0 / 2.2); }
        float3 Lin(float3 c) { return pow(c, 2.2); }

        static const float3 KeyCol = float3(1.00, 0.90, 0.78) * 2.1;
        static const float3 FillCol = float3(0.70, 0.80, 1.00) * 0.55;
        static const float3 RimCol = float3(1.00, 0.84, 0.66) * 1.1;

        float3 Ambient(float3 n) { return lerp(float3(0.10, 0.075, 0.065), float3(0.36, 0.33, 0.36), n.y * 0.5 + 0.5); }

        float3x3 Cotangent(float3 N, float3 p, float2 uv)
        {
            float3 dp1 = ddx(p), dp2 = ddy(p); float2 du1 = ddx(uv), du2 = ddy(uv);
            float3 dp2perp = cross(dp2, N), dp1perp = cross(N, dp1);
            float3 T = dp2perp * du1.x + dp1perp * du2.x;
            float3 B = dp2perp * du1.y + dp1perp * du2.y;
            float invmax = rsqrt(max(max(dot(T, T), dot(B, B)), 1e-12));
            return float3x3(T * invmax, B * invmax, N);
        }

        float3 HairColour(float u, float id, float n)
        {
            float3 root = float3(0.115, 0.075, 0.050), mid = float3(0.40, 0.27, 0.17), tip = float3(0.72, 0.60, 0.44);
            float3 c = lerp(root, mid, smoothstep(0.0, 0.34, u));
            c = lerp(c, tip, smoothstep(0.30, 0.95, u));
            c *= 0.78 + 0.44 * id + 0.20 * (n - 0.5);
            return c;
        }

        float4 PSMain(VOut i) : SV_Target
        {
            int mode = (int)P0.x;
            float3 V = normalize(CamPos - i.wp);
            float3 N = normalize(i.wn);
            float3 L = normalize(KeyDir), F = normalize(FillDir), R = normalize(RimDir);
            float alpha = 1.0;
            float3 col;

            if (mode == 0)
            {
                if (i.a4.w > 0.75 && Misc.w > 0.02) discard;      // the lip strip: cut out, the mouth is open
                float3 alb = TexD.Sample(Samp, i.uv).rgb;
                float spec = TexS.Sample(Samp, i.uv).r;
                float2 nm = TexN.Sample(Samp, i.uv).rg * 2 - 1;
                float3x3 TBN = Cotangent(N, i.wp, i.uv);
                float3 Nm = normalize(N + (TBN[0] * nm.x + TBN[1] * nm.y) * 0.55);
                // painted scalp hair (the scan is bald): strand noise that follows the head, darker at the roots
                float hm = i.a4.z; float hair = 0;
                float3 hairAlb = float3(0, 0, 0);
                if (hm > 0.02)
                {
                    float st = Noise(float2(i.lp.x * 7.5 + i.lp.z * 2.0, i.lp.y * 0.9));
                    float st2 = Noise(float2(i.lp.x * 21.0 + i.lp.z * 6.0, i.lp.y * 2.4 + 3.0));
                    hair = smoothstep(0.42, 0.72, hm + (st - 0.5) * 0.35 + (st2 - 0.5) * 0.12);
                    float u = saturate((13.5 - i.lp.y) / 9.0);
                    hairAlb = HairColour(0.04 + u * 0.22, st, st2) * (0.85 + 0.3 * st2);
                    hairAlb = Lin(hairAlb);
                }
                // lips: coral red like the reference
                float lip = saturate(i.a4.y * 1.6) * Misc.y;
                alb = lerp(alb, alb * float3(1.18, 0.62, 0.62) + float3(0.045, 0.0, 0.0), lip * 0.62);
                // clothing: a plain soft-ivory top below the collarbone line (the scan is bare)
                float cl = smoothstep(0.0, 0.8, (-13.2 + 0.010 * i.lp.x * i.lp.x) - i.lp.y);
                float weave = 0.93 + 0.07 * Noise(float2(i.lp.x * 38.0, i.lp.y * 38.0));
                alb = lerp(alb, Lin(float3(0.84, 0.80, 0.72)) * weave, cl);
                float3 base = lerp(alb, hairAlb, hair);
                // inner mouth (the pocket behind the lips): deep red-brown, darker the deeper it is
                float inner = (i.a4.w > 0.25 && i.a4.w < 0.75) ? 1.0 : 0.0;
                base = lerp(base, float3(0.12, 0.028, 0.03), inner * 0.9);
                float ndl = dot(Nm, L);
                float wrap = saturate((ndl + 0.5) / 1.5);
                float skinMask = 1 - hair;
                float3 sss = float3(1.0, 0.42, 0.28) * saturate(1 - abs(ndl) * 1.5) * 0.22 * skinMask;
                float3 lit = KeyCol * wrap + FillCol * saturate(dot(Nm, F) * 0.5 + 0.5) + RimCol * pow(saturate(dot(N, R)), 2.0) * 0.35 + Ambient(Nm);
                col = base * lit + base * sss * KeyCol;
                float3 Hh = normalize(L + V);
                float sp = pow(saturate(dot(Nm, Hh)), 56.0) * (0.10 + 0.55 * spec) * skinMask * saturate(ndl * 3);
                col += KeyCol * sp * 0.55;
                // soft sheen on the hair
                float3 Tt = normalize(float3(0.0, -1.0, 0.0) - N * dot(float3(0, -1, 0), N));
                float kk = sqrt(saturate(1 - pow(dot(Tt, Hh), 2)));
                col += hair * KeyCol * pow(kk, 28.0) * 0.10 * saturate(ndl + 0.3);
                float fr = pow(1 - saturate(dot(Nm, V)), 3.0);
                col += RimCol * fr * 0.10;
            }
            else if (mode == 1)
            {
                float3 ln = normalize(i.lp);
                float ang = acos(clamp(ln.z, -1, 1));
                float irisR = 0.52, pupilR = 0.30 * P3.x;
                float t = ang / irisR;
                float th = atan2(ln.y, ln.x);
                float3 sclera = float3(0.90, 0.86, 0.83);
                sclera = lerp(sclera, float3(0.78, 0.55, 0.50), smoothstep(0.55, 0.95, abs(ln.x)) * 0.5);
                float fiber = 0.5 + 0.5 * sin(th * 34.0 + Noise(float2(th * 5.0, t * 6.0)) * 6.0);
                float3 inner = float3(0.52, 0.42, 0.22), outer = float3(0.30, 0.40, 0.33);
                float3 iris = lerp(inner, outer, smoothstep(0.18, 0.62, t));
                iris *= 0.72 + 0.42 * fiber;
                iris *= lerp(1.0, 0.30, smoothstep(0.80, 1.0, t));
                float3 base = sclera;
                float isIris = 1 - smoothstep(0.97, 1.03, t);
                base = lerp(base, iris, isIris);
                base = lerp(base, float3(0.01, 0.01, 0.012), 1 - smoothstep(pupilR - 0.03, pupilR + 0.03, t));
                float ao = lerp(0.50, 1.0, saturate(ln.y * 0.7 + 0.55));
                float ndl = saturate(dot(N, L) * 0.6 + 0.5);
                col = base * (KeyCol * ndl * 0.55 + FillCol * 0.5 + Ambient(N) * 0.9) * ao;
                float3 Hh = normalize(L + V);
                col += KeyCol * pow(saturate(dot(N, Hh)), 420.0) * 2.4;                    // sharp key reflection on the cornea
                col += FillCol * pow(saturate(dot(N, normalize(F + V))), 90.0) * 0.8;       // soft window reflection
                col += RimCol * pow(1 - saturate(dot(N, V)), 4.0) * 0.12;
            }
            else if (mode == 2)
            {
                float3 alb = Lin(P1.rgb);
                float ndl = dot(N, L); float wrap = saturate((ndl + 0.5) / 1.5);
                float3 lit = KeyCol * wrap + FillCol * 0.5 + Ambient(N);
                col = alb * lit * 0.92 + alb * float3(1.0, 0.42, 0.28) * saturate(1 - abs(ndl) * 1.5) * 0.2 * KeyCol;
                float lash = 1 - smoothstep(0.015, 0.11, i.uv.x);
                col = lerp(col, float3(0.012, 0.008, 0.008), lash * 0.92);
            }
            else if (mode == 3)
            {
                float edge = min(i.uv.x, 1 - i.uv.x);
                alpha = smoothstep(0.0, 0.30, edge) * (1 - smoothstep(0.90, 1.0, i.uv.y));
                float n1 = Noise(float2(i.a4.w * 91.0, i.uv.y * 9.0));
                float3 alb = Lin(HairColour(i.uv.y, i.a4.w, n1));
                if (dot(N, V) < 0) N = -N;
                float3 T = normalize(i.wt);
                float ndl = dot(N, L);
                float diff = saturate(ndl * 0.5 + 0.55);
                float3 Hh = normalize(L + V);
                float tl = dot(T, Hh); float kk = sqrt(saturate(1 - tl * tl));
                float sp1 = pow(kk, 90.0), sp2 = pow(kk, 22.0);
                float shift = (n1 - 0.5) * 0.25;
                float rimk = pow(saturate(dot(N, R)), 1.5);
                float occl = lerp(0.55, 1.0, saturate(i.uv.y * 3.0 + 0.1)) * lerp(0.62, 1.0, saturate(N.y * 0.5 + 0.7));
                col = alb * (KeyCol * diff + FillCol * 0.6 + Ambient(N)) * occl;
                col += KeyCol * (sp1 * 0.16 + sp2 * 0.10 * alb * 3.0) * saturate(ndl + 0.4);
                col += RimCol * rimk * alb * 0.4;
            }
            else if (mode == 4)
            {
                if (dot(N, V) < 0) N = -N;
                float seed = i.uv.x;
                float3 Rv = reflect(-V, N);
                float env = pow(saturate(dot(Rv, normalize(float3(-0.3, 0.8, 0.6)))), 3.0) + 0.6 * pow(saturate(dot(Rv, normalize(float3(0.7, 0.2, 0.7)))), 6.0);
                float sparkle = pow(saturate(sin(Time * 1.7 + seed * 40.0) * 0.5 + 0.5), 14.0) * smoothstep(0.35, 0.9, dot(N, V));
                float3 tint = lerp(float3(0.86, 0.92, 1.0), float3(1.0, 0.95, 0.88), seed);
                col = tint * (0.16 + 0.95 * env) + KeyCol * pow(saturate(dot(N, normalize(L + V))), 70.0) * 1.2 + sparkle * 1.5;
                col = max(col, 0.05);
            }
            else
            {
                float ndl = saturate(dot(N, L) * 0.5 + 0.5);
                float depth = saturate((i.wp.z - 8.0) * 0.15);
                col = float3(0.88, 0.83, 0.74) * (KeyCol * ndl * 0.45 + FillCol * 0.35 + Ambient(N) * 0.8) * lerp(0.35, 1.0, depth);
            }
            // mild filmic shoulder
            col = col / (1.0 + col * 0.15);
            return float4(Srgb(col), alpha);
        }
        """;
}
