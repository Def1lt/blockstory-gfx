// Outline behind a HUD icon (the mod's HUD bars): the silhouette of the sprite (its alpha, limited to its rectangle in
// the atlas) grown by two radii: the inner ring in the gold of the bar frames, the outer one in their dark outline.
Shader "Hidden/BlockStory/UIOutline"
{
    Properties { _MainTex ("Atlas", 2D) = "white" {} }
    SubShader
    {
        Tags { "Queue" = "Transparent" "IgnoreProjector" = "True" "RenderType" = "Transparent" }
        Cull Off Lighting Off ZWrite Off Fog { Mode Off }
        Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _SpriteRect;   // uv of the sprite: xy = min, zw = max
            float4 _Outline;      // xy = gold radius (uv), zw = outer radius (uv)

            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; float4 color : COLOR; };
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float4 color : COLOR; };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.color = v.color;
                return o;
            }

            float A(float2 uv)
            {
                if (any(uv < _SpriteRect.xy) || any(uv > _SpriteRect.zw)) return 0;
                return tex2Dlod(_MainTex, float4(uv, 0, 0)).a;
            }

            float4 frag(v2f i) : SV_Target
            {
                float a1 = A(i.uv), a2 = a1;
                [unroll] for (int k = 0; k < 16; k++)
                {
                    float ang = k * 0.39269908;
                    float2 d = float2(cos(ang), sin(ang));
                    a1 = max(a1, A(i.uv + d * _Outline.xy));
                    a2 = max(a2, A(i.uv + d * _Outline.zw));
                    a2 = max(a2, A(i.uv + d * (_Outline.xy + _Outline.zw) * 0.5));
                }
                a1 = smoothstep(0.15, 0.6, a1);
                a2 = smoothstep(0.15, 0.6, a2);
                float v = saturate((i.uv.y - _SpriteRect.y) / max(_SpriteRect.w - _SpriteRect.y, 1e-5));
                float3 gold = lerp(float3(0.62, 0.40, 0.14), float3(1.0, 0.87, 0.48), v);
                float3 col = lerp(float3(0.07, 0.045, 0.025), gold, a1);
                return float4(col * i.color.rgb, a2 * i.color.a);
            }
            ENDCG
        }
    }
}
