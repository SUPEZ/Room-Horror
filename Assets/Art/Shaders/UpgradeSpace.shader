// The space under the upgrade tree: a slow nebula in a few dithered shades and pixel stars of two depths.
// It moves slower than the tree. uv is in units from the centre of the canvas, UpgradeCanvas gives the time and the view.
Shader "Room Horror/Upgrade Space"
{
    Properties
    {
        [PerRendererData] _MainTex ("Not used", 2D) = "white" {}
        _Dark ("Dark", Color) = (0.03, 0.02, 0.07, 1)
        _Violet ("Violet", Color) = (0.27, 0.12, 0.47, 1)
        _Blue ("Blue", Color) = (0.1, 0.14, 0.42, 1)
        _Star ("Stars", Color) = (0.86, 0.8, 1, 1)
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

            struct Point
            {
                float4 vertex : SV_POSITION;
                float2 uv : TEXCOORD0;
                float2 place : TEXCOORD1;
            };

            half3 _Dark, _Violet, _Blue, _Star;
            float4 _ClipRect, _UpgradeView, _UpgradeBlock;

            Point Vert(appdata_img v)
            {
                Point p;
                p.vertex = UnityObjectToClipPos(v.vertex);
                p.place = v.vertex.xy;
                p.uv = v.texcoord;
                return p;
            }

            float2 Hash(float2 p)
            {
                float3 q = frac(p.xyx * float3(0.1031, 0.1030, 0.0973));
                q += dot(q, q.yzx + 33.33);
                return frac((q.xx + q.yz) * q.zy);
            }

            float Noise(float2 p)
            {
                float2 cell = floor(p), f = p - cell;
                f = f * f * (3 - 2 * f);
                return lerp(lerp(Hash(cell).x, Hash(cell + float2(1, 0)).x, f.x), lerp(Hash(cell + float2(0, 1)).x, Hash(cell + 1).x, f.x), f.y);
            }

            float Cloud(float2 p)
            {
                return Noise(p) * 0.55 + Noise(p * 2.1 + 7.3) * 0.29 + Noise(p * 4.3 + 3.1) * 0.16;
            }

            // Pictures on the screen are made of blocks, the small shift keeps rounding away from their borders.
            float2 BlockAt(float2 p, float size) { return floor(p / size + 0.02); }

            /// One star in some of the cells: a block, the brightest ones have four rays.
            float Stars(float2 block, float size, float cellSize, float share, float depth, float zoom, float time)
            {
                float2 shift = _UpgradeView.xy * depth;
                float2 cell = floor(((block + 0.5) * size - shift) / zoom / cellSize);
                float2 random = Hash(cell + depth * 91), place = Hash(cell + 40.7);
                if (random.x > share) return 0;
                float2 away = abs(BlockAt((cell + 0.1 + 0.8 * place) * cellSize * zoom + shift, size) - block);
                float light = 0.45 + 0.55 * random.y, twinkle = 0.75 + 0.25 * sin(time * (0.6 + random.y * 1.6) + random.x * 90);
                if (away.x + away.y < 0.5) return light * twinkle;
                return random.y > 0.82 && away.x + away.y < 1.5 ? 0.35 * twinkle : 0;
            }

            half4 Frag(Point p) : SV_Target
            {
                static const float Bayer[16] = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };
                float size = max(_UpgradeBlock.x, 0.01), time = _UpgradeView.w;
                float zoom = pow(max(_UpgradeView.z, 0.1), 0.3);
                float2 block = BlockAt(p.uv, size), at = (block + 0.5) * size;
                uint2 corner = (uint2)(block + 4096) & 3;
                float dither = (Bayer[corner.y * 4 + corner.x] + 0.5) / 16;

                float2 q = (at - _UpgradeView.xy * 0.12) / zoom * 0.0062 + float2(time * 0.006, 9);
                float2 bend = float2(Noise(q * 1.3 + time * 0.011), Noise(q * 1.3 + 5.2 - time * 0.009));
                float cloud = Cloud(q + bend * 1.7), other = Cloud(q * 0.8 + bend + 21.7);
                // Few shades, dots between them: the way old pictures did it.
                cloud = floor(saturate((cloud - 0.34) * 2.4) * 7 + dither) / 7;
                other = floor(saturate((other - 0.42) * 2.6) * 6 + dither) / 6;
                half3 color = _Dark + _Violet * cloud * cloud * 0.55 + _Blue * other * 0.3;

                float stars = Stars(block, size, 23, 0.4, 0.2, zoom, time) * 0.45 + Stars(block, size, 58, 0.55, 0.42, zoom, time);
                color += _Star * stars;

                half4 result = half4(color, 1);
                #ifdef UNITY_UI_CLIP_RECT
                    result *= UnityGet2DClipping(p.place, _ClipRect);
                #endif
                return result;
            }
            ENDCG
        }
    }
}
