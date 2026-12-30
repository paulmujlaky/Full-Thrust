param(
    # Poly Haven model ids (CC0) used as scatter and launch site sources; see data/models/scatter/NOTICE.md and data/models/site/NOTICE.md.
    [string[]]$Id = @(
        'flood_lights', 'concrete_road_barrier', 'utility_box_01', 'portable_generator', 'propane_tank', 'Barrel_01',
        'boulder_01', 'rock_07', 'rock_09', 'stone_01', 'rock_moss_set_01', 'rock_moss_set_02', 'namaqualand_boulder_02', 'namaqualand_boulder_05',
        'moon_rock_01', 'moon_rock_02', 'moon_rock_03', 'moon_rock_04', 'moon_rock_05', 'moon_rock_06', 'moon_rock_07',
        'dead_tree_trunk', 'tree_stump_01', 'tree_stump_02', 'dry_branches_medium_01', 'bark_debris_01',
        'fern_02', 'shrub_02', 'shrub_03', 'shrub_04', 'weed_plant_02',
        'searsia_lucida', 'wild_rooibos_bush', 'fir_sapling', 'fir_sapling_medium',
        'pine_tree_01', 'pine_sapling_medium', 'fir_tree_01', 'island_tree_01', 'tree_small_02', 'grass_medium_01', 'grass_medium_02',
        'metal_tool_chest', 'tool_cart', 'portable_welding_cart', 'hand_truck', 'steel_frame_shelves_01', 'wooden_crate_01'
    ),
    [ValidateSet('1k', '2k')]
    [string]$Resolution = '1k',
    [string]$Output = (Join-Path (Split-Path $PSScriptRoot) 'data/models/polyhaven')
)

$ErrorActionPreference = 'Stop'
$headers = @{ 'User-Agent' = 'asset-fetch' }

foreach ($name in $Id) {

    $folder = Join-Path $Output $name
    $files = Invoke-RestMethod -Uri "https://api.polyhaven.com/files/$name" -Headers $headers
    $gltf = $files.gltf.$Resolution.gltf

    if ($null -eq $gltf) {

        Write-Warning "$name has no $Resolution glTF; skipped"
        continue

    }

    New-Item -ItemType Directory -Force $folder | Out-Null

    $downloads = @(@{ Url = $gltf.url; Path = Split-Path $gltf.url -Leaf })

    foreach ($include in $gltf.include.PSObject.Properties) {

        $downloads += @{ Url = $include.Value.url; Path = $include.Name }

    }

    # The glTF points at the JPEG diffuse alone, so cut-out plants need their coverage map fetched beside it.
    $alpha = $files.Alpha.$Resolution.png

    if ($null -ne $alpha) {

        $downloads += @{ Url = $alpha.url; Path = 'textures/' + (Split-Path $alpha.url -Leaf) }

    }

    foreach ($download in $downloads) {

        $target = Join-Path $folder $download.Path

        if (Test-Path $target) {

            continue

        }

        New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
        Invoke-WebRequest -Uri $download.Url -Headers $headers -OutFile $target

    }

    Write-Host "$name ready"

}
