// Glowing solid shapes ("glow": true on an event block, hexahedron, cluster
// or jet, or a model block, toroid or hexahedron): soft light, not a lit
// surface. Unshaded and see-through, every face adds its colour (scaled by
// its alpha) to what is behind it, fading towards the outline, where the
// surface is seen edge-on; front and back faces both count, so the shape
// is brightest where it is thickest. A dark colour dims what is behind it
// instead, like dust. The colour is _Color (a material's, or a
// MaterialPropertyBlock's for colours that change). In Resources so builds
// include it.
Shader "Hidden/VIRTUE/GlowSolid"
{
    Properties
    {
        _Color ("Colour", Color) = (1, 1, 1, 1)
    }

    SubShader
    {
        Tags { "Queue"="Transparent" "IgnoreProjector"="True" "RenderType"="Transparent" }

        Pass
        {
            Cull Off
            Lighting Off
            ZWrite Off
            Blend One OneMinusSrcAlpha   // (colour already multiplied by alpha)

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"

            float4 _Color;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 normal : TEXCOORD0;
                float3 view : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert (appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.normal = UnityObjectToWorldNormal(v.normal);
                o.view = WorldSpaceViewDir(v.vertex);
                return o;
            }

            float4 frag (v2f i) : SV_Target
            {
                // (each of the two faces gives half: the light through it)
                float facing = abs(dot(normalize(i.normal), normalize(i.view)));
                float a = saturate(_Color.a) * 0.5 * (0.25 + 0.75 * facing);
                return float4(saturate(_Color.rgb) * a, a);
            }
            ENDCG
        }
    }
}
