#!/bin/sh
set -eu
mkdir -p /run/web/state /run/fake /mnt/boot /mnt/mmc/ROMS /mnt/sdcard /mnt/usb /opt/muos/share/info/config
echo 'test dashboard' >/run/web/index.html
cat >/run/web/state/detail.json <<'JSON'
{"system":{"version":"2606.0","build":"test"},"runtime":{"uptime":1,"load":[0.1,0.1,0.1],"tasks":100,"memory":{"total":1000000,"available":600000},"temperature":41}}
JSON
/opt/fake/status.sh &
exec /muweb --root /run/web --port 80 --secret /run/fake/secret \
  --file-root boot=/mnt/boot --file-root mmc=/mnt/mmc --file-root sdcard=/mnt/sdcard \
  --file-root usb=/mnt/usb --file-root system=/opt/muos \
  --storage /mnt/mmc/MUOS --share /opt/muos/share \
  --screen-script /opt/fake/screen.sh --screen-image /run/fake/screen.png --screen-interval 60
