// ModelDiffuse with its depth written first (a depth-only pass, then the
// same see-through look): for a static part in an animated draw order
// band's see-through step, which writes depth as the band's own
// see-through objects do, so the band's glow, drawn after it, is hidden
// behind it (EventMaterials). A surface shader with alpha:fade writes no
// depth whatever its ZWrite, hence the extra pass. Cut away like
// ModelDiffuse. In Resources so builds include it.
Shader "Hidden/VIRTUE/ModelDiffuseDepth"
{
    Properties
    {
        _Color ("Main Color", Color) = (1,1,1,1)
        _MainTex ("Base (RGB) Trans (A)", 2D) = "white" {}
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 2
    }

    SubShader
    {
        Tags { "Queue"="Transparent" "IgnoreProjector"="True" "RenderType"="Transparent" }
        LOD 200
        Cull [_Cull]

        Pass
        {
            ZWrite On
            ColorMask 0

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            float _VirtueCutOn;
            float4 _VirtueCutPlane;

            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 worldPos : TEXCOORD0;
            };

            v2f vert (float4 vertex : POSITION)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(vertex);
                o.worldPos = mul(unity_ObjectToWorld, vertex).xyz;
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                if (_VirtueCutOn > 0.5)
                    clip(dot(i.worldPos, _VirtueCutPlane.xyz) + _VirtueCutPlane.w);
                return 0;
            }
            ENDCG
        }

        CGPROGRAM
        #pragma surface surf Lambert alpha:fade

        sampler2D _MainTex;
        fixed4 _Color;
        float _VirtueCutOn;
        float4 _VirtueCutPlane;

        struct Input
        {
            float2 uv_MainTex;
            float3 worldPos;
        };

        void surf (Input IN, inout SurfaceOutput o)
        {
            if (_VirtueCutOn > 0.5)
                clip(dot(IN.worldPos, _VirtueCutPlane.xyz) + _VirtueCutPlane.w);
            fixed4 c = tex2D(_MainTex, IN.uv_MainTex) * _Color;
            o.Albedo = c.rgb;
            o.Alpha = c.a;
        }
        ENDCG
    }

    Fallback "Legacy Shaders/Transparent/VertexLit"
}
