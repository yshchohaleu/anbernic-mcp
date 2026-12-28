#!/bin/sh
# Stands in for script/web/status.sh. Tests steer it through files in /run/fake.
while :; do
  if [ ! -e /run/fake/frozen ]; then
    process=$(cat /run/fake/process 2>/dev/null || echo muxfrontend)
    content=$(cat /run/fake/content.json 2>/dev/null || echo null)
    printf '{"epoch":%s,"device":{"name":"Anbernic RG40XX-H","version":"2606.0","build":"test"},"battery":{"capacity":80,"voltage":3900,"charging":0},"running":{"process":"%s","module":null,"elapsed":0,"content":%s},"storage":[]}\n' \
      "$(date +%s)" "$process" "$content" >/run/web/state/status.tmp
    mv /run/web/state/status.tmp /run/web/state/status.json
  fi
  sleep 1
done
