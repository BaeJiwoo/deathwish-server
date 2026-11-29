Shader "DeathWish/BarrierField"
{
    Properties
    {
        _PanelSize ("Panel size (meters)", Vector) = (3, 2, 0, 0)
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "DisableBatching"="True" }
        Pass
        {
            Cull Back
            ZWrite Off
            ZTest LEqual
            Blend SrcAlpha OneMinusSrcAlpha

            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            float4 _PanelSize;

            struct Vertex
            {
                float4 position : POSITION;
                float3 normal : NORMAL;
                float2 uv : TEXCOORD0;
            };
            struct Varyings
            {
                float4 position : SV_POSITION;
                float2 uv : TEXCOORD0;
                float panel : TEXCOORD1;
            };

            Varyings vert(Vertex input)
            {
                Varyings output;
                output.position = UnityObjectToClipPos(input.position);
                output.uv = input.uv;
                output.panel = abs(input.normal.z);
                return output;
            }

            // Distance from a local point to the nearest edge of a hexagonal cell, in cell radii.
            float CellEdge(float2 p)
            {
                const float2 lattice = float2(1.732051, 3.0);
                float2 a = (frac(p / lattice + 0.5) - 0.5) * lattice;
                float2 b = (frac((p - lattice * 0.5) / lattice + 0.5) - 0.5) * lattice;
                float2 cell = abs(dot(a, a) < dot(b, b) ? a : b);
                return 0.8660254 - max(cell.x, dot(cell, float2(0.5, 0.8660254)));
            }

            float4 frag(Varyings input) : SV_Target
            {
                float2 meters = input.uv * _PanelSize.xy;
                float2 edge = min(meters, _PanelSize.xy - meters);
                float border = min(edge.x, edge.y);
                float pixel = max(fwidth(border), 0.0001);
                float rim = 1.0 - smoothstep(0.012, 0.026 + pixel, border);
                float halo = exp2(-border * 22.0);
                float bracket = 1.0 - smoothstep(0.006, 0.014 + pixel, abs(border - 0.055));
                bracket *= 1.0 - smoothstep(0.18, 0.23, max(edge.x, edge.y));

                const float cellRadiusMeters = 0.12;
                float gridDistance = CellEdge((meters - 0.5 * _PanelSize.xy) / cellRadiusMeters);
                float coverage = fwidth(meters.x / cellRadiusMeters) + fwidth(meters.y / cellRadiusMeters);
                float grid = (1.0 - smoothstep(0.012, 0.020 + coverage * 0.55, gridDistance)) *
                    (1.0 - smoothstep(0.20, 0.80, coverage));

                float wave = frac((meters.y - _Time.y * 0.48) / 2.8);
                float scan = 1.0 - smoothstep(0.0, 0.06, min(wave, 1.0 - wave));
                float energy = max(rim, bracket);
                float3 color = lerp(float3(0.04, 0.53, 0.67), float3(0.57, 0.97, 1.0),
                    saturate(energy + halo * 0.35 + grid * 0.15));
                float alpha = 0.085 + 0.08 * grid + 0.04 * scan + 0.22 * halo + 0.56 * energy;
                float4 side = float4(0.25, 0.81, 0.89, 0.64);
                return lerp(side, float4(color, saturate(alpha)), saturate(input.panel));
            }
            ENDCG
        }
    }
    Fallback Off
}
