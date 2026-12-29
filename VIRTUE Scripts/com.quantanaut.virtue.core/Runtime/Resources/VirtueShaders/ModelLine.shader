// Model outlines and model lines: drawn as Sprites/Default draws a
// LineRenderer (its vertex colour times _Color, premultiplied alpha, no
// lighting or culling), cut away on one side of the cutaway plane while it is
// on (VirtueCore.Models.Cutaway; see ModelDiffuse). In Resources so builds
// include it.
Shader "Hidden/VIRTUE/ModelLine"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        // 1 only in an animated band's see-through step (EventMaterials)
        _ZWrite ("Write depth", Float) = 0
        // world units the band is pulled toward the camera (see vert)
        _LinePull ("Pull toward camera", Float) = 0.015
    }

    SubShader
    {
        Tags { "Queue"="Transparent" "IgnoreProjector"="True" "RenderType"="Transparent" "PreviewType"="Plane" }

        Cull Off
        Lighting Off
        ZWrite [_ZWrite]
        Blend One OneMinusSrcAlpha

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            fixed4 _Color;
            float _LinePull;
            float _VirtueCutOn;
            float4 _VirtueCutPlane;

            struct appdata
            {
                float4 vertex : POSITION;
                float4 color : COLOR;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                fixed4 color : COLOR;
                float2 uv : TEXCOORD0;
                float3 world : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert (appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                // Pull the band toward the camera by about one line width
                // (0.01 world units, ComponentMakerBase.lineThickness) so an
                // outline lying on its own part's surface wins the depth test
                // against that part's faces across its full width.
                float3 view = UnityObjectToViewPos(v.vertex);
                float dist = length(view);
                view *= 1.0 - min(_LinePull, 0.5 * dist) / max(dist, 1e-6);
                o.pos = mul(UNITY_MATRIX_P, float4(view, 1.0));
                o.world = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.color = v.color * _Color;
                o.uv = v.uv;
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                if (_VirtueCutOn > 0.5)
                    clip(dot(i.world, _VirtueCutPlane.xyz) + _VirtueCutPlane.w);
                fixed4 c = tex2D(_MainTex, i.uv) * i.color;
                c.rgb *= c.a;
                return c;
            }
            ENDCG
        }
    }
}
