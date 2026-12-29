// Model parts: the legacy Transparent/Diffuse look, cut away on one side of
// the cutaway plane while it is on (VirtueCore.Models.Cutaway sets the
// globals _VirtueCutOn and _VirtueCutPlane: drawn where dot(world position,
// plane.xyz) + plane.w >= 0). _Cull is the faces culled: back faces, or none
// while cut, so the inside of an opened part shows. In Resources so builds
// include it.
Shader "Hidden/VIRTUE/ModelDiffuse"
{
    Properties
    {
        _Color ("Main Color", Color) = (1,1,1,1)
        _MainTex ("Base (RGB) Trans (A)", 2D) = "white" {}
        _Lit ("Accept light", Float) = 0
        _FlatNormals ("Light by faces", Float) = 0
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 2
    }

    SubShader
    {
        Tags { "Queue"="Transparent" "IgnoreProjector"="True" "RenderType"="Transparent" }
        LOD 200
        Cull [_Cull]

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
        float _VirtueCutOn;
        float4 _VirtueCutPlane;

        struct Input
        {
            float2 uv_MainTex;
            float3 worldPos;
        };

        void surf (Input IN, inout SurfaceOutputVirtue o)
        {
            if (_VirtueCutOn > 0.5)
                clip(dot(IN.worldPos, _VirtueCutPlane.xyz) + _VirtueCutPlane.w);
            fixed4 c = tex2D(_MainTex, IN.uv_MainTex) * _Color;
            o.Albedo = c.rgb;
            o.Alpha = c.a;
            o.Facing = FaceToward(IN.worldPos);
        }
        ENDCG
    }

    Fallback "Legacy Shaders/Transparent/VertexLit"
}
