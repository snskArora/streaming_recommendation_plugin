#!/usr/bin/env bash
# Draws the catalog banner assets/logo.png (1280x720): the four rating icons and the plugin name.
# Requires ImageMagick 7 (magick) and the DejaVu Sans Bold font.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")"
NAME="${1:-Rate & Recommend}"
THUMB='M7.5 10.5l3.4-6.6c.2-.5.7-.8 1.2-.8 1.2 0 2.1 1.1 1.9 2.3L13.6 9h5.3c1.3 0 2.2 1.2 1.9 2.5l-1.5 6.3c-.3 1.3-1.4 2.2-2.7 2.2H7.5zM3.2 10.5h4.3V20H3.2z'
FACE='M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18zM8.8 9.6v.4M15.2 9.6v.4M8.5 15h7'
S=6; Y=190; W=$((24 * S))
up()   { echo "push graphic-context translate $1,$Y scale $S,$S path '$2' pop graphic-context"; }
down() { echo "push graphic-context translate $(($1 + W)),$((Y + W)) rotate 180 scale $S,$S path '$2' pop graphic-context"; }
MVG="fill none stroke white stroke-width 2.3 stroke-linejoin round stroke-linecap round
$(down 125 "$THUMB") $(down 247 "$THUMB") $(up 461 "$FACE") $(up 675 "$THUMB") $(up 889 "$THUMB") $(up 1011 "$THUMB")"
TMP="$(mktemp -d)"; trap 'rm -rf "$TMP"' EXIT
magick -size 1280x720 xc:none -draw "$MVG" "$TMP/mask.png"
magick -size 1280x720 gradient:'#b78cff-#44b4ee' "$TMP/mask.png" -alpha set -compose CopyOpacity -composite "$TMP/icons.png"
magick -size 1280x720 -define gradient:angle=135 gradient:'#1e1233-#0d3a5c' "$TMP/icons.png" -compose Over -composite \
  -font DejaVu-Sans-Bold -pointsize 92 -fill white -gravity north -annotate +0+430 "$NAME" -strip -depth 8 logo.png
