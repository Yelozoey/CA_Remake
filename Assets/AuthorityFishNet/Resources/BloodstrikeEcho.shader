Shader "CA/Bloodstrike/Position Echo"
{
    Properties {
        _Tint("Light", Color) = (.06, .95, .93, 1)
        _FX("Feet, phase, fill, disc", Vector) = (0,0,1,0)
    }
    SubShader
    {
        Tags { "Queue"="Transparent+12" "RenderType"="Transparent" "IgnoreProjector"="True" "DisableBatching"="True" }
        CGINCLUDE
        #include "UnityCG.cginc"
        float4 _Tint, _FX;
        struct V { float4 pos:SV_POSITION; float3 n:TEXCOORD0; float3 eye:TEXCOORD1; float3 world:TEXCOORD2; float2 uv:TEXCOORD3; };
        V projectEcho(appdata_base v, float shell)
        {
            V o;
            o.n = UnityObjectToWorldNormal(v.normal);
            o.world = mul(unity_ObjectToWorld,v.vertex).xyz + o.n * shell;
            o.pos = UnityWorldToClipPos(o.world);
            o.eye = _WorldSpaceCameraPos.xyz - o.world;
            o.uv = v.texcoord.xy;
            return o;
        }
        V core(appdata_base v) { return projectEcho(v,0); }
        V halo(appdata_base v) { return projectEcho(v,.012); }
        float4 echo(V i):SV_Target
        {
            float phase = _FX.y;
            if (_FX.w > .5) {
                float r = length(i.uv);
                float thin = 1-smoothstep(.003,.023,abs(r-.74));
                float wave = (1-smoothstep(.008,.04,abs(r-lerp(.35,.99,saturate(phase))))) * (1-saturate(phase));
                float a=thin*.68 + wave + .18*(1-smoothstep(0,.76,r));
                return float4(_Tint.rgb, saturate(a)*_Tint.a);
            }
            float facing = saturate(abs(dot(normalize(i.n),normalize(i.eye))));
            float edge = pow(1-facing,2.25);
            float h = i.world.y - _FX.x;
            float scan = exp2(-46 * abs(h - (-.12 + phase*2.26)));
            float pulse = .85 + .15*sin(_Time.y * 3.3 + h*3);
            float stripes = .5 + .5*sin(h*182.0 - _Time.y*3);
            float light = (.19+.13*saturate(h*.62)+.13*stripes)*_FX.z + edge*1.25 + scan*.76;
            float3 rgb = _Tint.rgb * (.58 + .6*light) + saturate(1.8*edge+scan-.55)*.72;
            return float4(rgb, _Tint.a * saturate(light*pulse));
        }
        ENDCG
        Pass
        {
            Cull Back ZWrite Off ZTest LEqual Offset -1,-1
            Blend SrcAlpha OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex core
            #pragma fragment echo
            ENDCG
        }
        Pass
        {
            Cull Front ZWrite Off ZTest LEqual
            Blend SrcAlpha One
            CGPROGRAM
            #pragma vertex halo
            #pragma fragment glow
            float4 glow(V i):SV_Target
            {
                float rim = 1 - saturate(abs(dot(normalize(i.n), normalize(i.eye))));
                return float4(_Tint.rgb, rim*rim*.32*_Tint.a*(1-_FX.w));
            }
            ENDCG
        }
    }
}
