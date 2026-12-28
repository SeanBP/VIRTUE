// Name tags drawn together (VirtueCore.Events.NameTagBatch): every tag's
// bubble, text and line in a few meshes. Each vertex holds its place in its
// tag (in the text's own units, from the bubble's bottom middle) and its
// tag's slot; the slot's two texels in _TagData hold where the tag is now:
//   texel 0: the tag's point (world), and its alpha (0: hidden)
//   texel 1: the line's end on the object (world), and the bubble's height
//            when the tag sits up and to the right of that point (0: at it)
// Here each tag turns to the camera and keeps the same size on screen,
// its text a fixed share of its distance from the camera.
Shader "Hidden/VIRTUE/NameTagBatch"
{
    Properties
    {
        _MainTex ("Font Texture", 2D) = "white" {}
        _TagData ("Tag Data", 2D) = "black" {}
        // (Always, over everything: event tags; LessEqual: model tags, hidden behind solid parts)
        [Enum(UnityEngine.Rendering.CompareFunction)] _ZTest ("ZTest", Float) = 8
    }
    SubShader
    {
        Tags { "Queue"="Overlay" "IgnoreProjector"="True" "RenderType"="Transparent" "DisableBatching"="True" }

        Pass
        {
            ZTest [_ZTest]
            ZWrite Off
            Cull Off
            Lighting Off
            Blend SrcAlpha OneMinusSrcAlpha

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            sampler2D _TagData;
            float4 _TagData_TexelSize;
            float _TagHeight;      // text height per unit of distance
            float _TagLineWidth;   // line width, in text heights
            float _TagLineH;       // the text's line height in its own units

            struct appdata
            {
                float4 vertex : POSITION;   // xy: place in the tag; z: 0 bubble or text, 1 line (x: 0 object .. 1 tag, y: side)
                fixed4 color : COLOR;
                float2 uv : TEXCOORD0;      // the font atlas (x < 0: no texture)
                float2 slot : TEXCOORD1;    // the tag's slot in its row, and its row
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                fixed4 color : COLOR;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert (appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float2 t0 = float2((v.slot.x * 2.0 + 0.5) * _TagData_TexelSize.x, (v.slot.y + 0.5) * _TagData_TexelSize.y);
                float4 a = tex2Dlod(_TagData, float4(t0, 0, 0));
                float4 n = tex2Dlod(_TagData, float4(t0.x + _TagData_TexelSize.x, t0.y, 0, 0));
                o.color = v.color;
                o.color.a *= saturate(a.w);
                o.uv = v.uv;
                if (!(a.w > 0.0))
                {
                    o.pos = float4(2.0, 2.0, 2.0, 1.0);   // (hidden: outside the view)
                    return o;
                }
                float dist = max(distance(_WorldSpaceCameraPos, a.xyz), _ProjectionParams.y * 2.0);
                float height = dist * _TagHeight;
                float s = height / _TagLineH;
                float3 at = a.xyz + float3(0.4, 0.6, 0.0) * (n.w * s);
                float3 w;
                if (v.vertex.z < 0.5)
                {
                    float3 right = UNITY_MATRIX_V[0].xyz;
                    float3 up = UNITY_MATRIX_V[1].xyz;
                    w = at + (right * v.vertex.x + up * v.vertex.y) * s;
                }
                else
                {
                    float3 p = lerp(n.xyz, at, v.vertex.x);
                    float3 side = cross(at - n.xyz, _WorldSpaceCameraPos - p);
                    float l = length(side);
                    side = l > 1e-20 ? side / l : float3(0.0, 0.0, 0.0);
                    w = p + side * (v.vertex.y * 0.5 * _TagLineWidth * height);
                }
                o.pos = mul(UNITY_MATRIX_VP, float4(w, 1.0));
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                fixed4 c = i.color;
                if (i.uv.x >= 0.0) c.a *= tex2D(_MainTex, i.uv).a;   // (the font atlas is alpha only)
                return c;
            }
            ENDCG
        }
    }
}
