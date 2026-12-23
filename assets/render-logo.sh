#!/usr/bin/env bash
# Draws the catalog banner assets/logo.png (1280x720) and the GitHub social preview assets/social-preview.png
# (1280x640): the four rating icons and the plugin name (the preview adds a tagline).
# Requires ImageMagick 7 (magick) and the DejaVu Sans fonts.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")"
NAME="${1:-Rate & Recommend}"
TAGLINE="Taste quiz, 4-level ratings and personal recommendations for Jellyfin"
THUMB='M7.5 10.5l3.4-6.6c.2-.5.7-.8 1.2-.8 1.2 0 2.1 1.1 1.9 2.3L13.6 9h5.3c1.3 0 2.2 1.2 1.9 2.5l-1.5 6.3c-.3 1.3-1.4 2.2-2.7 2.2H7.5zM3.2 10.5h4.3V20H3.2z'
FACE='M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18zM8.8 9.6v.4M15.2 9.6v.4M8.5 15h7'
S=6; W=$((24 * S))
TMP="$(mktemp -d)"; trap 'rm -rf "$TMP"' EXIT

# render <file> <height> <icons y> <name y> [tagline y]
render() {
  local out="$1" height="$2" y="$3" name_y="$4" tagline_y="${5:-}"
  up()   { echo "push graphic-context translate $1,$y scale $S,$S path '$2' pop graphic-context"; }
  down() { echo "push graphic-context translate $(($1 + W)),$((y + W)) rotate 180 scale $S,$S path '$2' pop graphic-context"; }
  local mvg="fill none stroke white stroke-width 2.3 stroke-linejoin round stroke-linecap round
$(down 125 "$THUMB") $(down 247 "$THUMB") $(up 461 "$FACE") $(up 675 "$THUMB") $(up 889 "$THUMB") $(up 1011 "$THUMB")"
  magick -size "1280x$height" xc:none -draw "$mvg" "$TMP/mask.png"
  magick -size "1280x$height" gradient:'#b78cff-#44b4ee' "$TMP/mask.png" -alpha set -compose CopyOpacity -composite "$TMP/icons.png"
  local text=(-font DejaVu-Sans-Bold -pointsize 92 -fill white -gravity north -annotate "+0+$name_y" "$NAME")
  if [ -n "$tagline_y" ]; then
    text+=(-font DejaVu-Sans -pointsize 30 -fill '#c9d3e6' -annotate "+0+$tagline_y" "$TAGLINE")
  fi
  magick -size "1280x$height" -define gradient:angle=135 gradient:'#1e1233-#0d3a5c' "$TMP/icons.png" -compose Over -composite \
    "${text[@]}" -strip -depth 8 "$out"
}

render logo.png 720 190 430
render social-preview.png 640 130 345 480
