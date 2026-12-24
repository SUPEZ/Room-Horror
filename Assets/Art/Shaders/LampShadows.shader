// Shadows from the lamps of URP, see LampShadows.cs. Every pixel of the picture is lit by a point of the floor: a floor pixel by itself,
// a wall by the floor in front of it, a sprite by the floor under its feet.
Shader "Room Horror/Lamp Shadows"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        ZTest Always
        ZWrite Off
        Cull Off

        HLSLINCLUDE
        #pragma target 4.5
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

        #define TEXELS 16.0 // in a metre, the art of the floor has the same

        float4 _MapCorner, _MapSize, _BehindFeet;
        ENDHLSL

        Pass
        {
            Name "Silhouette"

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            float4 Frag(Varyings input) : SV_Target
            {
                return SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_PointClamp, input.texcoord, 0).a;
            }
            ENDHLSL
        }

        Pass
        {
            Name "Floor"
            Blend One One

            HLSLPROGRAM
            #pragma vertex VertLamp
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RealtimeLights.hlsl"

            struct Lamp
            {
                float3 place;
                float reach;
                float4 colour, falloff, aim;
                uint firstWall, endWall, firstCast, endCast;
            };

            struct Wall
            {
                float2 left, right, normal;
                float distance, unused;
            };

            struct Cast
            {
                float2 away; // from the lamp
                float toLamp, far, wide, side, darkness;
                uint thing;
            };

            struct Thing
            {
                float2 spot;
                float width, tall, thick, middle, slice, unused; // width is negative for a mirrored one, tall is for every metre to the lamp
            };

            StructuredBuffer<Lamp> _Lamps;
            StructuredBuffer<Wall> _Walls;
            StructuredBuffer<Cast> _Casts;
            StructuredBuffer<Thing> _Things;
            TEXTURE2D_ARRAY(_Silhouettes);

            struct LampVaryings
            {
                float4 position : SV_POSITION;
                nointerpolation uint lamp : TEXCOORD0;
            };

            LampVaryings VertLamp(uint vertex : SV_VertexID, uint lamp : SV_InstanceID)
            {
                float2 place = _Lamps[lamp].place.xz + (GetQuadVertexPosition(vertex).xy * 2 - 1) * _Lamps[lamp].reach;
                LampVaryings output;
                output.position = float4((place * TEXELS - _MapCorner.xy) / _MapSize.xy * 2 - 1, UNITY_NEAR_CLIP_VALUE, 1);
                #if UNITY_UV_STARTS_AT_TOP
                    output.position.y = -output.position.y;
                #endif
                output.lamp = lamp;
                return output;
            }

            /// The silhouette turned to the lamp, as thick as a body, and an oval at the feet.
            float ShadeOf(Thing thing, float2 place, float toLamp)
            {
                float shade = 0, tall = thing.tall * toLamp;
                for (int i = -2; i <= 2; i++)
                {
                    float behind = place.y - thing.thick * i * 0.5, up = behind / tall;
                    float x = (place.x * toLamp / max(toLamp + behind, 0.1) - thing.middle) / thing.width + 0.5, blur = saturate(up) * 0.03;
                    // Legs are thinner than the body, or the steps could not be seen.
                    if (x <= 0 || x >= 1 || up <= 0 || up >= 1 || abs(i) * 0.5 > smoothstep(0.05, 0.3, up)) continue;
                    float shape = SAMPLE_TEXTURE2D_ARRAY_LOD(_Silhouettes, sampler_LinearClamp, float2(x, up), thing.slice, 0).r * 2
                        + SAMPLE_TEXTURE2D_ARRAY_LOD(_Silhouettes, sampler_LinearClamp, float2(x + blur, up), thing.slice, 0).r
                        + SAMPLE_TEXTURE2D_ARRAY_LOD(_Silhouettes, sampler_LinearClamp, float2(x - blur, up), thing.slice, 0).r;
                    shade = max(shade, shape * 0.25);
                }
                shade *= pow(1 - saturate((place.y - thing.thick) / tall), 0.6);
                float2 oval = float2(place.x - thing.middle, place.y) / float2(abs(thing.width) * 0.35, max(thing.thick, 0.12));
                return max(shade, 1 - smoothstep(0.75, 1.05, length(oval)));
            }

            void Frag(LampVaryings input, out float3 plain : SV_Target0, out float3 shadowed : SV_Target1)
            {
                Lamp lamp = _Lamps[input.lamp];
                float2 ray = (input.position.xy + _MapCorner.xy) / TEXELS - lamp.place.xz;

                // What URP gives to a floor.
                float3 toLamp = float3(-ray.x, lamp.place.y, -ray.y);
                float square = dot(toLamp, toLamp);
                toLamp *= rsqrt(square);
                float light = DistanceAttenuation(square, lamp.falloff.xy) * AngleAttenuation(lamp.aim.xyz, toLamp, lamp.falloff.zw) * toLamp.y;
                clip(light - 0.000001);

                float shade = 0;
                for (uint i = lamp.firstWall; i < lamp.endWall && shade < 1; i++)
                {
                    Wall wall = _Walls[i];
                    if (dot(ray, wall.normal) > wall.distance) shade = max(shade, saturate(min(dot(ray, wall.left), dot(ray, wall.right)) * TEXELS + 0.5));
                }

                if (shade < 1) for (uint j = lamp.firstCast; j < lamp.endCast; j++)
                {
                    Cast cast = _Casts[j];
                    float2 fromFeet = ray - cast.away * cast.toLamp;
                    float2 place = float2(dot(fromFeet, float2(-cast.away.y, cast.away.x)) * cast.side, dot(fromFeet, cast.away));
                    if (place.y < -0.22 || place.y > cast.far || abs(place.x) > cast.wide * max(1 + (place.y + 0.2) / cast.toLamp, 1)) continue;
                    // The floor point that lights the thing stays free, the thing itself hides it.
                    shade = max(shade, ShadeOf(_Things[cast.thing], place, cast.toLamp) * cast.darkness * smoothstep(0.16, 0.22, length(fromFeet - _BehindFeet.xy)));
                }

                plain = lamp.colour.rgb * light;
                shadowed = lamp.colour.rgb * (light * (1 - shade));
            }
            ENDHLSL
        }

        Pass
        {
            Name "Picture"
            Blend DstColor Zero, Zero One

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareNormalsTexture.hlsl"

            struct Picture
            {
                float4 rect; // in the space of the camera: min x, y, max x, y
                float2 spot; // the floor point that lights it
                float depth, front; // in the space of the camera; metres to the point in front
            };

            TEXTURE2D(_PlainMap);
            TEXTURE2D(_ShadowedMap);
            StructuredBuffer<Picture> _Pictures;
            uint _PictureCount;
            float _Depth;
            float4 _ClosedDoors[4]; // the floor outside of them: min x, z, max x, z
            float4 _Above, _Sides, _Below, _ViewLight, _ViewLightFrom, _SpriteLight, _SpriteLightFrom;

            void LightAt(float2 place, out float3 plain, out float3 shadowed)
            {
                int2 texel = int2(floor(place * TEXELS) - _MapCorner.xy);
                plain = LOAD_TEXTURE2D(_PlainMap, texel).rgb;
                shadowed = LOAD_TEXTURE2D(_ShadowedMap, texel).rgb;
            }

            /// A sprite is lit as a whole: from one texel it would jump from light to darkness at the edge of a shadow.
            void LightAround(float2 place, out float3 plain, out float3 shadowed)
            {
                plain = shadowed = 0;
                for (uint i = 0; i < 4; i++)
                {
                    float2 uv = (place * TEXELS - _MapCorner.xy + float2(i & 1, i >> 1) * 2 - 1) / _MapSize.xy;
                    plain += SAMPLE_TEXTURE2D_LOD(_PlainMap, sampler_LinearClamp, uv, 0).rgb * 0.25;
                    shadowed += SAMPLE_TEXTURE2D_LOD(_ShadowedMap, sampler_LinearClamp, uv, 0).rgb * 0.25;
                }
            }

            float4 Frag(Varyings input) : SV_Target
            {
                float2 uv = input.texcoord;
                float depth = SampleSceneDepth(uv);
                #if UNITY_REVERSED_Z
                    if (depth <= 0) return 1;
                #else
                    if (depth >= 1) return 1;
                    depth = lerp(UNITY_NEAR_CLIP_VALUE, 1, depth);
                #endif
                float3 world = ComputeWorldSpacePosition(uv, depth, UNITY_MATRIX_I_VP);
                float3 normal = SampleSceneNormals(uv);
                float3 view = mul(UNITY_MATRIX_V, float4(world, 1)).xyz;

                float2 place = world.xz, front = place;
                bool isSprite = false, isFloor = world.y < 0.04;
                if (!isFloor)
                {
                    for (uint i = 0; i < _PictureCount; i++)
                    {
                        Picture picture = _Pictures[i];
                        if (abs(view.z - picture.depth) > 0.12 || any(view.xy < picture.rect.xy) || any(view.xy > picture.rect.zw)) continue;
                        isSprite = true;
                        place = picture.spot;
                        front = place + normalize(UNITY_MATRIX_V[2].xz) * picture.front;
                        break;
                    }
                    if (!isSprite)
                    {
                        // The floor right at a wall lies in the shadow of the wall line, a step into the room is lit.
                        place += normal.xz / max(length(normal.xz), 0.2) * 0.3;
                        // The faces of a closed doorway look out of the level: light from inside has never come to them, so it cannot be taken away.
                        for (uint door = 0; door < 4; door++)
                            if (all(place > _ClosedDoors[door].xy) && all(place < _ClosedDoors[door].zw)) return 1;
                    }
                }

                float3 dark = lerp(_Sides.rgb, normal.y > 0 ? _Above.rgb : _Below.rgb, abs(normal.y)) + _ViewLight.rgb * saturate(dot(normal, _ViewLightFrom.xyz));
                if (isSprite) dark += _SpriteLight.rgb * saturate(dot(normal, _SpriteLightFrom.xyz));

                float3 plain, shadowed;
                if (isSprite) LightAround(place, plain, shadowed);
                else LightAt(place, plain, shadowed);
                if (isSprite)
                {
                    // A wide thing also gets the light that lies in front of it. The two maps are compared at the same place: one of the two
                    // places can be in the shadow of the thing itself.
                    float3 frontPlain, frontShadowed;
                    LightAround(front, frontPlain, frontShadowed);
                    float3 free = max(shadowed / max(plain, 0.0001), frontShadowed / max(frontPlain, 0.0001));
                    plain = max(plain, frontPlain);
                    shadowed = plain * saturate(free);
                }
                else if (!isFloor)
                {
                    // Things are lower than walls: their shadow has soft sides on a wall and goes out upwards, where the wall takes the best light
                    // from beside it. The shadow of another wall is wider than that.
                    float2 along = normalize(float2(-normal.z, normal.x) + 0.0001);
                    float3 got = 0, could = 0.0001, best = 0;
                    for (int j = -7; j <= 7; j++)
                    {
                        float3 all, light;
                        LightAt(place + along * j * 0.16, all, light);
                        got += light * (8 - abs(j));
                        could += all * (8 - abs(j));
                        best = max(best, light / max(all, 0.0001));
                    }
                    shadowed = plain * saturate(lerp(got / could, best, smoothstep(0.1, 1.3, world.y)));
                }

                // True shadows are pale here: there is always a second lamp near. They are made deeper, but never darker than a place without lamps.
                // Deeper by brightness only: channel by channel the shadow of a green lamp would turn purple.
                float3 grey = float3(0.3, 0.5, 0.2), shade = (dark * 0.2 + shadowed) / (dark * 0.2 + plain);
                shade = max(shade * pow(saturate(dot(dark * 0.2 + shadowed, grey) / dot(dark * 0.2 + plain, grey)), _Depth - 1), dark / (dark + plain));
                return float4(shade, 1);
            }
            ENDHLSL
        }
    }
}
