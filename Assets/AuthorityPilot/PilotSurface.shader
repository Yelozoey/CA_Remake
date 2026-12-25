Shader "Authority Pilot/Preview Surface"
{
    Properties
    {
        _Color ("Tint", Color) = (0.4, 0.5, 0.5, 1)
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            fixed4 _Color;

            struct SurfaceVertex
            {
                float4 position : SV_POSITION;
                float3 viewNormal : TEXCOORD0;
            };

            SurfaceVertex vert(appdata_base input)
            {
                SurfaceVertex output;
                output.position = UnityObjectToClipPos(input.vertex);
                output.viewNormal = mul((float3x3)UNITY_MATRIX_IT_MV, input.normal);
                return output;
            }

            fixed4 frag(SurfaceVertex input) : SV_Target
            {
                half diffuse = saturate(dot(normalize(input.viewNormal), normalize(half3(-0.35, 0.8, 0.54))));
                return fixed4(_Color.rgb * (0.55 + 0.45 * diffuse), 1);
            }
            ENDCG
        }
    }
}
