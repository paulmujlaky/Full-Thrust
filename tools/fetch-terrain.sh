#!/bin/sh
# Downloads the measurements the Earth's and the Moon's ground is made from and bakes them into data/terrain, which git ignores. The game needs it once.
# Needs curl, the .NET SDK, about 16 GB of free memory and some two hours. Around 25 GB pass through, but no more than about 8 GB are ever kept in external/terrain at a time; 4.6 GB stay in data/terrain.
# Broken off, it carries on where it stopped, and what is already baked it leaves alone. Pass --clean to delete the downloads afterwards.
# The numbered packs in data/terrain are single ranges and places in finer detail, 1.3 GB in all: any of them can be deleted.
set -e

cd "$(dirname "$0")/.."
mkdir -p external/terrain/moon data/terrain

fetch() {

    # fetch <file> <address> [first-last byte]
    if [ -f "external/terrain/$1" ]; then

        return

    fi

    # Saved beside its place first, so a broken download is not taken for a whole one.
    curl -fsSL --retry 5 ${3:+-r "$3"} -o "external/terrain/$1.part" "$2"
    mv "external/terrain/$1.part" "external/terrain/$1"
    echo "external/terrain/$1 is here."

}

pieces() {

    # pieces <file> <address> <bytes>: one big file in eight parts at once, from a server that is slow with each.
    if [ -f "external/terrain/$1" ]; then

        return

    fi

    part=$(($3 / 8))

    for i in 0 1 2 3 4 5 6 7; do

        fetch "$1-$i" "$2" $((i * part))-$((i == 7 ? $3 - 1 : (i + 1) * part - 1)) &

    done

    wait

    # Joined onto the first in turn, so that the file never takes its room twice.
    for i in 1 2 3 4 5 6 7; do

        cat "external/terrain/$1-$i" >> "external/terrain/$1-0"
        rm "external/terrain/$1-$i"

    done

    if [ "$(wc -c < "external/terrain/$1-0")" -ne "$3" ]; then

        rm "external/terrain/$1-0"
        echo "$1 did not arrive whole; run this again." >&2
        exit 1

    fi

    mv "external/terrain/$1-0" "external/terrain/$1"

}

marble=https://assets.science.nasa.gov/content/dam/science/esd/eo/images/bmng/bmng-base/july/world.200407.3x21600x21600
etopo=https://www.ngdc.noaa.gov/mgg/global/relief/ETOPO2022/data/60s/60s_surface_elev_gtif/ETOPO_2022_v1_60s_N90W180_surface.tif

bake="dotnet run -c Release --project tools/FullThrust.TerrainBake --"

fetch etopo-60s.tif $etopo

if [ ! -f data/terrain/earth.relief ]; then

    for tile in A1 A2 B1 B2 C1 C2 D1 D2; do

        fetch marble-$tile.jpg $marble.$tile.jpg &

    done

    wait

    # Copernicus DEM and ESA WorldCover, only as much of each file as the world needs.
    $bake fetch
    $bake world

fi

$bake regions

# The Moon: laser and stereo heights up to sixty degrees, and the laser's alone from there to each pole.
lunar=https://imbrium.mit.edu/DATA

if [ ! -f data/terrain/moon.relief ]; then

    pieces moon/sldem-128.f32 $lunar/SLDEM2015/GLOBAL/FLOAT_IMG/SLDEM2015_128_60S_60N_000_360_FLOAT.IMG 2831155200

    fetch moon/ldem-north.i16 $lunar/LOLA_GDR/CYLINDRICAL/IMG/LDEM_128.IMG 0-359792639 &
    fetch moon/ldem-south.i16 $lunar/LOLA_GDR/CYLINDRICAL/IMG/LDEM_128.IMG 1763573760-2123366399 &

    wait

    $bake moon

fi

# What stands on that ground round the launch sites, once fetch-mods.sh has been run.
if [ -f external/osm/cape.json ]; then

    dotnet run -c Release --project tools/FullThrust.ModelGen -- grounds

fi

if [ "$1" = "--clean" ]; then

    rm -r external/terrain

fi
