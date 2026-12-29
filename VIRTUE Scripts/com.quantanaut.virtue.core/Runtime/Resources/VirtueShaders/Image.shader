// Image objects (ImageFiles): the picture as it is, unlit, from both sides,
// times _Color (its alpha fades it); the picture's own see-through parts
// stay see-through (premultiplied alpha). Depth is written only when
// _ZWrite is 1 (a solid picture, or in a draw order band: EventMaterials),
// and never where the picture is clear, so a clear part hides nothing.
// Cut away like ModelDiffuse while the cutaway is on, if _Cut is 1 (static
// objects; animated objects aren't cut). In Resources so builds include it.
Shader "Hidden/VIRTUE/Image"
{
    Properties
    {
        _MainTex ("Picture", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _ZWrite ("Write depth", Float) = 0
        _Cut ("Cut away", Float) = 0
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
            float4 _MainTex_ST;
            float _Cut;
            float _VirtueCutOn;
            float4 _VirtueCutPlane;

            UNITY_INSTANCING_BUFFER_START(Props)
                UNITY_DEFINE_INSTANCED_PROP(fixed4, _Color)
            UNITY_INSTANCING_BUFFER_END(Props)

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 world : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert (appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_TRANSFER_INSTANCE_ID(v, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.world = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                if (_Cut > 0.5 && _VirtueCutOn > 0.5)
                    clip(dot(i.world, _VirtueCutPlane.xyz) + _VirtueCutPlane.w);
                fixed4 c = tex2D(_MainTex, i.uv) * UNITY_ACCESS_INSTANCED_PROP(Props, _Color);
                // (a clear part: nothing drawn, no depth written)
                clip(c.a - 0.004);
                c.rgb *= c.a;
                return c;
            }
            ENDCG
        }
    }
}
