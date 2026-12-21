// One picture, placed like the shapes (see DrawShapes.hlsl). Its place comes from material
// properties, so it works the same with and without structured buffers.
Shader "Vis/DrawTexture"
{
    Properties
    {
        _MainTex ("Picture", 2D) = "white" {}
    }
    SubShader
    {
        Tags
        {
            "Queue"="Transparent"
        }
        ZWrite Off
        ZTest Always
        Cull Off
        Blend SrcAlpha OneMinusSrcAlpha

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "DrawCommon.hlsl"

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float4 posClip : SV_POSITION;
                float2 uv : TEXCOORD0;
                float2 worldPos : TEXCOORD1;
            };

            sampler2D _MainTex;
            float2 LayerOffset;
            float LayerScale;
            float4 CentreSize;
            float4 UvMinSize;
            float4 MaskMinMax;
            float4 Tint;

            v2f vert(appdata v)
            {
                v2f o;
                float2 worldPos = (CentreSize.xy + v.vertex.xy * CentreSize.zw) * LayerScale + LayerOffset;
                o.posClip = WorldToClipPos(float3(worldPos, 0));
                o.uv = UvMinSize.xy + v.uv * UvMinSize.zw;
                o.worldPos = worldPos;
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
                float2 maskMin = MaskMinMax.xy * LayerScale + LayerOffset;
                float2 maskMax = MaskMinMax.zw * LayerScale + LayerOffset;
                if (any(i.worldPos < maskMin) || any(i.worldPos > maskMax)) return 0;
                return float4(tex2D(_MainTex, i.uv).rgb, 1) * Tint;
            }
            ENDCG
        }
    }
}
