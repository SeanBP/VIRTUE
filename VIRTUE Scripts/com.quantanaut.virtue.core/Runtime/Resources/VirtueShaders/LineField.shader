// Many straight lines in one mesh (VirtueCore.Models.LineField): each line a
// quad whose four corners all sit on its two ends; this shader turns it to
// face the camera and gives it its width, as a LineRenderer does on the
// processor. Each drawn as ModelLine (plain colour) or, with a glow g 0 to 1, as
// GlowLine (a band of light across the width), cut away with the model
// (_Cut 1, VirtueCore.Models.Cutaway). The colour is the line's own (vertex
// colour) times _Color, whose alpha tours fade.
//
// _Spread: the explode slider, which moves each line's middle as it moves a
// part (the lines keep their length). _Timed 1: each line shows only from its
// start time to its end time (event lines), against the event's clock
// (_VirtueEventNow, set by EventLoaderBase). _ZWrite 1: solid event lines,
// which hide the event objects behind them (as Hidden/VIRTUE/EventLine).
//
// Corner data: POSITION this end; TEXCOORD0 xyz the other end, w the side
// (-1 or 1); TEXCOORD1 x width, y 0 or 1 across, z start time, w end time;
// TEXCOORD2 x the glow g, or -1 for a plain line; y the line's place in the
// mesh, for its own alpha (tours show, hide and fade lines one by one;
// VirtueCore.Models.PieceStates): its texel of _PieceState, from r to g as
// _PieceFade goes from 0 to 1 (white without one).
// In Resources so builds include it.
Shader "Hidden/VIRTUE/LineField"
{
    Properties
    {
        _Color ("Tint", Color) = (1, 1, 1, 1)
        _Cut ("Cut by the cutaway", Float) = 1
        _Spread ("Explode spread", Float) = 1
        _Timed ("Show only within each line's times", Float) = 0
        _ZWrite ("Write depth (solid event lines)", Float) = 0
        _PieceState ("Each line's alpha, from (r) and to (g)", 2D) = "white" {}
        _PieceFade ("From 0 (r) to 1 (g)", Float) = 1
    }

    SubShader
    {
        Tags { "Queue"="Transparent" "IgnoreProjector"="True" "RenderType"="Transparent" }

        Pass
        {
            Cull Off
            Lighting Off
            ZWrite [_ZWrite]
            Blend One OneMinusSrcAlpha   // (colour multiplied by alpha below)

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"

            float4 _Color;
            float _Cut, _Spread, _Timed;
            float _VirtueEventNow;   // (global: the event's clock, EventLoaderBase)
            sampler2D _PieceState;
            float4 _PieceState_TexelSize;
            float _PieceFade;
            float _VirtueCutOn;
            float4 _VirtueCutPlane;

            struct appdata
            {
                float4 vertex : POSITION;
                float4 color : COLOR;
                float4 other : TEXCOORD0;
                float4 info : TEXCOORD1;
                float2 glow : TEXCOORD2;
                float4 beyond : TEXCOORD3;   // a curve piece's neighbour point past this end (w 1), else w 0
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float4 color : COLOR;
                float across : TEXCOORD0;
                float3 world : TEXCOORD1;
                float glow : TEXCOORD2;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert (appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                if (_Timed > 0.5 && (_VirtueEventNow < v.info.z || _VirtueEventNow > v.info.w))
                {
                    o.pos = float4(0, 0, -2, 1);   // (outside the view: not drawn)
                    return o;
                }
                float width = max(_PieceState_TexelSize.z, 1.0);
                float2 texel = float2(fmod(v.glow.y, width) + 0.5, floor(v.glow.y / width) + 0.5) * _PieceState_TexelSize.xy;
                float2 state = tex2Dlod(_PieceState, float4(texel, 0, 0)).rg;
                float own = lerp(state.r, state.g, saturate(_PieceFade));
                if (own <= 0.0)
                {
                    o.pos = float4(0, 0, -2, 1);
                    return o;
                }
                float3 p = v.vertex.xyz, q = v.other.xyz;
                float3 middle = 0.5 * (p + q);
                float3 shift = middle * (_Spread - 1.0);
                float3 a = mul(unity_ObjectToWorld, float4(p + shift, 1)).xyz;
                float3 b = mul(unity_ObjectToWorld, float4(q + shift, 1)).xyz;
                float scale = length(unity_ObjectToWorld._m00_m10_m20);
                float3 along = b - a;
                // (a piece of a bent curve: across the joint's bisector, a
                // little wider, as a mitre, so neighbours meet without
                // overlapping or leaving a gap; both work it out alike there)
                float3 dir = along;
                float mitre = 1.0;
                if (v.beyond.w > 0.5)
                {
                    float3 n = mul(unity_ObjectToWorld, float4(v.beyond.xyz + shift, 1)).xyz;
                    float3 back = a - n;
                    float la = length(along), lb = length(back);
                    if (la > 1e-12 && lb > 1e-12)
                    {
                        float3 t = along / la + back / lb;
                        float lt = length(t);
                        if (lt > 1e-4)
                        {
                            dir = t / lt;
                            mitre = 1.0 / max(dot(dir, along / la), 0.5);
                        }
                    }
                }
                // (towards the camera: its place, or its direction when orthographic)
                float3 view = unity_OrthoParams.w > 0.5 ? -UNITY_MATRIX_V[2].xyz : _WorldSpaceCameraPos - a;
                float3 side = cross(dir, view);
                float len = length(side);
                if (len < 1e-12)
                {
                    // (looking straight along the line: any direction across it)
                    side = cross(along, abs(along.y) < 0.9 * length(along) ? float3(0, 1, 0) : float3(1, 0, 0));
                    len = max(length(side), 1e-12);
                }
                a += side / len * (0.5 * v.info.x * scale * v.other.w * mitre);
                o.world = a;
                o.pos = mul(UNITY_MATRIX_VP, float4(a, 1));
                o.color = v.color * _Color;
                o.color.a *= own;
                o.across = v.info.y * 2.0 - 1.0;
                o.glow = v.glow.x;
                return o;
            }

            float4 frag (v2f i) : SV_Target
            {
                if (_Cut > 0.5 && _VirtueCutOn > 0.5)
                    clip(dot(i.world, _VirtueCutPlane.xyz) + _VirtueCutPlane.w);
                if (i.glow < 0.0)
                {
                    float4 c = i.color;
                    c.rgb *= c.a;
                    return c;
                }
                float f = saturate(1.0 - i.across * i.across);
                float g = saturate(i.glow);
                float r = abs(i.across);
                float w = max(0.3 * g, 1.5 * fwidth(r));
                float sharp = 1.0 - smoothstep(1.0 - w, 1.0, r);
                float a = g >= 1.0 ? saturate(i.color.a) * f * f : saturate(i.color.a) * lerp(sharp, f * f, g);
                return float4(saturate(i.color.rgb) * a, a);
            }
            ENDCG
        }
    }
}
