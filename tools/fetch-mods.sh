#!/bin/sh
# Fetches the Kerbal Space Program mods that the vehicles, launch pads and ships come from into external/, which git ignores, and converts them.
# Their art is not ours to pass on, so every clone does this for itself, and the game does not start before. Needs curl, unzip and the .NET SDK,
# about 1.6 GB to download and some minutes to convert.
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

for part in vehicles pad-b falcon recovery falcon-pads blue-origin; do

    echo "Converting $part."
    dotnet run --project tools/FullThrust.ModelGen -c Release -- $part

done
