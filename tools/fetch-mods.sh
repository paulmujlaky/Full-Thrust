#!/bin/sh
# Fetches the Kerbal Space Program mods that the vehicles, launch pads and ships come from into external/, which git ignores, and converts them.
# Their art is not ours to pass on, so every clone does this for itself, and the game does not start before. Needs curl, unzip and the .NET SDK,
# about 1.4 GB to download and some minutes to convert.
set -e

cd "$(dirname "$0")/.."

fetch() {

    # fetch <folder> <SpaceDock mod> <version>
    if [ -d "external/$1" ]; then

        echo "external/$1 is there already."

        return

    fi

    # Unpacked beside its place first, so a broken download is not taken for a whole one.
    rm -rf "external/$1.part"
    mkdir -p "external/$1.part"
    curl -fSL -o "external/$1.zip" "https://spacedock.info/mod/$2/x/download/$3"
    unzip -q "external/$1.zip" -d "external/$1.part"
    mv "external/$1.part" "external/$1"
    rm "external/$1.zip"

}

fetch sep 2959 v3.4.0
fetch f3s-gse 4025 Version%202.1%20-%20Collider%20Fix
fetch tundra 223 7.2.0
fetch kre 841 2.9.3
fetch landing-zones 2941 3.00
fetch kk 269 6.5
fetch tundra-space-center 1831 2.0.2
fetch launch-towers 626 1.7.3

for part in vehicles pad-b falcon recovery falcon-pads; do

    echo "Converting $part."
    dotnet run --project tools/FullThrust.ModelGen -c Release -- $part

done
