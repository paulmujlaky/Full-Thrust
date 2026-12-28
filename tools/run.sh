#!/bin/sh
# Launches the game, building first when sources changed. Runs the release build unless given --debug; other arguments pass straight through as game flags.
cd "$(dirname "$0")/.." || exit 1

configuration=Release

for argument in "$@"; do

	shift

	if [ "$argument" = --debug ]; then

		configuration=Debug

	else

		set -- "$@" "$argument"

	fi

done

exec dotnet run --project src/FullThrust.Game --configuration "$configuration" -- "$@"
