// The Voronoi region borders drawn ON TOP of the tile map, so the grid stays visible at full zoom (the region meshes proper lie behind the opaque tile quad).
// Same fan mesh data as Unlit/VoronoiCell (uv.y: 0 at the center, 1 along the edge; uv.z: distance from the center to the edge), but the line is a fixed
// number of screen PIXELS wide at every zoom and only the line is drawn: color = _Color, alpha = line coverage * _Opacity.
Shader "Unlit/VoronoiGridOverlay"
{
    Properties
    {
        _Color ("Line Color", Color) = (0.05, 0.05, 0.08, 1)
        _Opacity ("Opacity", Range(0, 1)) = 1
        _PixelWidth ("Line width (screen pixels)", Float) = 2
    }

    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" "IgnoreProjector" = "True" }
        Cull Off
        ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            fixed4 _Color;
            float _Opacity, _PixelWidth;

            struct appdata { float4 vertex : POSITION; float3 uv : TEXCOORD0; };
            struct v2f { float4 pos : SV_POSITION; float3 uv : TEXCOORD0; };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float distToEdge = (1.0 - i.uv.y) * i.uv.z;                 // world units from this pixel to the region's edge
                float perPixel = max(fwidth(distToEdge), 1e-6);              // world units per screen pixel
                float half = _PixelWidth * 0.5 * perPixel;                   // each region draws half of the line on its own side
                float edge = 1.0 - smoothstep(half - perPixel, half + perPixel * 0.5, distToEdge);
                return fixed4(_Color.rgb, edge * _Opacity * _Color.a);
            }
            ENDCG
        }
    }
}
