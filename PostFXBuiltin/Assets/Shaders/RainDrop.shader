// Rain drops of the mod's rain particles (world-space particle system, stretched billboards).
// A drop is hidden where a block is above it (height map of the highest block per column, from the voxel volume),
// so it does not rain under roofs and dense tree crowns; walls hide drops through the normal depth test.
Shader "Hidden/BlockStory/RainDrop"
{
    Properties { _MainTex ("Drop", 2D) = "white" {} _DropColor ("Colour (a = 0: the rain's)", Color) = (0, 0, 0, 0) }
    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "BlockStoryFx" "IgnoreProjector" = "True" }
        Blend SrcAlpha OneMinusSrcAlpha
        ZWrite Off
        Cull Off
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            Texture2D<float> _RainHeight;
            float3 _VoxelOrigin;
            float _VoxelSize;
            float4 _BS_RainDrop;      // rgb = light caught by the drops, a = opacity
            float4 _DropColor;        // snow / sand: own colour

            struct appdata { float4 vertex : POSITION; float4 color : COLOR; float2 uv : TEXCOORD0; };
            struct v2f { float4 pos : SV_POSITION; float4 color : COLOR; float2 uv : TEXCOORD0; float3 wpos : TEXCOORD1; };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.wpos = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.color = v.color;
                o.uv = v.uv;
                return o;
            }

            float RoofY(float2 xz)
            {
                int2 c = (int2)floor(xz - _VoxelOrigin.xz);
                if (any(c < 0) || any(c >= (int)_VoxelSize)) return -1e6;
                float h = _RainHeight.Load(int3(c, 0)) * 255.0;
                return h < 0.5 ? -1e6 : _VoxelOrigin.y + h;
            }

            float4 frag(v2f i) : SV_Target
            {
                if (i.wpos.y < RoofY(i.wpos.xz)) discard;
                float4 dc = _DropColor.a > 0 ? _DropColor : _BS_RainDrop;
                float a = tex2D(_MainTex, i.uv).a * i.color.a * dc.a;
                float dist = distance(i.wpos, _WorldSpaceCameraPos);
                a *= saturate((dist - 0.35) / 0.8) * saturate(1.0 - dist / 34.0);
                return float4(dc.rgb * i.color.rgb, a);
            }
            ENDCG
        }
    }
}
