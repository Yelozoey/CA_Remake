Shader "CA/Bloodstrike/Legacy Probe Diffuse"
{
    Properties
    {
        _MainTex ("Base", 2D) = "grey" {}
        _BaseScale ("Probe influence", Float) = 1
        _SelfScale ("Self illumination", Float) = 0
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "LightMode"="ForwardBase" }
        Pass
        {
            Tags { "LightMode"="ForwardBase" }
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            half _BaseScale, _SelfScale;

            struct VertexOut
            {
                float4 position : SV_POSITION;
                float2 uv : TEXCOORD0;
                half illumination : TEXCOORD1;
            };

            VertexOut vert(appdata_base vertex)
            {
                VertexOut output;
                output.position = UnityObjectToClipPos(vertex.vertex);
                output.uv = TRANSFORM_TEX(vertex.texcoord, _MainTex);
                half4 normal = half4(UnityObjectToWorldNormal(vertex.normal), 1);
                half3 ambient = SHEvalLinearL0L1(normal) + SHEvalLinearL2(normal);
                output.illumination = _SelfScale + _BaseScale * dot(ambient, half3(.22, .707, .071));
                return output;
            }

            fixed4 frag(VertexOut input) : SV_Target
            {
                return fixed4(tex2D(_MainTex, input.uv).rgb * input.illumination, 1);
            }
            ENDCG
        }
        UsePass "Legacy Shaders/VertexLit/SHADOWCASTER"
    }
}
