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
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 2
    }

    SubShader
    {
        Tags { "Queue"="Transparent" "IgnoreProjector"="True" "RenderType"="Transparent" }
        LOD 200
        Cull [_Cull]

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
