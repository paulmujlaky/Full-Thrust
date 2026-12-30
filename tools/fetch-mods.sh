#!/bin/sh
# Fetches the Kerbal Space Program mods that the vehicles, launch pads and ships come from into external/, which git ignores, and converts them.
# Their art is not ours to pass on, so every clone does this for itself, and the game does not start before. Needs curl, git, unzip, Node and the .NET SDK,
# about 2.5 GB to download and some minutes to convert.
set -e

cd "$(dirname "$0")/.."

fetch() {

    # fetch <folder> <address>
    if [ -d "external/$1" ]; then

        echo "external/$1 is there already."

        return

    fi

    # Unpacked beside its place first, so a broken download is not taken for a whole one.
    rm -rf "external/$1.part"
    mkdir -p "external/$1.part"
    curl -fSL -o "external/$1.zip" "$2"
    unzip -q "external/$1.zip" -d "external/$1.part"
    mv "external/$1.part" "external/$1"
    rm "external/$1.zip"

}

spacedock() {

    # spacedock <folder> <mod> <version>
    fetch "$1" "https://spacedock.info/mod/$2/x/download/$3"

}

spacedock sep 2959 v3.4.0
spacedock f3s-gse 4025 Version%202.1%20-%20Collider%20Fix
spacedock tundra 223 7.2.0
spacedock kre 841 2.9.3
spacedock landing-zones 2941 3.00
spacedock kk 269 6.5
spacedock tundra-space-center 1831 2.0.2
spacedock launch-towers 626 1.7.3
spacedock berd 4103 1.0
spacedock gravity-issue 3895 1.0.1
spacedock new-shepard 2181 1.2

spacedock launch-pads 1767 2.9.0
spacedock artemis 3098 1.4.0
spacedock sock 2176 1.1.8
spacedock redirect 1742 0.10.1
spacedock lc-39 2922 0.1.0
spacedock real-launch-sites 459 2.0

# Soyuz with its spacecraft, and the pit of its pad.
spacedock soyuz 2563 v1.0.1
spacedock kosmodrome 263 1.01

# Starbase: its bays, the stands of its test site and of its transporters, and its first pad.
spacedock starbase-parts 2942 v3.1
spacedock test-stands 3796 "0.4%20(Beta)"
spacedock transport-stands 3404 0.1
fetch starbase-things https://github.com/BlackDinosShadows/THINGS/archive/0d4e4928d712ddefa9915aa12e4f3145e0fd5f12.zip

# Discovery as the Smithsonian scanned it.
fetch discovery-scan "https://3d-api.si.edu/content/document/3d_package:d8c636ce-4ebc-11ea-b77f-2e728ce88125/resources/SShuttle_Exterior-Medium_resolution.zip"

# One model of a mod that is hundreds of megabytes whole.
if [ ! -f external/cape-canaveral/LC_39_69_Deflector.mu ]; then

    mkdir -p external/cape-canaveral
    curl -fSL -o external/cape-canaveral/LC_39_69_Deflector.mu "https://raw.githubusercontent.com/Katniss218/KatnisssCapeCanaveral/15d29970db810ae74e3b7cf1b1e06b81d3e6f2df/GameData/KatnisssCapeCanaveral/Assets/LC_39_69_Deflector.mu"

fi

# NASA packs its launcher in a way that the converter does not read.
if [ ! -f external/mobile-launcher/launcher.glb ]; then

    mkdir -p external/mobile-launcher
    curl -fSL -o external/mobile-launcher/packed.glb "https://assets.science.nasa.gov/content/dam/science/cds/3d/resources/model/mobile-launcher/Mobile%20Launcher%20(assembled).glb"
    npx --yes @gltf-transform/cli@4 png --formats "*" external/mobile-launcher/packed.glb external/mobile-launcher/launcher.glb
    rm external/mobile-launcher/packed.glb

fi

# What the Shuttle carries and visits, packed the same way.
nasa() {

    # nasa <name> <address>
    if [ ! -f "external/nasa-3d/$1.glb" ]; then

        mkdir -p external/nasa-3d
        curl -fSL -o "external/nasa-3d/$1.packed.glb" "$2"
        npx --yes @gltf-transform/cli@4 png --formats "*" "external/nasa-3d/$1.packed.glb" "external/nasa-3d/$1.part.glb"
        mv "external/nasa-3d/$1.part.glb" "external/nasa-3d/$1.glb"
        rm "external/nasa-3d/$1.packed.glb"

    fi

}

models="https://raw.githubusercontent.com/nasa/NASA-3D-Resources/11ebb4ee043715aefbba6aeec8a61746fad67fa7/3D%20Models"

nasa iss "$models/International%20Space%20Station%20(ISS)%20(D)%20(IGOAL)/International%20Space%20Station%20(ISS).glb"
nasa hubble-a "$models/Hubble%20Space%20Telescope%20(A)/Hubble%20Space%20Telescope%20(A).glb"
nasa hubble-c "https://assets.science.nasa.gov/content/dam/science/psd/solar/2023/09/h/Hubble.glb"
nasa tdrs-b "$models/Tracking%20and%20Data%20Relay%20Satellites%20(TDRS)%20(B)/Tracking%20and%20Data%20Relay%20Satellites%20(TDRS)%20(B).glb"
nasa gro "$models/Gamma%20Ray%20Observatory/Gamma%20Ray%20Observatory.glb"
nasa chandra "$models/Chandra%20X-ray%20Observatory/Chandra%20X-ray%20Observatory.glb"

# The Inertial Upper Stage alone.
if [ ! -d external/bdb-ius ]; then

    rm -rf external/bdb-ius.part
    mkdir -p external/bdb-ius.part

    for file in .dds _NRM.dds _Emit.dds _Orbus21.mu _Interstage.mu _Orbus6.mu _Avionics.mu; do

        curl -fSL -o "external/bdb-ius.part/bluedog_IUS$file" "https://raw.githubusercontent.com/CobaltWolf/Bluedog-Design-Bureau/d1065e99e89a205c60b848b08d80ec105e66c25b/Gamedata/Bluedog_DB/Parts/Solids/IUS/bluedog_IUS$file"

    done

    mv external/bdb-ius.part external/bdb-ius

fi

# All of it would be gigabytes; only the Saturn and Apollo parts are used.
if [ ! -d external/bdb ]; then

    rm -rf external/bdb.part
    git clone --filter=blob:none --no-checkout https://github.com/CobaltWolf/Bluedog-Design-Bureau.git external/bdb.part
    git -C external/bdb.part sparse-checkout set Gamedata/Bluedog_DB/Parts/Apollo Gamedata/Bluedog_DB/Parts/Saturn
    git -C external/bdb.part checkout d1065e99e89a205c60b848b08d80ec105e66c25b
    mv external/bdb.part external/bdb

fi

# Single files of mods that are hundreds of megabytes whole.
pick() {

    # pick <folder> <address of theirs> <file>...
    if [ -d "external/$1" ]; then

        echo "external/$1 is there already."

        return

    fi

    folder=$1
    from=$2
    shift 2

    rm -rf "external/$folder.part"
    mkdir -p "external/$folder.part"

    for file in "$@"; do

        curl -fSL --retry 5 -o "external/$folder.part/$(basename "$file")" "$from/$file"

    done

    mv "external/$folder.part" "external/$folder"

}

# Vulcan with its boosters, and the engine of its upper stage.
pick kods https://raw.githubusercontent.com/nolifejordan/Kiwi-Orbital-Designs-Systems/446820afaf297511550794f55fc6d16a2e765edb/KODS/Parts/Vulcan \
    BE4.mu CentaurVMount.mu CentaurVTank.mu VulcanCoreTank.mu VulcanEngineMount.mu VulcanFairing.mu VulcanInterstage.mu VulcanPayloadAdapter.mu bluedog_AtlasV_GEM63.mu bluedog_AtlasV_SRMDecoupler.mu \
    GlenngineDiff.dds GlenngineNRM.dds CentaurVdiff.dds CentaurVNRM.dds CentaurVMountDiff.dds CentaurVMountNRM.dds \
    VulcanConeDiff.dds VulcanConeNRM.dds VulcanFairingDiff.dds VulcanFairingNRM.dds VulcanInterstageDiff.dds VulcanInterstageNRM.dds VulcanTankDiff.dds VulcanTankNRM.dds VulcanTextureDiff.dds Vulcannrm.dds \
    bluedog_AtlasV_solids.dds bluedog_AtlasV_solids_NRM.dds

pick bdb-rl10 https://raw.githubusercontent.com/CobaltWolf/Bluedog-Design-Bureau/d1065e99e89a205c60b848b08d80ec105e66c25b/Gamedata/Bluedog_DB/Parts/Centaur \
    RL10ExtraNozzles.mu bluedog_CentaurD_RL10.mu bluedog_Centaur_RL10.dds bluedog_Centaur_RL10_NRM.dds bluedog_Centaur_RL10_Emit.dds

# Zhuque-3, and its tower, launch table and works at Jiuquan.
pick mka https://raw.githubusercontent.com/Kari1407/Middle-Kingdom-Aerospace/02f02c21f37b3b86b33e251f017079c8dd227d76/GameData/MiddleKingdomAerospace/Assets/ZQ3 \
    MKA_TQ12A.mu MKA_ZQ3_AFT.mu MKA_ZQ3_CORE.mu MKA_ZQ3_FAIRING.mu MKA_ZQ3_GridFin.mu MKA_ZQ3_Interstage.mu MKA_ZQ3_LEG.mu MKA_ZQ3_Strake.mu MKA_ZQ3_TQ15A.mu MKA_ZQ3_UPPER.mu \
    MKA_MKA_ZQ3_1_BASE.dds MKA_MKA_ZQ3_1_MASK.dds MKA_MKA_ZQ3_1_NRM.dds MKA_MKA_ZQ3_2_BASE.dds MKA_MKA_ZQ3_2_MASK.dds MKA_MKA_ZQ3_2_NRM.dds \
    MKA_MKA_ZQ3_3_BASE.dds MKA_MKA_ZQ3_3_MASK.dds MKA_MKA_ZQ3_3_NRM.dds MKA_MKA_ZQ3_4_BASE.dds MKA_MKA_ZQ3_4_MASK.dds MKA_MKA_ZQ3_4_NRM.dds \
    MKA_TQ-12A_BASE.dds MKA_TQ-12A_MASK.dds MKA_TQ-12A_NRM.dds MKA_TQ-15A_BASE.dds MKA_TQ-15A_MASK.dds MKA_TQ-15A_NRM.dds

pick jiuquan https://raw.githubusercontent.com/Jacky-2233/Jiuquan-HD/fa11ea4c31bc3bb4fa05f2740630abdce286383f/GameData \
    JiuquanVAB/ZQ3/JQK_ZQ3Tower.mu JiuquanVAB/ZQ3/JQVABZQ3.mu JiuquanVAB/ZQ3/Landspace_Jiuquan_Launch_Tower.dds JiuquanVAB/ZQ3/Landspace_Jiuquan_Launch_Tower_Norm.dds \
    JiuquanVAB/ZQ3/Zhuque3_Launch_Pad.dds JiuquanVAB/ZQ3/Zhuque3_Launch_Pad_Norm.dds JiuquanCommercial/JQC_LandSpace.mu JiuquanCommercial/JQC_Enamel.png

# The Vehicle Assembly Building, of the mod the deflector is from.
pick vab https://raw.githubusercontent.com/Katniss218/KatnisssCapeCanaveral/15d29970db810ae74e3b7cf1b1e06b81d3e6f2df/GameData/KatnisssCapeCanaveral \
    VAB1.mu VAB.dds VAB_NRM.dds

# Where roads, aprons, buildings and tanks stand round the launch sites, from OpenStreetMap (ODbL).
map() {

    # map <name> <south,west,north,east>
    if [ -f "external/osm/$1.json" ]; then

        echo "external/osm/$1.json is there already."

        return

    fi

    mkdir -p external/osm
    curl -fsS --retry 5 --retry-all-errors --retry-delay 20 --max-time 200 -A "full-thrust-fetch" -o "external/osm/$1.part" https://overpass-api.de/api/interpreter --data-urlencode "data=[out:json][timeout:180];(
        way[building]($2);relation[building]($2);way[\"building:part\"]($2);
        nwr[man_made~\"^(storage_tank|tower|mast|water_tower|lighthouse|chimney|silo)\$\"]($2);
        way[highway]($2);way[aeroway]($2);way[landuse]($2);way[amenity=parking]($2);way[railway=rail]($2);
        );out body geom;"
    mv "external/osm/$1.part" "external/osm/$1.json"

}

map cape 28.40,-80.74,28.66,-80.50
map vandenberg 34.60,-120.66,34.66,-120.58
map baikonur 45.96,63.50,46.03,63.62
map jiuquan 41.05,100.44,41.13,100.56
map van-horn 31.38,-104.80,31.48,-104.72
map starbase 25.93,-97.29,26.02,-97.13

# Coasts and borders for the map of launch sites, from Natural Earth (public domain).
for lines in coastline lakes admin_0_boundary_lines_land admin_1_states_provinces_lines; do

    if [ ! -f "data/maps/ne_50m_$lines.geojson" ]; then

        mkdir -p data/maps
        curl -fSL --retry 5 -A "full-thrust-fetch" -o "data/maps/$lines.part" "https://raw.githubusercontent.com/nvkelso/natural-earth-vector/v5.1.2/geojson/ne_50m_$lines.geojson"
        mv "data/maps/$lines.part" "data/maps/ne_50m_$lines.geojson"

    fi

done

# Walls, roofs, decks and paving, from Poly Haven (CC0).
textures() {

    # textures <folder> <id,id,...>
    powershell -NoProfile -ExecutionPolicy Bypass -Command "& tools/Fetch-PolyHavenTextures.ps1 -Id $2 -Resolution 2k -Output $1"

}

textures data/models/polyhaven asphalt_02,asphalt_04,bitumen,blue_metal_plate,box_profile_metal_sheet,concrete_floor_worn_001,concrete_layers_02,concrete_wall_008,corrugated_iron_03,exterior_wall_cladding_03,grey_roof_01,metal_plate,painted_metal_shutter,smooth_concrete_floor,white_stucco_02
textures data/textures/terrain asphalt_04,concrete_floor_worn_001,mud_cracked_dry_riverbed_002,red_sand,rock_pitted_mossy,forest_leaves_02,forrest_ground_01,dry_decay_leaves,leafy_grass

# Fallen leaves and wind-stepped snow, from ambientCG (CC0).
for set in LeafSet019 LeafSet028 LeafSet030 Snow008A; do

    fetch "ambientcg/$set" "https://ambientcg.com/get?file=${set}_2K-JPG.zip"

done

mkdir -p data/textures/terrain/Snow008A

for map in Color AmbientOcclusion Displacement NormalGL Roughness; do

    cp "external/ambientcg/Snow008A/Snow008A_2K-JPG_$map.jpg" data/textures/terrain/Snow008A/

done

# Young conifers, desert shrubs and moss, from Poly Haven (CC0).
powershell -NoProfile -ExecutionPolicy Bypass -Command "& tools/Fetch-PolyHaven.ps1 -Id fir_sapling_medium,fir_sapling,searsia_lucida,wild_rooibos_bush,moss_01"

for part in mesa hoodoo ledge slab block pebble leaf-litter needle-litter moss-cushion sage thicket rooibos young-spruce spruce-seedling; do

    dotnet run --project tools/FullThrust.ModelGen -c Release -- build data/models/recipes-scatter.json "scatter/$part-"

done

# Sheeting, glazing and tank skins, from ambientCG (CC0).
for set in CorrugatedSteel007A Facade006 Styrofoam004 Metal009 Metal041A Fabric004; do

    fetch "ambientcg/$set" "https://ambientcg.com/get?file=${set}_2K-JPG.zip"

done

# The walls of single buildings are photographs: NASA's, and two from Wikimedia Commons (CC BY-SA 4.0). recipes-grounds.json has their corners in pixels, so the size matters.
photo() {

    # photo <name> <address>
    if [ -f "external/photos/$1.jpg" ]; then

        echo "external/photos/$1.jpg is there already."

        return

    fi

    mkdir -p external/photos
    curl -fSL --retry 3 -A "full-thrust-fetch" -o "external/photos/$1.part" "$2"
    mv "external/photos/$1.part" "external/photos/$1.jpg"

}

nasa=https://images-assets.nasa.gov/image
commons="https://commons.wikimedia.org/w/index.php?title=Special:Redirect/file"

photo KSC-20210717-PH-BOE01_0003 "$nasa/KSC-20210717-PH-BOE01_0003/KSC-20210717-PH-BOE01_0003~orig.jpg"
photo NHQ202204030007 "$nasa/NHQ202204030007/NHQ202204030007~orig.jpg"
photo SpaceX_Hangar "$commons/SpaceX%20Hangar.jpg&width=3840"
photo Blue_Origin_Works "$commons/Blue%20Origin%20Canaveral%20Rocket%20Factory%20-%20Sadik%20Hakan%20Guris%20-%202017.jpg&width=3840"

for part in vehicles pad-b falcon recovery falcon-pads blue-origin vulcan landspace soyuz artemis saturn shuttle shuttle-pad payloads starbase; do

    echo "Converting $part."
    dotnet run --project tools/FullThrust.ModelGen -c Release -- $part

done

# The buildings, roads and trenches stand on the ground that fetch-terrain.sh bakes; without it, that script makes them at its end.
if [ -f data/terrain/earth.relief ]; then

    dotnet run --project tools/FullThrust.ModelGen -c Release -- grounds

fi
