Shader "Hidden/CA/Windows Grade"
{
    Properties { _MainTex ("Frame", 2D) = "white" {} }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment highlight
            #include "UnityCG.cginc"
            sampler2D _MainTex;
            float4 _MainTex_TexelSize;

            half3 Extract(float2 uv)
            {
                half3 rgb = tex2D(_MainTex, uv).rgb;
                half luma = dot(rgb, half3(.2126, .7152, .0722));
                return rgb * max(0, luma - .69);
            }

            half4 highlight(v2f_img input) : SV_Target
            {
                float2 spread = _MainTex_TexelSize.xy * 2.4;
                half3 glow = Extract(input.uv + spread) + Extract(input.uv - spread) +
                    Extract(input.uv + float2(spread.x, -spread.y)) + Extract(input.uv + float2(-spread.x, spread.y));
                return half4(glow * .25, 1);
            }
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment grade
            #include "UnityCG.cginc"
            sampler2D _MainTex, _Highlights;

            half4 grade(v2f_img input) : SV_Target
            {
                half4 scene = tex2D(_MainTex, input.uv);
                half3 rgb = scene.rgb * .90 + tex2D(_Highlights, input.uv).rgb * .12;
                half luma = dot(rgb, half3(.2126, .7152, .0722));
                half shoulder = max(0, luma - .72);
                rgb = lerp(luma, rgb, .98) / (1 + shoulder * .42);
                return half4(rgb, scene.a);
            }
            ENDCG
        }
    }
}
