Shader "Hidden/CA/Character Contact"
{
    Properties { _MainTex ("Frame", 2D) = "white" {} }
    SubShader
    {
        Pass
        {
            Cull Back ZWrite On ZTest LEqual
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            struct VertexOut
            {
                float4 clip : SV_POSITION;
                float depth : TEXCOORD0;
            };
            VertexOut vert(appdata_base vertex)
            {
                VertexOut o;
                o.clip = UnityObjectToClipPos(vertex.vertex);
                o.depth = -UnityObjectToViewPos(vertex.vertex).z;
                return o;
            }
            float frag(VertexOut i) : SV_Target { return i.depth; }
            ENDCG
        }
        Pass
        {
            Cull Off ZWrite Off ZTest Always
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _MainTex, _ContactLighting;
            half4 frag(v2f_img i) : SV_Target
            {
                half4 color = tex2D(_MainTex, i.uv);
                half2 visibility = tex2D(_ContactLighting, i.uv).rg;
                color.rgb *= visibility.x * visibility.y;
                return color;
            }
            ENDCG
        }
        Pass
        {
            Cull Off ZWrite Off ZTest Always
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert_img
            #pragma fragment contactLighting
            #include "UnityCG.cginc"
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            sampler2D _CharacterDepth;
            float4 _MainTex_TexelSize;
            float2 _ContactProjection, _ContactTexel;
            float4x4 _ContactViewToWorld;
            float4 _ContactShadows[16];
            int _ContactShadowCount;

            static const float2 Directions[8] = {
                float2(1,0), float2(.707,.707), float2(0,1), float2(-.707,.707),
                float2(-1,0), float2(-.707,-.707), float2(0,-1), float2(.707,-.707)
            };

            float3 ViewPosition(float2 uv)
            {
                // Depth is point sampled. Use the same pixel center to reconstruct its view ray.
                uv = (floor(uv / _ContactTexel) + .5) * _ContactTexel;
                uv = clamp(uv, _ContactTexel * .5, 1 - _ContactTexel * .5);
                float2 depthUv = uv;
                #if UNITY_UV_STARTS_AT_TOP
                if (_MainTex_TexelSize.y < 0) depthUv.y = 1 - depthUv.y;
                #endif
                float depth = LinearEyeDepth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, depthUv));
                return float3((uv * 2 - 1) * depth / _ContactProjection, -depth);
            }

            half4 contactLighting(v2f_img input) : SV_Target
            {
                float2 uv = input.uv;
                float3 origin = ViewPosition(uv);
                if (-origin.z > 30) return 1;

                // Select the derivative that stays on the current surface at silhouettes.
                float2 x = float2(_ContactTexel.x * 2, 0);
                float2 y = float2(0, _ContactTexel.y * 2);
                float3 right = ViewPosition(uv + x) - origin;
                float3 left = origin - ViewPosition(uv - x);
                float3 up = ViewPosition(uv + y) - origin;
                float3 down = origin - ViewPosition(uv - y);
                float3 normal = normalize(cross(abs(right.z) < abs(left.z) ? right : left,
                    abs(up.z) < abs(down.z) ? up : down) + float3(0,0,1e-8));
                float3 worldNormal = mul((float3x3)_ContactViewToWorld, normal);

                const float radius = .42;
                float2 footprint = min(.085, radius * .5 * _ContactProjection / -origin.z);
                float character = tex2D(_CharacterDepth, uv).r;
                bool onCharacter = character > 0 && abs(character + origin.z) < max(.035, -origin.z * .003);
                float occlusion = 0;
                if (onCharacter)
                {
                    [unroll] for (int i = 0; i < 8; i++)
                    {
                        float horizon = 0;
                        [unroll] for (int ring = 1; ring <= 3; ring++)
                        {
                            float2 sampleUv = saturate(uv + Directions[i] * footprint * (ring / 3.0));
                            float3 offset = ViewPosition(sampleUv) - origin;
                            float distance = max(length(offset), .001);
                            float angle = saturate((dot(normal, offset) - .023) / distance - .08);
                            horizon = max(horizon, angle * saturate(1 - distance / radius));
                        }
                        occlusion += horizon;
                    }
                }

                float shadow = 0;
                if (!onCharacter && worldNormal.y > .44 && _ContactShadowCount > 0)
                {
                    float3 world = mul(_ContactViewToWorld, float4(origin, 1)).xyz;
                    [loop] for (int index = 0; index < _ContactShadowCount; index++)
                    {
                        float4 actor = _ContactShadows[index];
                        float3 relative = world - actor.xyz;
                        float surface = 1 - smoothstep(.12, .32, abs(relative.y));
                        float height = actor.w;
                        float2 center = float2(.15, .10) * (1 + .3 * height);
                        float2 footprint = (relative.xz - center) / (float2(.64,.46) + height * .21);
                        float penumbra = 1 - smoothstep(.06, 1, dot(footprint, footprint));
                        float contact = 1 - smoothstep(.04, .14, dot(relative.xz, relative.xz));
                        shadow = max(shadow, (penumbra * .43 + contact * .16) * surface * saturate(1 - height / 1.55));
                    }
                }
                float fade = 1 - smoothstep(18, 30, -origin.z);
                return half4(1 - min(.36, occlusion * .17 * fade), 1 - shadow, 1, 1);
            }
            ENDCG
        }
    }
}

