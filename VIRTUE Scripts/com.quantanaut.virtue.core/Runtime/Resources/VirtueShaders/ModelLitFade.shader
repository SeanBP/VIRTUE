// ModelLit for see-through 3D model materials (a see-through color or
// texture, or an object's color with an opacity below 1): faded by its
// alpha, writing no depth. Vertex colors tint it but leave its alpha alone
// (TriLib gives a file's colors without alpha, as a PLY's red, green and
// blue, an alpha of 0, which hid the whole model). In Resources so builds
// include it.
Shader "Hidden/VIRTUE/ModelLitFade"
{
    Properties
    {
        _Color ("Color", Color) = (1,1,1,1)
        _MainTex ("Texture", 2D) = "white" {}
        _VertexColor ("Use vertex colors", Float) = 0
        _Ambient ("Own light", Float) = 0.4
        _Direct ("Scene light", Float) = 0.6
    }

    SubShader
    {
        Tags { "Queue"="Transparent" "IgnoreProjector"="True" "RenderType"="Transparent" }
        LOD 200

        CGPROGRAM
        #pragma surface surf VirtueLit noambient alpha:fade nolightmap nodynlightmap nodirlightmap nometa
        #pragma target 3.0

        sampler2D _MainTex;
        fixed4 _Color;
        float _VertexColor;
        float _Ambient;
        float _Direct;
        float _VirtueCutOn;
        float4 _VirtueCutPlane;

        struct Input
        {
            float2 uv_MainTex;
            float3 worldPos;
            float4 color : COLOR;
        };

        half4 LightingVirtueLit (SurfaceOutput s, half3 lightDir, half atten)
        {
            half ndl = max(0, dot(s.Normal, lightDir));
            half4 c;
            c.rgb = s.Albedo * _LightColor0.rgb * (ndl * atten * _Direct);
            c.a = s.Alpha;
            return c;
        }

        void surf (Input IN, inout SurfaceOutput o)
        {
            if (_VirtueCutOn > 0.5)
                clip(dot(IN.worldPos, _VirtueCutPlane.xyz) + _VirtueCutPlane.w);
            fixed4 c = tex2D(_MainTex, IN.uv_MainTex) * _Color;
            c.rgb *= lerp(fixed3(1, 1, 1), IN.color.rgb, _VertexColor);
            o.Albedo = c.rgb;
            o.Emission = c.rgb * _Ambient;
            o.Alpha = c.a;
        }
        ENDCG
    }

    Fallback "Transparent/Diffuse"
}
