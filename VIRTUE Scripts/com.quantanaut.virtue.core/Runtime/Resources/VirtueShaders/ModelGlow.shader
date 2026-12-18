// Glowing model spheroids ("glow": true): soft light, brightest in the
// middle and fading to nothing at the edge. Each is a quad facing the
// camera, shaped to the outline its spheroid has on screen: round for a
// sphere, an ellipse for a stretched or flattened one, turned with it. One
// mesh can hold thousands (ModelGeometry.MakeGlowField), or one alone
// (ModelGeometry.MakeGlow). A field's places are multiplied by _Spread
// (the explode slider, ModelGeometry.SpreadGlowField). In Resources so
// builds include it.
//
// The spheroid comes as the matrix S = M M^T, M's columns its three
// half-axes (turned): the outline of the points x^T S^-1 x <= 1 seen along
// the view is the ellipse of S's top-left 2 x 2 in view space (exact for
// a far camera, close for a near one).
Shader "Hidden/VIRTUE/ModelGlow"
{
    Properties
    {
        _Color ("Tint (tours fade its alpha)", Color) = (1, 1, 1, 1)
        _Spread ("Places times (the explode slider)", Float) = 1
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
            #pragma target 3.0
            #include "UnityCG.cginc"

            float4 _Color;
            float _Spread;

            // Half-axes smaller than this many pixels are drawn this size and
            // dimmer by the ratio, so far ones don't flicker as they cross
            // pixels.
            #define MIN_PIXELS 1.0

            struct appdata
            {
                float4 vertex : POSITION;    // the middle (all four corners)
                float4 s0 : TEXCOORD1;       // S: xx, yy, zz, xy
                float2 s1 : TEXCOORD2;       //    xz, yz
                float4 color : TEXCOORD5;
                float4 info : TEXCOORD0;     // w: dither offset
                float2 corner : TEXCOORD4;   // -1 or 1 each way
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float4 color : COLOR;
                float3 uv : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert (appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                float3 view = UnityObjectToViewPos(v.vertex.xyz * _Spread);
                float w = mul(UNITY_MATRIX_P, float4(view, 1)).w;   // 1 in an orthographic view

                // S in view space: V S V^T.
                float3x3 S = float3x3(v.s0.x, v.s0.w, v.s1.x,
                                      v.s0.w, v.s0.y, v.s1.y,
                                      v.s1.x, v.s1.y, v.s0.z);
                float3x3 V = (float3x3)UNITY_MATRIX_MV;
                float3x3 SV = mul(mul(V, S), transpose(V));
                // The outline: the ellipse of its top-left 2 x 2, by its axes.
                float a = SV[0][0], b = SV[0][1], c = SV[1][1];
                float mid = 0.5 * (a + c), spread2 = sqrt(max(0.25 * (a - c) * (a - c) + b * b, 0.0));
                float r1 = sqrt(max(mid + spread2, 0.0)), r2 = sqrt(max(mid - spread2, 0.0));
                float2 e1 = abs(b) > 1e-12 * (a + c) ? normalize(float2(b, mid + spread2 - a)) : (a >= c ? float2(1, 0) : float2(0, 1));
                float2 e2 = float2(-e1.y, e1.x);

                float4 color = v.color * _Color;
                float alpha = saturate(color.a);
                // Pixels per unit, at its distance.
                float perUnit = abs(UNITY_MATRIX_P._m11) * 0.5 * _ScreenParams.y / max(w, 1e-5);
                float p1 = r1 * perUnit, p2 = r2 * perUnit;
                if (p1 < MIN_PIXELS) { alpha *= p1 / MIN_PIXELS; r1 = MIN_PIXELS / perUnit; }
                if (p2 < MIN_PIXELS) { alpha *= max(p2, 0.0) / MIN_PIXELS; r2 = MIN_PIXELS / perUnit; }
                // One about to fill the screen fades out: the camera is
                // inside it (and drawing hundreds of those would be slow).
                alpha *= 1.0 - smoothstep(0.5, 1.0, 2.0 * p1 / _ScreenParams.y);

                if (alpha < 0.0005 || w <= 0)
                {
                    o.pos = float4(2, 2, 2, 1);   // all four corners off screen: nothing drawn
                    return o;
                }

                view.xy += v.corner.x * r1 * e1 + v.corner.y * r2 * e2;
                o.pos = mul(UNITY_MATRIX_P, float4(view, 1));
                o.color = float4(saturate(color.rgb), alpha);
                o.uv = float3(v.corner, v.info.w);
                return o;
            }

            float4 frag (v2f i) : SV_Target
            {
                float f = saturate(1.0 - dot(i.uv.xy, i.uv.xy));
                float a = i.color.a * f * f;
                clip(a - 0.0002);
                // Hundreds of very faint glows add up to smooth light only if
                // each one's fractions of a colour step survive rounding: a
                // little noise, different for each (and never more than the
                // light there is, or it would add a haze).
                float noise = frac(52.9829189 * frac(dot(i.pos.xy + i.uv.z, float2(0.06711056, 0.00583715))));
                float3 c = i.color.rgb * a;
                c += (noise - 0.5) * min(1.0 / 255.0, 2.0 * c);
                return float4(c, a);
            }
            ENDCG
        }
    }
}
