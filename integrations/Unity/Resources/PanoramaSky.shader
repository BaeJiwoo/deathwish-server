Shader "DeathWish/PanoramaSky"
{
    // Equirectangular sky image as a skybox: straight up at the top row, azimuth measured from +X toward +Z.
    // _UOffset turns the image so its sun sits on the prototype shader's key light.
    Properties
    {
        [NoScaleOffset] _MainTex ("Equirectangular sky", 2D) = "grey" {}
        _Exposure ("Exposure", Range(0, 3)) = 1
        _Saturation ("Saturation", Range(0, 2)) = 1
        _UOffset ("Horizontal offset (turns)", Float) = 0
    }
    SubShader
    {
        Tags { "Queue" = "Background" "RenderType" = "Background" "PreviewType" = "Skybox" }
        Cull Off
        ZWrite Off
        Pass
        {
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            half _Exposure;
            half _Saturation;
            float _UOffset;

            struct Varyings
            {
                float4 position : SV_POSITION;
                float3 direction : TEXCOORD0;
            };

            Varyings vert(appdata_base input)
            {
                Varyings output;
                output.position = UnityObjectToClipPos(input.vertex);
                output.direction = input.vertex.xyz;
                return output;
            }

            fixed4 frag(Varyings input) : SV_Target
            {
                float3 view = normalize(input.direction);
                float u = frac(atan2(view.z, view.x) / (2.0 * UNITY_PI) + _UOffset);
                float v = 0.5 + asin(clamp(view.y, -1.0, 1.0)) / UNITY_PI;
                // Level 0 only: derivatives jump across the u seam and would select a blurry mip there.
                half3 color = tex2Dlod(_MainTex, float4(u, v, 0, 0)).rgb * _Exposure;
                half luminance = dot(color, half3(0.2126, 0.7152, 0.0722));
                return fixed4(lerp(luminance.xxx, color, _Saturation), 1);
            }
            ENDCG
        }
    }
    Fallback Off
}
