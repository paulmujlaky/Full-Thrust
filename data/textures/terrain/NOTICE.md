# Terrain textures

Every texture set in this folder comes from [Poly Haven](https://polyhaven.com), or for Snow008A from [ambientCG](https://ambientcg.com), and is licensed CC0 (public domain).
Each folder is named after its Poly Haven asset id and holds JPG maps at 2k (ground sets) or 1k (aerial sets): `diff` (albedo),
`nor_gl` (OpenGL normal), `arm` (ambient occlusion, roughness, metalness) and `disp` (height).

- Earth ground: grass_ground, sandy_gravel_02, rock_ground_02, dense_sand, rock_face_03, snow_02
- Earth ground covers: brown_mud_leaves_01, forrest_sand_01 (fetch with `tools/Fetch-PolyHavenTextures.ps1`)
- Earth ground variants: mud_cracked_dry_riverbed_002, red_sand, rock_pitted_mossy, Snow008A, leafy_grass, and the covers forest_leaves_02, forrest_ground_01, dry_decay_leaves (not in the repository; `tools/fetch-mods.sh` fetches them)
- Earth aerial: aerial_grass_rock, dirt_aerial_02, dirt_aerial_03, aerial_beach_01, aerial_rocks_02, snow_field_aerial
- Moon ground: moon_01, moon_02, moon_04, rock_boulder_dry
- Moon broad: moon_meteor_01, moon_meteor_02
- Earth paving: asphalt_04, concrete_floor_worn_001 (not in the repository; `tools/fetch-mods.sh` fetches them)
