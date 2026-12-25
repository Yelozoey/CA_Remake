Shader "Hidden/CA/Windows Weapon Reflection"
{
    Properties
    {
        _MainTex ("Base and gloss", 2D) = "white" {}
        _BumpMap ("Normal", 2D) = "bump" {}
    }
    SubShader
    {
        Tags { "Queue"="Transparent-20" "RenderType"="Transparent" }
        Pass
        {
            Blend One One
            ColorMask RGB
            ZWrite Off
            ZTest Equal
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"
            sampler2D _MainTex, _BumpMap;
            samplerCUBE _CAWeaponReflection;
            float4 _MainTex_ST;
            float3 _CAReflectionCenter, _CAReflectionMin, _CAReflectionMax;

            struct VertexOut
            {
                float4 clip : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 world : TEXCOORD1;
                half3 normal : TEXCOORD2;
                half3 tangent : TEXCOORD3;
                half3 bitangent : TEXCOORD4;
            };

            VertexOut vert(appdata_full vertex)
            {
                VertexOut o;
                o.clip = UnityObjectToClipPos(vertex.vertex);
                o.uv = TRANSFORM_TEX(vertex.texcoord, _MainTex);
                o.world = mul(unity_ObjectToWorld, vertex.vertex).xyz;
                o.normal = UnityObjectToWorldNormal(vertex.normal);
                o.tangent = UnityObjectToWorldDir(vertex.tangent.xyz);
                o.bitangent = cross(o.normal, o.tangent) * vertex.tangent.w * unity_WorldTransformParams.w;
                return o;
            }

            half4 frag(VertexOut input) : SV_Target
            {
                half3 map = UnpackNormal(tex2D(_BumpMap, input.uv));
                half3 normal = normalize(map.x * input.tangent + map.y * input.bitangent + map.z * input.normal);
                float3 view = normalize(_WorldSpaceCameraPos - input.world);
                float3 direction = reflect(-view, normal);
                float3 ray = direction;
                if (all(input.world >= _CAReflectionMin) && all(input.world <= _CAReflectionMax))
                {
                    float3 inverseDirection = 1 / (direction + .00001);
                    float3 exitRay = max((_CAReflectionMin - input.world) * inverseDirection,
                        (_CAReflectionMax - input.world) * inverseDirection);
                    float distance = min(exitRay.x, min(exitRay.y, exitRay.z));
                    ray = input.world - _CAReflectionCenter + direction * distance;
                }
                half4 base = tex2D(_MainTex, input.uv);
                half edge = 1 - saturate(dot(normal, view));
                half mask = lerp(.35, .85, base.a) * (.65 + .35 * edge * edge);
                half3 environment = texCUBElod(_CAWeaponReflection, float4(ray, 3.1)).rgb;
                return half4(saturate(environment) * .125 * mask, 0);
            }
            ENDCG
        }
    }
}
