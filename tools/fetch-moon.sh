#!/bin/sh
# Fetches the measurements the Moon is made from into external/moon, which git ignores, and rebuilds data/landmass/moon* and data/textures/moon from them.
# Only needed to change how they are made: the results are kept in the repository. Needs curl and the .NET SDK, about 1 GB to download and a minute to build.
# Pass --clean to delete the downloads afterwards.
set -e

cd "$(dirname "$0")/.."
mkdir -p external/moon

fetch() {

    # fetch <file> <address> [first-last byte]
    if [ -f "external/moon/$1" ]; then

        echo "external/moon/$1 is there already."

        return

    fi

    # Saved beside its place first, so a broken download is not taken for a whole one.
    curl -fSL ${3:+-r "$3"} -o "external/moon/$1.part" "$2"
    mv "external/moon/$1.part" "external/moon/$1"

}

kit=https://assets.science.nasa.gov/content/dam/science/cds/svs/a000000/a004700/a004720
sldem=https://imbrium.mit.edu/DATA/SLDEM2015/TILES/FLOAT_IMG
nac=https://pds.lroc.im-ldi.com/data/LRO-L-LROC-5-RDR-V1.0/LROLRC_2001/DATA/SDP/NAC_DTM/APOLLO11

fetch ldem_64_uint.tif $kit/ldem_64_uint.tif
fetch lroc_color_poles_16k.tif $kit/lroc_color_poles_16k.tif
fetch NAC_DTM_APOLLO11.TIF $nac/NAC_DTM_APOLLO11.TIF

# Rows of 92160 bytes, 512 to a degree: 2.5 degrees north of the equator, then 1.25 south of it.
fetch sldem-north.f32 $sldem/SLDEM2015_512_00N_30N_000_045_FLOAT.IMG 1297612800-1415577599
fetch sldem-south.f32 $sldem/SLDEM2015_512_30S_00S_000_045_FLOAT.IMG 0-58982399

dotnet run -c Release --project tools/FullThrust.Landmass moon

if [ "$1" = "--clean" ]; then

    rm -r external/moon

fi
