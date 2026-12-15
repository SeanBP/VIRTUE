// Clears the depth buffer (to the far plane) without touching colour: one
// screen-filling quad, drawn just before the events, so model geometry
// (including FBX models that write depth) can never hide an event object.
// See VirtueCore.Shared.EventMaterials.
Shader "Hidden/VIRTUE/DepthReset"
{
    SubShader
    {
        Tags { "Queue"="Transparent" "IgnoreProjector"="True" "RenderType"="Transparent" }

        Pass
        {
            ZTest Always
            ZWrite On
            ColorMask 0
            Cull Off

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"

            struct appdata
            {
                float4 vertex : POSITION;   // the quad's corners, -1..1
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            struct fragOut
            {
                fixed4 color : SV_Target;
                float depth : SV_Depth;
            };

            v2f vert (appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                // Straight to clip space, covering the whole view.
                o.pos = float4(v.vertex.xy, 0.5, 1.0);
                return o;
            }

            fragOut frag (v2f i)
            {
                fragOut o;
                o.color = 0;
            #if defined(UNITY_REVERSED_Z)
                o.depth = 0.0;   // far, with reversed depth (D3D11, Vulkan, Metal)
            #else
                o.depth = 1.0;   // far (OpenGL)
            #endif
                return o;
            }
            ENDCG
        }
    }
}
