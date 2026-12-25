#!/bin/sh
# Fetches the Kerbal Space Program mods the Falcon models come from into external/, which git ignores, and converts them.
# Their art is not ours to pass on, so every clone does this for itself. Needs curl, unzip and the .NET SDK.
set -e

cd "$(dirname "$0")/.."

fetch() {

    # fetch <folder> <SpaceDock mod> <version>
    if [ -d "external/$1" ]; then

        echo "external/$1 is there already."

        return

    fi

    mkdir -p external
    curl -fSL -o "external/$1.zip" "https://spacedock.info/mod/$2/x/download/$3"
    unzip -q "external/$1.zip" -d "external/$1"
    rm "external/$1.zip"

}

fetch tundra 223 7.2.0
fetch kre 841 2.9.3
fetch landing-zones 2941 3.00
fetch kk 269 6.5

for part in falcon recovery falcon-pads; do

    dotnet run --project tools/FullThrust.ModelGen -c Release -- $part

done
