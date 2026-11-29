Shader "Hidden/DeathWish/PrototypePost"
{
    // Passes 0–3 implement bloom and grading; passes 4–5 blur and composite depth of field.
    Properties
    {
        _MainTex ("Source", 2D) = "white" {}
    }
    CGINCLUDE
    #include "UnityCG.cginc"

    sampler2D _MainTex;
    float4 _MainTex_TexelSize;
    sampler2D _BloomTex;
    sampler2D _DofTex;
    UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
    float4 _DofBlurAxis;
    float _DofStrength;
    half _Threshold;
    half _SoftKnee;
    half _Intensity;
    half _Contrast;
    half _Saturation;
    half _Vignette;

    half3 SampleBox(float2 uv, float delta)
    {
        float4 offset = _MainTex_TexelSize.xyxy * float2(-delta, delta).xxyy;
        half3 sum = tex2D(_MainTex, uv + offset.xy).rgb + tex2D(_MainTex, uv + offset.zy).rgb +
            tex2D(_MainTex, uv + offset.xw).rgb + tex2D(_MainTex, uv + offset.zw).rgb;
        return sum * 0.25;
    }

    // Keeps only the part of each colour above the threshold, with a soft knee to avoid hard edges.
    half3 Prefilter(half3 color)
    {
        half brightness = max(color.r, max(color.g, color.b));
        half knee = _Threshold * _SoftKnee + 1e-4;
        half soft = clamp(brightness - _Threshold + knee, 0, 2 * knee);
        soft = soft * soft / (4 * knee);
        half contribution = max(soft, brightness - _Threshold) / max(brightness, 1e-4);
        return color * contribution;
    }
    ENDCG

    SubShader
    {
        Cull Off
        ZWrite Off
        ZTest Always

        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            half4 frag(v2f_img input) : SV_Target { return half4(Prefilter(SampleBox(input.uv, 1)), 1); }
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            half4 frag(v2f_img input) : SV_Target { return half4(SampleBox(input.uv, 1), 1); }
            ENDCG
        }
        Pass
        {
            Blend One One
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            half4 frag(v2f_img input) : SV_Target { return half4(SampleBox(input.uv, 0.5), 1); }
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            half4 frag(v2f_img input) : SV_Target
            {
                half3 color = tex2D(_MainTex, input.uv).rgb + tex2D(_BloomTex, input.uv).rgb * _Intensity;
                color = (color - 0.5) * _Contrast + 0.5;
                half luminance = dot(color, half3(0.2126, 0.7152, 0.0722));
                color = lerp(luminance.xxx, color, _Saturation);
                float2 fromCenter = input.uv - 0.5;
                color *= 1.0 - _Vignette * smoothstep(0.15, 0.55, dot(fromCenter, fromCenter));
                return half4(saturate(color), 1);
            }
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            half4 frag(v2f_img input) : SV_Target
            {
                float2 stepUv = _MainTex_TexelSize.xy * _DofBlurAxis.xy * 1.5;
                half3 color = tex2D(_MainTex, input.uv).rgb * 0.227027;
                color += (tex2D(_MainTex, input.uv + stepUv * 1.384615).rgb +
                    tex2D(_MainTex, input.uv - stepUv * 1.384615).rgb) * 0.316216;
                color += (tex2D(_MainTex, input.uv + stepUv * 3.230769).rgb +
                    tex2D(_MainTex, input.uv - stepUv * 3.230769).rgb) * 0.070270;
                return half4(color, 1);
            }
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            half4 frag(v2f_img input) : SV_Target
            {
                float2 depthUv = input.uv;
                #if UNITY_UV_STARTS_AT_TOP
                if (_MainTex_TexelSize.y < 0) depthUv.y = 1 - depthUv.y;
                #endif
                float focusDepth = LinearEyeDepth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, float2(0.5, 0.5)));
                float pixelDepth = LinearEyeDepth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, depthUv));
                float focusRange = max(0.75, focusDepth * 0.12);
                float blur = smoothstep(focusRange, focusRange * 3.0, abs(pixelDepth - focusDepth)) * _DofStrength;
                half3 sharp = tex2D(_MainTex, input.uv).rgb;
                half3 blurred = tex2D(_DofTex, input.uv).rgb;
                return half4(lerp(sharp, blurred, blur), 1);
            }
            ENDCG
        }
    }
    Fallback Off
}
