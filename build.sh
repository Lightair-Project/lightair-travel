#!/bin/sh
# Builds Lightair Travel in batch mode. The Unity editor must not have this project open.
#   ./build.sh            macOS (Builds/macOS/Lightair Travel.app)
#   ./build.sh windows    Windows (needs Windows Build Support (Mono) in Unity Hub)
#   ./build.sh all
set -eu
cd "$(dirname "$0")"
target="${1:-mac}"
version="$(sed -n 's/^m_EditorVersion: //p' ProjectSettings/ProjectVersion.txt)"
unity="${UNITY:-/Applications/Unity/Hub/Editor/$version/Unity.app/Contents/MacOS/Unity}"
if [ ! -x "$unity" ]; then
    echo "Unity $version not found at $unity (set UNITY to the editor binary)" >&2
    exit 1
fi
exec "$unity" -batchmode -quit -projectPath "$PWD" \
    -executeMethod LightairTravel.EditorTools.TravelBuild.Build -travelTarget "$target" \
    -logFile -
