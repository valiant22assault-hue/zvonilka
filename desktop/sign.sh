#!/bin/bash
# sign.sh <exe> <версия> → pc.json рядом. Подпись проверяет сама программа (AutoUpdate.cs).
H=$(sha256sum "$1" | cut -d' ' -f1)
S=$(printf 'zvonilka-pc|%s|%s' "$2" "$H" | openssl dgst -sha256 -sign /c/zvbuild/.keys/zvonilka-pc-update.pem | base64 -w0)
printf '{"version":"%s","sha256":"%s","sig":"%s"}' "$2" "$H" "$S" > "$(dirname "$1")/pc.json"
