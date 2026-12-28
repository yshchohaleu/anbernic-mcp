#!/bin/sh
# Stands in for script/web/screen.sh: $1 is the image to write, $2 is "all" or "private".
if [ -e /run/fake/hidden ] && [ "$2" = private ]; then
  echo 'hidden 0' >"$1.state"
  exit 0
fi
echo 'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==' | base64 -d >"$1"
echo 'ok 0' >"$1.state"
