#!/bin/sh
# Takes the device bodies and their shaders from H.I.B for Android (they are made there, tools/bodies), so the phone app
# and Windows draw the same devices. Writes down which commit they came from.
#   tools/bodies.sh <path to hib-android> [branch or commit]
set -e
from=${1:?path to hib-android}; at=${2:-phone-next}
to=$(cd "$(dirname "$0")/.." && pwd)/src/HIB/Assets/bodies
dir=app/src/main/assets/bodies
mkdir -p "$to"
for f in $(git -C "$from" ls-tree --name-only "$at" $dir/); do git -C "$from" show "$at:$f" > "$to/$(basename "$f")"; done
{ echo "hib-android $(git -C "$from" rev-parse --short=12 "$(git -C "$from" log -1 --format=%H "$at" -- $dir)")"; cd "$to"; shasum -a 256 *.hib *.png *.vert *.frag | awk '{print $2, $1}'; } > "$to/SOURCE.txt"
head -1 "$to/SOURCE.txt"
