Shader "DeathWish/SyncTestWorld"
{
    // Unlit diagonal caution stripes for the optional "caution" mesh in a map file (PhysicsLab edges).
    // Map surfaces use lit Standard materials with the prototype textures instead.
    Properties
    {
        _Caution ("Caution paint", Float) = 1
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" }
        Pass
        {
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            float _Caution;

            struct Varyings
            {
                float4 position : SV_POSITION;
                float3 worldPosition : TEXCOORD0;
            };

            Varyings vert(appdata_base input)
            {
                Varyings output;
                output.position = UnityObjectToClipPos(input.vertex);
                output.worldPosition = mul(unity_ObjectToWorld, input.vertex).xyz;
                return output;
            }

            fixed4 frag(Varyings input) : SV_Target
            {
                float phase = dot(input.worldPosition, float3(1.4, 1.4, 1.4));
                float wave = -sin(6.2831853 * phase);
                float aa = max(0.001, 6.2831853 * fwidth(phase));
                float stripe = smoothstep(-aa, aa, wave);
                float3 paint = lerp(float3(0.018, 0.024, 0.03), float3(1.0, 0.74, 0.025), stripe);
                return float4(paint, 1);
            }
            ENDCG
        }
    }
}
