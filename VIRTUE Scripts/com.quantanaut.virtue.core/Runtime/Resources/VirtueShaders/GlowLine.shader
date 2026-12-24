// Glowing lines and tracks ("glow" on an event track or line, or a model
// line): a band of light, the same all along its length, added to what is
// behind it. _Glow is the file's glow g (0 to 1; true is 1): across the band,
// at a from its middle (-1 and 1 at its edges, its width),
//   f(a) = lerp(1 - smoothstep(1 - w, 1, |a|), (1 - a*a)^2, g),
//   w = max(0.3 g, 1.5 fwidth(|a|)),
// a crisp band (an edge about a pixel wide) at g = 0, brightest along its
// middle and fading to nothing at its edges at g = 1. The
// colour is the LineRenderer's vertex colour times _Color (whose alpha
// tours fade on model lines). With _Cut 1 (model lines) it is cut away on
// one side of the cutaway plane while it is on, as model parts are
// (VirtueCore.Models.Cutaway; see ModelDiffuse); event lines aren't cut.
// In Resources so builds include it.
Shader "Hidden/VIRTUE/GlowLine"
{
    Properties
    {
        _Color ("Tint", Color) = (1, 1, 1, 1)
        _Glow ("Glow, 0 (crisp) to 1 (soft)", Float) = 1
        _Cut ("Cut by the cutaway (model lines)", Float) = 0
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
            float _Glow, _Cut;
            float _VirtueCutOn;
            float4 _VirtueCutPlane;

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
                float3 world : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert (appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.world = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.color = v.color * _Color;
                o.across = v.uv.y * 2.0 - 1.0;
                return o;
            }

            float4 frag (v2f i) : SV_Target
            {
                if (_Cut > 0.5 && _VirtueCutOn > 0.5)
                    clip(dot(i.world, _VirtueCutPlane.xyz) + _VirtueCutPlane.w);
                float f = saturate(1.0 - i.across * i.across);
                float g = saturate(_Glow);
                float r = abs(i.across);
                float w = max(0.3 * g, 1.5 * fwidth(r));
                float sharp = 1.0 - smoothstep(1.0 - w, 1.0, r);
                // (g = 1 exactly as the glow always was)
                float a = g >= 1.0 ? saturate(i.color.a) * f * f : saturate(i.color.a) * lerp(sharp, f * f, g);
                return float4(saturate(i.color.rgb) * a, a);
            }
            ENDCG
        }
    }
}
