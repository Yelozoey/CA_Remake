Shader "CA/Bloodstrike/Legacy Probe Gun"
{
    Properties
    {
        _MainTex ("Base", 2D) = "grey" {}
        _SpecularFactor ("Specular Factor", Range(1,10)) = 2
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        Pass
        {
            Tags { "LightMode"="ForwardBase" }
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            half _SpecularFactor;

            struct VertexOut
            {
                float4 position : SV_POSITION;
                float2 uv : TEXCOORD0;
                half3 ambient : TEXCOORD1;
                half specular : TEXCOORD2;
            };

            VertexOut vert(appdata_base vertex)
            {
                VertexOut output;
                float3 world = mul(unity_ObjectToWorld, vertex.vertex).xyz;
                half4 normal = half4(UnityObjectToWorldNormal(vertex.normal), 1);
                half3 direction = normalize(_WorldSpaceCameraPos - world);
                half3 light = UnityWorldSpaceLightDir(world);
                output.position = UnityObjectToClipPos(vertex.vertex);
                output.uv = vertex.texcoord.xy;
                output.ambient = SHEvalLinearL0L1(normal) + SHEvalLinearL2(normal);
                output.specular = pow(saturate(dot(normal.xyz, normalize(direction + light))), 20);
                return output;
            }

            fixed4 frag(VertexOut input) : SV_Target
            {
                half3 color = 2 * input.ambient * tex2D(_MainTex, input.uv).rgb;
                return fixed4(color + input.specular * _SpecularFactor * .1, 1);
            }
            ENDCG
        }
    }
}
