#!/bin/sh
# Fetches the Kerbal Space Program mods that the vehicles, launch pads and ships come from into external/, which git ignores, and converts them.
# Their art is not ours to pass on, so every clone does this for itself, and the game does not start before. Needs curl, git, unzip, Node and the .NET SDK,
# about 2.3 GB to download and some minutes to convert.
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
fetch new-glenn-standalone https://codeload.github.com/tylerraiz/New-Glenn-Standalone/zip/da08dd68a22beea9e7924a5c93de5cce22a3274d

spacedock launch-pads 1767 2.9.0
spacedock artemis 3098 1.4.0
spacedock sock 2176 1.1.8
spacedock redirect 1742 0.10.1
spacedock lc-39 2922 0.1.0
spacedock real-launch-sites 459 2.0

# Soyuz with its spacecraft, and the pit of its pad.
spacedock soyuz 2563 v1.0.1
spacedock kosmodrome 263 1.01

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

for part in vehicles pad-b falcon recovery falcon-pads blue-origin vulcan landspace soyuz artemis saturn shuttle shuttle-pad payloads; do

    echo "Converting $part."
    dotnet run --project tools/FullThrust.ModelGen -c Release -- $part

done
