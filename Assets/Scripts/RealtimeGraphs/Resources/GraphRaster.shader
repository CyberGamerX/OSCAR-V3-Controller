Shader "Hidden/RealtimeGraphs/Raster"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            // Draw directly into a color-only render texture. Geometry is already clipped
            // on the CPU. With blending disabled, a background rectangle overwrites old pixels.
            Cull Off
            ZWrite Off
            ZTest Always
            Blend Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            // GraphRaster supplies a pixel-space orthographic projection for this target.
            float4x4 _GraphProjection;

            struct Attributes
            {
                float3 positionOS : POSITION;
                float4 color : COLOR;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float4 color : COLOR;
            };

            // The input positions are texture pixel coordinates, not world-space positions.
            Varyings Vert(Attributes v)
            {
                Varyings o;
                o.positionCS = mul(_GraphProjection, float4(v.positionOS, 1));
                o.color = v.color;
                return o;
            }

            // No lighting, texture lookup or additional processing is needed.
            half4 Frag(Varyings i) : SV_Target
            {
                return i.color;
            }
            ENDHLSL
        }
    }
}
