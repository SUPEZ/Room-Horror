// Threads of the upgrade tree: three braided strands of light that run from the centre outwards, with sparks around them,
// and the glow under the nodes. One mesh of UpgradeLinks, uv.z of its quads says what to draw. UpgradeCanvas gives the time and the view.
Shader "Room Horror/Upgrade Link"
{
    Properties
    {
        [PerRendererData] _MainTex ("Glow", 2D) = "white" {}
        _Violet ("Violet", Color) = (0.62, 0.27, 1, 1)
        _Lilac ("Lilac", Color) = (0.93, 0.74, 1, 1)
        _Blue ("Blue", Color) = (0.36, 0.42, 1, 1)
    }
    SubShader
    {
        Tags { "Queue" = "Transparent" "IgnoreProjector" = "True" "RenderType" = "Transparent" "PreviewType" = "Plane" }
        Cull Off
        ZWrite Off
        ZTest [unity_GUIZTestMode]
        Blend One OneMinusSrcAlpha

        Pass
        {
            CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 3.5
            #pragma multi_compile_local _ UNITY_UI_CLIP_RECT
            #include "UnityCG.cginc"
            #include "UnityUI.cginc"

            struct Input
            {
                float4 vertex : POSITION;
                float4 color : COLOR;
                float4 uv : TEXCOORD0;
                float4 ends : TEXCOORD1;
            };

            struct Point
            {
                float4 vertex : SV_POSITION;
                half alpha : COLOR;
                float3 uv : TEXCOORD0;
                float2 place : TEXCOORD1;
                nointerpolation float4 ends : TEXCOORD2;
            };

            Texture2D _MainTex;
            SamplerState sampler_point_clamp;
            half3 _Violet, _Lilac, _Blue;
            float4 _ClipRect, _UpgradeView, _UpgradeBlock;

            Point Vert(Input v)
            {
                Point p;
                p.vertex = UnityObjectToClipPos(v.vertex);
                p.place = v.vertex.xy;
                p.uv = v.uv.xyz;
                p.ends = v.ends;
                p.alpha = v.color.a;
                return p;
            }

            float2 Hash(float2 p)
            {
                float3 q = frac(p.xyx * float3(0.1031, 0.1030, 0.0973));
                q += dot(q, q.yzx + 33.33);
                return frac((q.xx + q.yz) * q.zy);
            }

            // Pictures on the screen are made of blocks, the small shift keeps rounding away from their borders.
            float2 BlockAt(float2 p, float size) { return floor(p / size + 0.02); }

            half4 Glow(float2 uv, bool pulsing, float time)
            {
                float strength = pulsing ? 0.62 + 0.38 * sin(time * 3.6) : 0.34;
                strength = floor(strength * 10 + 0.5) / 10;
                half light = _MainTex.SampleLevel(sampler_point_clamp, uv, 0).a * strength;
                return half4(lerp(_Violet, _Lilac, pulsing ? 0.25 : 0) * light, light * 0.5);
            }

            half4 Thread(float2 place, float2 from, float2 to, float kind, float time)
            {
                float size = max(_UpgradeBlock.y, 0.01);
                float2 block = BlockAt(place, size);
                float2 at = (block + 0.5) * size - from;
                float length = distance(from, to);
                float2 along = (to - from) / length, across = float2(-along.y, along.x);
                float t = dot(at, along), d = dot(at, across);
                if (t < 0 || t > length) return 0;

                bool learnt = kind > 1.5, open = kind > 0.5;
                float seed = Hash(floor(to + 500)).x * 40;
                float speed = learnt ? 34 : open ? 11 : 1.5; // units a second
                float run = time * speed + seed;
                float width = saturate(min(t, length - t) / 20) * (learnt ? 6.5 : 3.5) + 0.5;

                // A bright head runs outwards and leaves a fading tail.
                float tail = pow(1 - frac((run * 1.4 - t) / 52), 3);
                half3 light = 0;
                half cover = 0;
                [unroll] for (int i = 0; i < 3; i++)
                {
                    float angle = (t - run) * 0.17 + i * 2.0944;
                    float front = cos(angle) * 0.5 + 0.5;
                    if (abs(d - sin(angle) * width) > size * (learnt ? 1.35 : 0.85)) continue;
                    half3 tint = i == 0 ? _Violet : i == 1 ? _Blue : lerp(_Violet, _Lilac, 0.6);
                    light = max(light, lerp(tint, _Lilac, tail * front) * (0.4 + 0.6 * front));
                    cover = 1;
                }

                float shimmer = 0.75 + 0.25 * sin(time * 2.6 + seed + t * 0.09);
                float power = learnt ? 1.35 + 0.9 * tail : open ? 0.42 * shimmer : 0.1;
                half3 color = light * power;
                if (open)
                {
                    float halo = exp(-d * d / (learnt ? 110 : 18));
                    halo = floor(halo * 5 + 0.5) / 5;
                    color += lerp(_Violet, _Blue, 0.25) * halo * (learnt ? 0.42 + 0.45 * tail : 0.07 * shimmer);

                    // Sparks fly a little faster than the strands, each is one block.
                    float flight = run * 1.25, cell = floor((t - flight) / 13);
                    float2 random = Hash(float2(cell, seed * 7));
                    float ahead = (cell + 0.15 + 0.7 * random.x) * 13 + flight;
                    float2 spark = from + along * ahead + across * (random.y - 0.5) * (learnt ? 34 : 24);
                    bool lit = random.y * 7 % 1 < (learnt ? 0.8 : 0.3) && ahead > 0 && ahead < length && all(BlockAt(spark, size) == block);
                    if (lit) color += _Lilac * (learnt ? 1 : 0.5) * (0.6 + 0.4 * sin(time * 9 + random.x * 60));
                }
                return half4(color, cover * (open ? 0.75 : 0.5));
            }

            half4 Frag(Point p) : SV_Target
            {
                float kind = p.uv.z, time = _UpgradeView.w;
                half4 color = kind > 2.5 ? Glow(p.uv.xy, kind > 3.5, time) : Thread(p.uv.xy, p.ends.xy, p.ends.zw, kind, time);
                color *= p.alpha;
                #ifdef UNITY_UI_CLIP_RECT
                    color *= UnityGet2DClipping(p.place, _ClipRect);
                #endif
                return color;
            }
            ENDCG
        }
    }
}
