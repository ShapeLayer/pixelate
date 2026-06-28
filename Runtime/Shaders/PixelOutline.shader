Shader "Hidden/PixelOutline"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _Threshold ("Threshold", Float) = 0.12
        _SoftStrength ("Soft Strength", Float) = 0.55
        _TexelSizeCustom ("Texel Size Custom", Vector) = (0.003125, 0.005555, 320, 180)
    }

    SubShader
    {
        Tags
        {
            "Queue"="Overlay"
            "IgnoreProjector"="True"
            "RenderType"="Transparent"
        }

        Cull Off
        Lighting Off
        ZWrite Off
        ZTest Always
        Blend One Zero

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            // Compile three static variants. The C# side sets exactly one keyword.
            // _OUTLINE_NONE is the no-op default; _OUTLINE_STRONG and _OUTLINE_SOFT
            // are the two outline styles. Static branching eliminates dead texture
            // samples at the driver level for variants that don't need them.
            #pragma shader_feature_local _OUTLINE_NONE _OUTLINE_STRONG _OUTLINE_SOFT

            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float _Threshold;
            float _SoftStrength;
            float4 _TexelSizeCustom;

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
                fixed4 color : COLOR;
            };

            struct v2f
            {
                float4 vertex : SV_POSITION;
                float2 uv : TEXCOORD0;
                fixed4 color : COLOR;
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.vertex = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.color = v.color;
                return o;
            }

            float Luma(float3 c)
            {
                return dot(c, float3(0.299, 0.587, 0.114));
            }

            fixed4 frag(v2f i) : SV_Target
            {
                fixed4 center = tex2D(_MainTex, i.uv);

#if defined(_OUTLINE_NONE)
                return center;
#else
                float2 texel = _TexelSizeCustom.xy;

                fixed4 left  = tex2D(_MainTex, i.uv + float2(-texel.x, 0));
                fixed4 right = tex2D(_MainTex, i.uv + float2( texel.x, 0));
                fixed4 up    = tex2D(_MainTex, i.uv + float2(0,  texel.y));
                fixed4 down  = tex2D(_MainTex, i.uv + float2(0, -texel.y));

                float c = Luma(center.rgb);
                float l = Luma(left.rgb);
                float r = Luma(right.rgb);
                float u = Luma(up.rgb);
                float d = Luma(down.rgb);

                float diff = 0;
                diff = max(diff, abs(c - l));
                diff = max(diff, abs(c - r));
                diff = max(diff, abs(c - u));
                diff = max(diff, abs(c - d));

                if (diff < _Threshold)
                    return center;

#if defined(_OUTLINE_STRONG)
                return fixed4(0, 0, 0, center.a);
#else // _OUTLINE_SOFT
                float3 darkened = center.rgb * (1.0 - _SoftStrength);
                return fixed4(darkened, center.a);
#endif

#endif // _OUTLINE_NONE
            }
            ENDCG
        }
    }
}
