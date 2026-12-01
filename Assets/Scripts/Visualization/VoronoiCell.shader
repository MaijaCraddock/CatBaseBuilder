// Unlit shader for one Voronoi cell: a flat color with the cell's perimeter drawn on top.
// The color is per renderer (_Color, set through a MaterialPropertyBlock), so every cell can share this one material.
//
// The mesh is a fan of triangles (center, edge start, edge end) and carries per vertex:
//   TEXCOORD0 (unused, edgeT, edgeDist)   edgeT: 0 at the fan's center, 1 along the cell's edge
//                                          edgeDist: distance from the center to that edge, in world units
// edgeT is linear across the triangle, so (1 - edgeT) * edgeDist is the true distance from a pixel to the edge.
// Each cell draws half of the line on its own side, so a border shared by two cells comes out at the full width.
Shader "Unlit/VoronoiCell"
{
    Properties
    {
        _Color     ("Cell Color", Color) = (1, 1, 1, 1)
        _PlateColor ("Tectonic Plate Color", Color) = (0.5, 0.5, 0.5, 1)
        _BoundaryColor ("Tectonic Boundary Color", Color) = (0.8, 0.8, 0.8, 1)
        _CrustColor ("Crust Color", Color) = (0.5, 0.5, 0.5, 1)
        _HeightColor ("Height Color", Color) = (0.5, 0.5, 0.5, 1)
        _TileColor ("Tile Layer Color", Color) = (0.5, 0.5, 0.5, 1)
        [KeywordEnum(Voronoi, Tectonic, Boundaries, Crust, Heightmap, Tiles)] _Mode ("View Mode", Float) = 0
        _EdgeColor ("Perimeter Color", Color) = (0.05, 0.05, 0.08, 1)
        _EdgeWidth ("Perimeter Width (world units)", Float) = 0.06
        _EdgeFade ("Perimeter Visibility (0 = no outline, 1 = full)", Range(0, 1)) = 1
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" }
        Cull Off

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            fixed4 _Color;
            fixed4 _PlateColor;
            fixed4 _BoundaryColor;
            fixed4 _CrustColor;
            fixed4 _HeightColor;
            fixed4 _TileColor;
            fixed4 _EdgeColor;
            float  _EdgeWidth;
            float  _EdgeFade;      // multiplies the outline: the tile map fades it in and out with the zoom
            // 0 = Voronoi (_Color), 1 = Tectonic plates (_PlateColor), 2 = Boundaries (_BoundaryColor), 3 = Crust (_CrustColor), 4 = Heightmap (_HeightColor),
            // 5 = Tiles (_TileColor: the region's dominant value of the shown tile layer, seen when the tile map is zoomed far out)
            float  _Mode;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 uv     : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 uv  : TEXCOORD0;
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv  = v.uv;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float distToEdge = (1.0 - i.uv.y) * i.uv.z;
                float aa = max(fwidth(distToEdge), 1e-5);
                float edge = (1.0 - smoothstep(_EdgeWidth * 0.5 - aa, _EdgeWidth * 0.5 + aa, distToEdge)) * _EdgeFade;
                fixed3 baseColor = _Color.rgb;
                if (_Mode > 4.5)      baseColor = _TileColor.rgb;
                else if (_Mode > 3.5) baseColor = _HeightColor.rgb;
                else if (_Mode > 2.5) baseColor = _CrustColor.rgb;
                else if (_Mode > 1.5) baseColor = _BoundaryColor.rgb;
                else if (_Mode > 0.5) baseColor = _PlateColor.rgb;
                return fixed4(lerp(baseColor, _EdgeColor.rgb, edge), 1);
            }
            ENDCG
        }
    }
}
