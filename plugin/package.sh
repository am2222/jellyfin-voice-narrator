#!/usr/bin/env bash
# Builds the plugin and zips it for manual install.
# Install: unzip into <jellyfin config>/plugins/VoiceNarrator_0.1.0.0/ and restart Jellyfin.
set -euo pipefail
cd "$(dirname "$0")"
DOTNET="${DOTNET:-$(command -v dotnet || echo "$HOME/.dotnet/dotnet")}"
"$DOTNET" publish Jellyfin.Plugin.VoiceNarrator -c Release -o dist/VoiceNarrator "$@"
cd dist && rm -f VoiceNarrator.zip
zip -j VoiceNarrator.zip VoiceNarrator/Jellyfin.Plugin.VoiceNarrator.dll
echo "dist/VoiceNarrator.zip"
