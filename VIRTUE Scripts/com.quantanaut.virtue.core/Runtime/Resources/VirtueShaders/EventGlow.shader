// Glow particles (event particles with "glow": true): soft round sprites
// that always face the camera, brightest in the middle and fading to nothing
// at the edge. One mesh holds all of an event's; see
// VirtueCore.Events.GlowBatch, which fills it; event hits with "glow": true use it
// too, one still sprite each. (Model glows have their own,
// Hidden/VIRTUE/ModelGlow.) In Resources so builds include it.
//
// Each sprite's position, how fast it changes, its colour and its glow are
// given at two times, and the curve between them is worked out here (the
// colour and glow blended straight), so they only need working out a few
// times a second.
//
// Each sprite's glow g (0 to 1, the file's "glow"; true is 1; a formula of t
// worked out at the two times) is in TEXCOORD4 and TEXCOORD7, one for each
// time; _GlowSet, when 0 or more, is used instead (a still sprite whose glow
// changes, FormulaValues.GlowChange). Its profile across, at r from the
// middle (1 at the edge):
//   f(r) = lerp(1 - smoothstep(1 - w, 1, r), (1 - r*r)^2, g),
//   w = max(0.3 g, 1.5 fwidth(r)),
// a crisp disc (an edge about a pixel wide) at g = 0, the soft glow at 1.
//
// With VIRTUE_STRETCHED (a batch of stretched or turned glowing spheroids
// whose shape never changes, GlowBatch.Item.axes), each sprite is instead
// the ellipse its spheroid has on screen, as Hidden/VIRTUE/ModelGlow draws
// one: S = M M^T (M's columns its turned half-axes) in NORMAL (xx, yy, zz)
// and COLOR (xy, xz, yz), its outline the ellipse of V S V^T's top-left
// 2 x 2 in view space, half-axes under a pixel drawn a pixel wide and
// dimmer by the ratio.
//
// With VIRTUE_SHAPED (a batch of glowing spheroids whose stretch or turn
// changes, GlowBatch.Item.shapeAt), S is given at the two times instead and
// blended straight between them: xx, yy, zz in NORMAL and COLOR, xy in the
// places' w, xz in their changes' w, yz in TEXCOORD4/7's y. Then drawn as
// with VIRTUE_STRETCHED.
Shader "Hidden/VIRTUE/EventGlow"
{
    Properties
    {
        _Blend ("Between the two times", Float) = 0
        _Length ("Second time - first", Float) = 1
        _Now ("Event time", Float) = 0
        _Color ("Tint (model glows fade with its alpha)", Color) = (1, 1, 1, 1)
        _Grow ("Size, as a multiple of the mesh's (a hit whose size changes)", Float) = 1
        _GlowSet ("Glow over the mesh's, when 0 or more (a hit whose glow changes)", Float) = -1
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
            #pragma multi_compile_local __ VIRTUE_STRETCHED VIRTUE_SHAPED
            #pragma target 3.0
            #include "UnityCG.cginc"

            float _Blend, _Length, _Now, _Grow, _GlowSet;
            float4 _Color;

            // Sprites smaller than this many pixels are drawn this size and
            // dimmer by the area ratio, so far stars don't flicker as they
            // cross pixels.
            #define MIN_PIXELS 2.0

            struct appdata
            {
                float4 p0 : POSITION;        // xyz: place at one time
                float4 v0 : TEXCOORD1;       // its change per unit of time
                float4 c0 : TEXCOORD3;       // colour then
                float2 g0 : TEXCOORD4;       // x: glow g then, 0 to 1
                float4 p1 : TANGENT;         // the same at the other time
                float4 v1 : TEXCOORD5;
                float4 c1 : TEXCOORD6;
                float2 g1 : TEXCOORD7;
                float4 info : TEXCOORD0;     // size, start, end, dither offset
                float2 corner : TEXCOORD2;   // -1 or 1 each way
            #ifdef VIRTUE_STRETCHED
                float3 sd : NORMAL;          // S: xx, yy, zz
                float4 so : COLOR;           //    xy, xz, yz
            #endif
            #ifdef VIRTUE_SHAPED
                float3 sd0 : NORMAL;         // S's xx, yy, zz at one time
                float3 sd1 : COLOR;          //   and at the other
            #endif
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float4 color : COLOR;
                float4 uv : TEXCOORD0;       // corner, dither offset, g
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert (appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                // The cubic with these ends and slopes (Hermite).
                float s = _Blend, r = 1.0 - s;
                float4 p = (1.0 + 2.0 * s) * r * r * v.p0 + s * s * (3.0 - 2.0 * s) * v.p1
                         + s * r * _Length * (r * v.v0 - s * v.v1);
                float4 color = lerp(v.c0, v.c1, s) * _Color;
                float alpha = saturate(color.a);
                // (p.w: the size as a multiple of info.x, for a size that
                // changes; 1 otherwise. A still sprite (ModelGeometry.GlowQuad)
                // has no second time: its own size.)
                float size = v.info.x * (v.p0.w > 0.0 && v.p1.w > 0.0 ? max(p.w, 0.0) : 1.0) * _Grow;
                float3 view = UnityObjectToViewPos(p.xyz);
                float w = mul(UNITY_MATRIX_P, float4(view, 1)).w;   // 1 in an orthographic view

            #if defined(VIRTUE_STRETCHED) || defined(VIRTUE_SHAPED)
                // S in view space, V S V^T, grown as the size is; the outline
                // the ellipse of its top-left 2 x 2, by its axes.
              #ifdef VIRTUE_SHAPED
                float3 sd = lerp(v.sd0, v.sd1, s);
                float3 so = float3(lerp(v.p0.w, v.p1.w, s), lerp(v.v0.w, v.v1.w, s), lerp(v.g0.y, v.g1.y, s));
                float3x3 S = float3x3(sd.x, so.x, so.y,
                                      so.x, sd.y, so.z,
                                      so.y, so.z, sd.z) * (_Grow * _Grow);
              #else
                float grown = (v.p0.w > 0.0 && v.p1.w > 0.0 ? max(p.w, 0.0) : 1.0) * _Grow;
                float3x3 S = float3x3(v.sd.x, v.so.x, v.so.y,
                                      v.so.x, v.sd.y, v.so.z,
                                      v.so.y, v.so.z, v.sd.z) * (grown * grown);
              #endif
                float3x3 V = (float3x3)UNITY_MATRIX_MV;
                float3x3 SV = mul(mul(V, S), transpose(V));
                float ea = SV[0][0], eb = SV[0][1], ec = SV[1][1];
                float mid = 0.5 * (ea + ec), spread2 = sqrt(max(0.25 * (ea - ec) * (ea - ec) + eb * eb, 0.0));
                float r1 = sqrt(max(mid + spread2, 0.0)), r2 = sqrt(max(mid - spread2, 0.0));
                float2 e1 = abs(eb) > 1e-12 * (ea + ec) ? normalize(float2(eb, mid + spread2 - ea)) : (ea >= ec ? float2(1, 0) : float2(0, 1));
                float2 e2 = float2(-e1.y, e1.x);
                // (pixels per unit at its distance; a half-axis under a pixel
                // is drawn a pixel and dimmer by the ratio)
                float perUnit = abs(UNITY_MATRIX_P._m11) * 0.5 * _ScreenParams.y / max(w, 1e-5);
                float q1 = r1 * perUnit, q2 = r2 * perUnit;
                if (q1 < 1.0) { alpha *= q1; r1 = 1.0 / perUnit; }
                if (q2 < 1.0) { alpha *= max(q2, 0.0); r2 = 1.0 / perUnit; }
                alpha *= 1.0 - smoothstep(0.5, 1.0, 2.0 * q1 / _ScreenParams.y);
                if (_Now < v.info.y || _Now > v.info.z || alpha < 0.0005 || w <= 0 || abs(p.x) > 1e20)
                {
                    o.pos = float4(2, 2, 2, 1);   // all four corners off screen: nothing drawn
                    return o;
                }
                view.xy += v.corner.x * r1 * e1 + v.corner.y * r2 * e2;
            #else
                // Size on screen, in pixels.
                float pixels = size * abs(UNITY_MATRIX_P._m11) * 0.5 * _ScreenParams.y / max(w, 1e-5);
                if (pixels < MIN_PIXELS)
                {
                    float grow = pixels / MIN_PIXELS;
                    alpha *= grow * grow;
                    size /= max(grow, 1e-5);
                }
                // One about to fill the screen fades out: the camera is
                // inside it (and drawing hundreds of those would be slow).
                alpha *= 1.0 - smoothstep(0.5, 1.0, pixels / _ScreenParams.y);

                // (Anything placed at 1e30 has no position at this time.)
                if (_Now < v.info.y || _Now > v.info.z || alpha < 0.0005 || w <= 0 || abs(p.x) > 1e20)
                {
                    o.pos = float4(2, 2, 2, 1);   // all four corners off screen: nothing drawn
                    return o;
                }

                view.xy += v.corner * size * 0.5;
            #endif
                o.pos = mul(UNITY_MATRIX_P, float4(view, 1));
                o.color = float4(saturate(color.rgb), alpha);
                // (blended as the colour is; the same number at both times
                // stays exactly that, 1 included)
                float g = _GlowSet >= 0.0 ? _GlowSet : lerp(v.g0.x, v.g1.x, s);
                o.uv = float4(v.corner, v.info.w, saturate(g));
                return o;
            }

            float4 frag (v2f i) : SV_Target
            {
                float r2 = dot(i.uv.xy, i.uv.xy);
                float f = saturate(1.0 - r2);
                float g = i.uv.w;
                float r = sqrt(r2);
                float w = max(0.3 * g, 1.5 * fwidth(r));
                float sharp = 1.0 - smoothstep(1.0 - w, 1.0, r);
                // (g = 1 exactly as the glow always was)
                float a = g >= 1.0 ? i.color.a * f * f : i.color.a * lerp(sharp, f * f, g);
                clip(a - 0.0002);
                // Hundreds of very faint sprites add up to smooth light only
                // if each one's fractions of a colour step survive rounding:
                // a little noise, different for each sprite (and never more
                // than the light there is, or it would add a haze).
                float noise = frac(52.9829189 * frac(dot(i.pos.xy + i.uv.z, float2(0.06711056, 0.00583715))));
                float3 c = i.color.rgb * a;
                c += (noise - 0.5) * min(1.0 / 255.0, 2.0 * c);
                return float4(c, a);
            }
            ENDCG
        }
    }
}
