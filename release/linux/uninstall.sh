#!/usr/bin/env bash
set -euo pipefail

PURGE_MODPROBE=false
if [[ "${1:-}" == "--purge-modprobe" ]]; then
  PURGE_MODPROBE=true
fi

if [[ "${EUID}" -ne 0 ]]; then
  echo "Please run uninstall.sh as root (sudo ./uninstall.sh)." >&2
  exit 2
fi

if systemctl list-unit-files thinkfan.service >/dev/null 2>&1; then
  systemctl disable --now thinkfan.service || true
fi

rm -f /etc/systemd/system/thinkfan.service
systemctl daemon-reload || true

rm -rf /opt/thinkfan /etc/thinkfan /run/thinkfan
rm -f /usr/share/applications/thinkfan.desktop /usr/share/icons/hicolor/scalable/apps/thinkfan.svg

if [[ "${PURGE_MODPROBE}" == "true" ]]; then
  rm -f /etc/modprobe.d/thinkpad_acpi.conf
fi

echo "ThinkFan removed."
