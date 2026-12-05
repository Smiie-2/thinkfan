#!/usr/bin/env bash
set -euo pipefail

MODE="live"
TARGET_USER="${SUDO_USER:-}"

while [[ $# -gt 0 ]]; do
  case "$1" in
    --readonly)
      MODE="readonly"
      shift
      ;;
    --user)
      TARGET_USER="${2:?Missing username for --user}"
      shift 2
      ;;
    *)
      echo "Unknown option: $1" >&2
      exit 2
      ;;
  esac
done

if [[ "${EUID}" -ne 0 ]]; then
  echo "Please run install.sh as root (sudo ./install.sh)." >&2
  exit 2
fi

if [[ -z "${TARGET_USER}" ]]; then
  echo "Could not determine desktop user. Pass --user <username>." >&2
  exit 2
fi

for proc in thinkfan zcfan nbfc_service tpfand; do
  if pgrep -x "${proc}" >/dev/null 2>&1; then
    echo "Conflicting fan daemon '${proc}' is running. Stop and disable it first." >&2
    exit 1
  fi
done

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

echo "Installing ThinkFan to /opt/thinkfan (${MODE} mode, client user: ${TARGET_USER})..."
install -d -m 0755 -o root -g root /opt/thinkfan
cp -a "${SCRIPT_DIR}/app/." /opt/thinkfan/
chown -R root:root /opt/thinkfan
chmod 0755 /opt/thinkfan/ThinkFan.Service /opt/thinkfan/ThinkFan.App

if [[ "${MODE}" == "live" ]]; then
  install -D -m 0644 -o root -g root "${SCRIPT_DIR}/thinkpad_acpi.conf" /etc/modprobe.d/thinkpad_acpi.conf
  if [[ -f /sys/module/thinkpad_acpi/parameters/fan_control ]]; then
    FC_VAL="$(cat /sys/module/thinkpad_acpi/parameters/fan_control | tr -d '[:space:]')"
    if [[ "${FC_VAL}" != "Y" && "${FC_VAL}" != "1" ]]; then
      echo "Reloading thinkpad_acpi with fan_control=1..."
      if modprobe -r thinkpad_acpi && modprobe thinkpad_acpi fan_control=1; then
        echo "thinkpad_acpi reloaded with fan_control=1."
      else
        echo "WARNING: Could not reload thinkpad_acpi live. A reboot is required for fan_control=1." >&2
      fi
    fi
  fi
fi

/opt/thinkfan/ThinkFan.Service --configure-install "${MODE}" "${TARGET_USER}"

install -D -m 0644 -o root -g root "${SCRIPT_DIR}/thinkfan.service" /etc/systemd/system/thinkfan.service
install -D -m 0644 -o root -g root "${SCRIPT_DIR}/thinkfan.desktop" /usr/share/applications/thinkfan.desktop
install -D -m 0644 -o root -g root "${SCRIPT_DIR}/thinkfan.svg" /usr/share/icons/hicolor/scalable/apps/thinkfan.svg

systemctl daemon-reload
systemctl enable --now thinkfan.service

echo "Verifying IPC and BIOS ownership as ${TARGET_USER}..."
runuser -u "${TARGET_USER}" -- /opt/thinkfan/ThinkFan.App --check

echo "ThinkFan installed and verified."
