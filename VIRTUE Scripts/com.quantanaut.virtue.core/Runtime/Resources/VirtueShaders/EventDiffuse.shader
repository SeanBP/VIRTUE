// Event objects (hits, blocks, clusters, jets, particles): the legacy
// Transparent/Diffuse look, plus an optional depth pre-pass (_ZWrite 1) so
// solid event objects hide the event objects behind them. See
// VirtueCore.Shared.EventMaterials. In Resources so builds include it.
Shader "Hidden/VIRTUE/EventDiffuse"
{
    Properties
    {
        _Color ("Main Color", Color) = (1,1,1,1)
        _MainTex ("Base (RGB) Trans (A)", 2D) = "white" {}
        _Lit ("Accept light", Float) = 0
        _FlatNormals ("Light by faces", Float) = 0
        _ZWrite ("Write depth", Float) = 1
    }

    SubShader
    {
        Tags { "Queue"="Transparent" "IgnoreProjector"="True" "RenderType"="Transparent" }
        LOD 200

        // Depth only: the nearest solid surface wins. The colour passes below
        // then draw only where they're nearest (the default ZTest LEqual).
        Pass
        {
            Name "EVENTDEPTH"
            ZWrite [_ZWrite]
            ColorMask 0

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"

            struct appdata
            {
                float4 vertex : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert (appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                return o;
            }

            fixed4 frag (v2f i) : SV_Target { return 0; }
            ENDCG
        }

        ZWrite Off

        CGPROGRAM
        #pragma surface surf VirtueLambert alpha:fade

        sampler2D _MainTex;
        fixed4 _Color;
        // "accept_light" (_Lit 1): lit by the scene's lights as the 3D models
        // are (ModelLit: 0.6 of their light, 0.4 of the ambient white in
        // place of all of it); _Lit 0 is plain Lambert, as before. A mesh
        // with no normals (boxes, hexahedrons, tubes: _FlatNormals 1) is lit
        // by each face's own direction, toward the camera (Facing).
        float _Lit;
        float _FlatNormals;

        struct SurfaceOutputVirtue
        {
            fixed3 Albedo;
            fixed3 Normal;
            fixed3 Emission;
            half Specular;
            fixed Gloss;
            fixed Alpha;
            float3 Facing;
        };

        inline fixed4 LightingVirtueLambert (SurfaceOutputVirtue s, UnityGI gi)
        {
            half3 n = _FlatNormals > 0.5 ? s.Facing : s.Normal;
            fixed4 c;
            c.rgb = s.Albedo * gi.light.color * max(0, dot(n, gi.light.dir)) * lerp(1.0, 0.6, _Lit);
            c.a = s.Alpha;
            #ifdef UNITY_LIGHT_FUNCTION_APPLY_INDIRECT
            c.rgb += s.Albedo * gi.indirect.diffuse * lerp(1.0, 0.4, _Lit);
            #endif
            return c;
        }

        inline void LightingVirtueLambert_GI (SurfaceOutputVirtue s, UnityGIInput data, inout UnityGI gi)
        {
            gi = UnityGlobalIllumination(data, 1.0, s.Normal);
        }

        // A face's own direction, turned toward the camera.
        float3 FaceToward (float3 worldPos)
        {
            float3 n = normalize(cross(ddy(worldPos), ddx(worldPos)));
            return dot(n, _WorldSpaceCameraPos - worldPos) < 0 ? -n : n;
        }

        struct Input
        {
            float2 uv_MainTex;
            float3 worldPos;
        };

        void surf (Input IN, inout SurfaceOutputVirtue o)
        {
            fixed4 c = tex2D(_MainTex, IN.uv_MainTex) * _Color;
            o.Albedo = c.rgb;
            o.Alpha = c.a;
            o.Facing = FaceToward(IN.worldPos);
        }
        ENDCG
    }

    Fallback "Legacy Shaders/Transparent/VertexLit"
}
