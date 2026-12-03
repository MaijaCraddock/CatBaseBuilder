// Draws many font glyphs from the glyph atlas (TileGlyphs.Atlas) in one mesh: the robots (RobotRenderer) and the fog of war labels (FogLabelRenderer).
// Each quad carries its atlas uvs and a color (tinted by the glyph's coverage). With _ScreenSpace = 1 the second uv set is an offset in screen pixels
// added to the vertex position after projection, so a label always has the same size on screen whatever the zoom, with no per frame work on the CPU.
Shader "Unlit/GlyphBatch"
{
    Properties
    {
        _MainTex ("Glyph atlas", 2D) = "black" {}
        _CoverageRed ("Coverage is in red", Float) = 0
        _ScreenSpace ("Offsets are screen pixels", Float) = 0
    }

    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" "IgnoreProjector" = "True" }
        Blend SrcAlpha OneMinusSrcAlpha
        ZWrite Off
        Cull Off

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float _CoverageRed, _ScreenSpace;

            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; float2 offset : TEXCOORD1; float4 color : COLOR; };
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float4 color : COLOR; };

            v2f vert(appdata v)
            {
                v2f o;
                float4 clip = UnityObjectToClipPos(v.vertex);
                // _ProjectionParams.x is -1 when the camera renders into a flipped target (render texture, MSAA resolve), so the y offset follows it
                if (_ScreenSpace > 0.5) clip.xy += v.offset * float2(1.0, _ProjectionParams.x) * (2.0 / _ScreenParams.xy) * clip.w;
                o.pos = clip;
                o.uv = v.uv;
                o.color = v.color;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                fixed4 t = tex2D(_MainTex, i.uv);
                float coverage = _CoverageRed > 0.5 ? t.r : t.a;
                return fixed4(i.color.rgb, i.color.a * saturate(coverage * 1.4));
            }
            ENDCG
        }
    }
}
