// Draws the tile map texture with a level of detail that follows the zoom.
//
// The texture has a custom mip chain (built in TileMap.BuildMips): every coarser level pools 2x2 blocks of the one below, taking
// the most common category (or the mean for continuous layers), so a coarse level is still a faithful, if blockier, map.
//
// The level is chosen from how many screen pixels a tile covers. Full detail holds down to _LodFullDetailPPT pixels per
// tile, and from there each halving of the zoom steps _LodMipsPerHalving levels down (more than one level per halving, so the
// whole world view is already aggregated). The two nearest levels are blended, so there is no popping between levels.
// Between _TileFadeStart and _TileFadeEnd the quad fades out and the Voronoi region meshes underneath show through, flat
// colored. (The outlines of those meshes are faded in separately, further out, by TileMap.Update through the region
// material's _EdgeFade.) Faint grid lines fade in when the tiles are big enough on screen.
// Resources are letters: _FeatureTex holds per tile the feature id (r) and the amount level (g: 0 none / depleted, about 0.5 low,
// 1 high). Close up, a letter in the resource's color is drawn over the terrain color, lowercase for a low amount and uppercase for
// a high one, from the glyph atlas _GlyphAtlas (see TileGlyphs). The arrays are indexed by feature id; id + 128 is the uppercase slot.
Shader "Unlit/TileMap"
{
    Properties
    {
        _MainTex ("Tiles", 2D) = "white" {}
        _Resolution ("Tiles per side", Float) = 1028
        _MaxLod ("Last mip level", Float) = 10
        _LodFullDetailPPT ("Full detail down to (pixels per tile)", Float) = 8
        _LodMipsPerHalving ("Mip levels per halving of the zoom", Float) = 1.5
        _TileFadeStart ("Tiles start to fade into regions at level", Float) = 2.5
        _TileFadeEnd ("Tiles are gone at level", Float) = 3.5
        _GridFadeStart ("Grid starts to show (pixels per tile)", Float) = 6
        _GridFadeFull ("Grid fully shown (pixels per tile)", Float) = 12
        _GridColor ("Grid color", Color) = (0, 0, 0, 0.35)
        _FeatureTex ("Feature id and amount level per tile", 2D) = "black" {}
        _GlyphAtlas ("Glyph atlas", 2D) = "black" {}
        _GlyphOn ("Letters on (0 / 1)", Float) = 0
        _GlyphCoverageRed ("Atlas coverage is in red", Float) = 0
        _GlyphFadeStart ("Letters start to show (pixels per tile)", Float) = 8
        _GlyphFadeFull ("Letters fully shown (pixels per tile)", Float) = 14
        _FogTex ("Fog per tile (255 = fog)", 2D) = "black" {}
        _FogColor ("Fog color", Color) = (0.5, 0.5, 0.53, 1)
        _FogOn ("Fog on (0 / 1)", Float) = 0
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
            #pragma target 3.0
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float _Resolution, _MaxLod;
            float _LodFullDetailPPT, _LodMipsPerHalving, _TileFadeStart, _TileFadeEnd;
            float _GridFadeStart, _GridFadeFull;
            fixed4 _GridColor;
            sampler2D _FeatureTex, _GlyphAtlas, _FogTex;
            fixed4 _FogColor;
            float _FogOn;
            float _GlyphOn, _GlyphCoverageRed, _GlyphFadeStart, _GlyphFadeFull;
            float4 _GlyphRect[256];                                  // xy = glyph bottom left in the atlas, zw = step along x
            float4 _GlyphUp[256];                                    // xy = step along y, z = aspect (width / height)
            float4 _GlyphColor[128];

            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; };
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float2 tileUV = i.uv * _Resolution;                       // position in tiles
                float2 d = fwidth(tileUV);                                // tiles per screen pixel, along x and y
                float tilesPerPixel = max(max(d.x, d.y), 1e-5);
                float pixelsPerTile = 1.0 / tilesPerPixel;

                // level of detail: 0 while the tiles are at least _LodFullDetailPPT pixels, then _LodMipsPerHalving per halving
                float lod = clamp(log2(_LodFullDetailPPT * tilesPerPixel) * _LodMipsPerHalving, 0.0, _MaxLod);
                float lodLow = floor(lod);
                float lodHigh = min(lodLow + 1.0, _MaxLod);
                fixed4 c = lerp(tex2Dlod(_MainTex, float4(i.uv, 0, lodLow)),
                                tex2Dlod(_MainTex, float4(i.uv, 0, lodHigh)), lod - lodLow);

                // the resource letter of this tile, over the terrain color (only close up: it needs several pixels per tile)
                float glyphFade = smoothstep(_GlyphFadeStart, _GlyphFadeFull, pixelsPerTile) * _GlyphOn;
                if (glyphFade > 0.0)
                {
                    float2 tileIndex = floor(tileUV);
                    float2 fuv = (tileIndex + 0.5) / _Resolution;
                    float4 f = tex2Dlod(_FeatureTex, float4(fuv, 0, 0));
                    int id = (int)floor(f.r * 255.0 + 0.5);
                    if (id > 0 && id < 128 && f.g > 0.25)
                    {
                        int slot = id + (f.g > 0.75 ? 128 : 0);
                        float aspect = max(_GlyphUp[slot].z, 0.05);
                        float2 size = aspect >= 1.0 ? float2(0.8, 0.8 / aspect) : float2(0.8 * aspect, 0.8);
                        float2 local = (frac(tileUV) - 0.5) / size + 0.5;
                        if (all(local >= 0.0) && all(local <= 1.0) && _GlyphUp[slot].z > 0.0)
                        {
                            float2 guv = _GlyphRect[slot].xy + local.x * _GlyphRect[slot].zw + local.y * _GlyphUp[slot].xy;
                            float4 g = tex2Dlod(_GlyphAtlas, float4(guv, 0, 0));
                            float coverage = _GlyphCoverageRed > 0.5 ? g.r : g.a;
                            c.rgb = lerp(c.rgb, _GlyphColor[id].rgb, saturate(coverage * 1.4) * glyphFade);
                        }
                    }
                }

                // grid lines on the tile edges, one pixel wide, only when the tiles are big on screen
                float gridFade = smoothstep(_GridFadeStart, _GridFadeFull, pixelsPerTile);
                float2 edgePixels = (0.5 - abs(frac(tileUV) - 0.5)) / max(d, 1e-5);     // distance in pixels to the nearest tile edge
                float gridLine = 1.0 - saturate(min(edgePixels.x, edgePixels.y));
                c.rgb = lerp(c.rgb, _GridColor.rgb, gridLine * _GridColor.a * gridFade);

                // fog of war: the fog texture follows the same mip levels as the map, so a coarse level is the share of fog in the block
                if (_FogOn > 0.5)
                {
                    float fog = lerp(tex2Dlod(_FogTex, float4(i.uv, 0, lodLow)).r, tex2Dlod(_FogTex, float4(i.uv, 0, lodHigh)).r, lod - lodLow);
                    c.rgb = lerp(c.rgb, _FogColor.rgb, fog);
                }

                // fade out to the region meshes behind
                c.a = 1.0 - smoothstep(_TileFadeStart, _TileFadeEnd, lod);
                return c;
            }
            ENDCG
        }
    }
}
