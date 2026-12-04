# Glass droplet textures: sources and licences

| File | What it is | Source / licence |
|---|---|---|
| `T_Glass_MicroDrops.png` | Fine rain droplets. R = droplet mask (from the opacity map), GB = surface slope derived from it, A = height. Downscaled to 1024 px and re-packed. | "Rain Droplet Texture" (others_0004), TextureCan, https://www.texturecan.com/details/155/ . **CC0** (public domain dedication); the page states the licence as CC0, no attribution required. Original download: others_0004_2k (opacity map used). |
| `T_Glass_DropAtlas.png` | 2x2 atlas of single drop shapes (round, oval, two teardrops). R = mask, GB = slope, A = height. | Generated procedurally for Xenoarch (own work, no third-party material). |
| `T_Glass_Streak.png` | Running-water rivulet with beads, tileable along the flow. R = mask, GB = slope, A = height. | Generated procedurally for Xenoarch (own work, no third-party material). |

All three are linear (sRGB off) data textures and are assigned by default on `Xenoarch/Glass` and on `M_Xenoarch_Glass_Outer` / `_Inner`.
Procedural drops stay in the shader as the fallback: set `Textured Drops` and `Micro Droplets Amount` to 0 (or clear the textures).