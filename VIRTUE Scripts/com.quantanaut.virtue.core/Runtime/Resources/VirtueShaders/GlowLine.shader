// Glowing lines and tracks ("glow": true on an event track or line, or a
// model line): a soft band of light, the same all along its length,
// brightest along its middle and fading to nothing at its edges (its
// width), added to what is behind it. The
// colour is the LineRenderer's vertex colour times _Color (whose alpha
// tours fade on model lines). In Resources so builds include it.
Shader "Hidden/VIRTUE/GlowLine"
{
    Properties
    {
        _Color ("Tint", Color) = (1, 1, 1, 1)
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
                float4 color : COLOR;
                float2 uv : TEXCOORD0;      // y: 0 to 1 across the band
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float4 color : COLOR;
                float across : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert (appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.color = v.color * _Color;
                o.across = v.uv.y * 2.0 - 1.0;
                return o;
            }

            float4 frag (v2f i) : SV_Target
            {
                float f = saturate(1.0 - i.across * i.across);
                float a = saturate(i.color.a) * f * f;
                return float4(saturate(i.color.rgb) * a, a);
            }
            ENDCG
        }
    }
}
