// UI/Default with hard edges of the drawn pixels at any magnification: an edge is softened only across one screen pixel.
// The pixel font and the frames stay readable when the player picks a size between whole numbers.
Shader "Room Horror/UI Pixels"
{
    Properties
    {
        [PerRendererData] _MainTex ("Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1, 1, 1, 1)
        [Toggle] _AlphaOnly ("The texture is an atlas of a font", Float) = 0
        _StencilComp ("Stencil Comparison", Float) = 8
        _Stencil ("Stencil ID", Float) = 0
        _StencilOp ("Stencil Operation", Float) = 0
        _StencilWriteMask ("Stencil Write Mask", Float) = 255
        _StencilReadMask ("Stencil Read Mask", Float) = 255
        _ColorMask ("Color Mask", Float) = 15
        _ClipRect ("Clip Rect", Vector) = (-32767, -32767, 32767, 32767)
    }
    SubShader
    {
        Tags { "Queue" = "Transparent" "IgnoreProjector" = "True" "RenderType" = "Transparent" "PreviewType" = "Plane" "CanUseSpriteAtlas" = "True" }
        Stencil
        {
            Ref [_Stencil]
            Comp [_StencilComp]
            Pass [_StencilOp]
            ReadMask [_StencilReadMask]
            WriteMask [_StencilWriteMask]
        }
        Cull Off
        ZWrite Off
        ZTest [unity_GUIZTestMode]
        Blend One OneMinusSrcAlpha
        ColorMask [_ColorMask]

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
                float2 uv : TEXCOORD0;
            };

            struct Point
            {
                float4 vertex : SV_POSITION;
                float4 color : COLOR;
                float2 uv : TEXCOORD0;
                float2 place : TEXCOORD1;
            };

            Texture2D _MainTex;
            SamplerState sampler_linear_clamp;
            float4 _MainTex_TexelSize, _ClipRect;
            half4 _Color, _TextureSampleAdd;
            float _AlphaOnly;
            int _UIVertexColorAlwaysGammaSpace;

            Point Vert(Input v)
            {
                Point p;
                p.vertex = UnityObjectToClipPos(v.vertex);
                p.place = v.vertex.xy;
                p.uv = v.uv;
                if (_UIVertexColorAlwaysGammaSpace && !IsGammaSpace()) v.color.rgb = UIGammaToLinear(v.color.rgb);
                p.color = v.color * _Color;
                return p;
            }

            half4 Frag(Point p) : SV_Target
            {
                float2 texel = p.uv * _MainTex_TexelSize.zw;
                float2 edge = floor(texel + 0.5);
                texel = edge + clamp((texel - edge) / max(fwidth(texel), 0.0001), -0.5, 0.5);
                half4 picture = _MainTex.SampleLevel(sampler_linear_clamp, texel * _MainTex_TexelSize.xy, 0) + _TextureSampleAdd;
                if (_AlphaOnly > 0.5) picture.rgb = 1;

                half4 color = p.color * picture;
                #ifdef UNITY_UI_CLIP_RECT
                    color.a *= UnityGet2DClipping(p.place, _ClipRect);
                #endif
                color.rgb *= color.a;
                return color;
            }
            ENDCG
        }
    }
}
