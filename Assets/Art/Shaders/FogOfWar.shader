// Dark clouds over the covered part of the level. The shader finds the floor point of every pixel from the depth and reads there
// how open the cell is, so walls and units are covered together with the floor they stand on.
Shader "Room Horror/Fog of War"
{
    Properties
    {
        [NoScaleOffset] _OpenMap ("Open cells", 2D) = "black" {}
        _Deep ("Inside the cloud", Color) = (0.030, 0.024, 0.055, 1)
        _Puff ("Light puffs", Color) = (0.085, 0.065, 0.145, 1)
        _Rim ("Edge", Color) = (0.17, 0.13, 0.27, 1)
        _Drift ("Drift, metres per second", Float) = 0.35
        _Grain ("Art pixels per metre", Float) = 16
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent+500" "RenderType" = "Transparent" "IgnoreProjector" = "True" }
        Pass
        {
            Name "Fog"
            Blend SrcAlpha OneMinusSrcAlpha
            ZTest Always
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            TEXTURE2D(_OpenMap);
            SAMPLER(sampler_OpenMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _OpenArea; // corner x, z; 1 / size x, z
                half4 _Deep, _Puff, _Rim;
                float _Drift, _Grain;
            CBUFFER_END

            float4 Vert(uint id : SV_VertexID) : SV_POSITION
            {
                return GetFullScreenTriangleVertexPosition(id);
            }

            float Hash(float2 p)
            {
                p = frac(p * float2(123.34, 345.45));
                p += dot(p, p + 34.345);
                return frac(p.x * p.y);
            }

            float Noise(float2 p)
            {
                float2 cell = floor(p), f = frac(p);
                f = f * f * (3 - 2 * f);
                return lerp(lerp(Hash(cell), Hash(cell + float2(1, 0)), f.x), lerp(Hash(cell + float2(0, 1)), Hash(cell + float2(1, 1)), f.x), f.y);
            }

            half4 Frag(float4 position : SV_POSITION) : SV_Target
            {
                float2 uv = position.xy / _ScaledScreenParams.xy;
                float depth = SampleSceneDepth(uv);
                #if !UNITY_REVERSED_Z
                    depth = lerp(UNITY_NEAR_CLIP_VALUE, 1, depth);
                #endif
                float3 world = ComputeWorldSpacePosition(uv, depth, UNITY_MATRIX_I_VP);
                #if UNITY_REVERSED_Z
                    bool nothing = depth <= 0;
                #else
                    bool nothing = depth >= 1;
                #endif
                // The floor level behind this pixel. Behind the world there is no depth, the cloud lies there.
                float3 view = -UNITY_MATRIX_V[2].xyz;
                float3 ground = world - view * (world.y / view.y);
                if (nothing) world = ground;

                // The cloud is drawn in the same big pixels as the floor.
                float2 place = (floor(world.xz * _Grain) + 0.5) / _Grain;
                float open = SAMPLE_TEXTURE2D_LOD(_OpenMap, sampler_OpenMap, (place - _OpenArea.xy) * _OpenArea.zw, 0).r;

                // The puffs lie on the ground whatever stands there, otherwise hidden walls would show through them.
                float2 drift = float2(1, 0.6) * (_Time.y * _Drift);
                float2 flat = (floor(ground.xz * _Grain) + 0.5) / _Grain;
                float puffs = Noise(flat * 0.55 + drift * 0.35) * 0.6 + Noise(flat * 1.5 - drift * 0.8) * 0.4;

                // 0.5 is the wall between an open and a covered cell. It stays visible: even the lightest puff begins right behind it.
                float cover = saturate((0.35 - open + (puffs - 0.5) * 0.30) / 0.26);
                cover = ceil(cover * 5) / 5;
                clip(cover - 0.01);

                half3 colour = lerp(_Deep.rgb, _Puff.rgb, floor(smoothstep(0.45, 0.8, puffs) * 4) / 4);
                colour = lerp(_Rim.rgb, colour, smoothstep(0.35, 1, cover));
                return half4(colour, cover);
            }
            ENDHLSL
        }
    }
}
