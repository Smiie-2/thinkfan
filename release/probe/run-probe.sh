#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PROBE_BIN="${SCRIPT_DIR}/bin/ThinkFan.Probe"
OUT_DIR="${SCRIPT_DIR}/reports"

if [[ "${EUID}" -ne 0 ]]; then
  echo "ThinkFan.Probe requires root to read DMI and /proc/acpi/ibm/fan."
  echo "Re-running with sudo..."
  exec sudo bash "$0" "$@"
fi

mkdir -p "${OUT_DIR}"

echo "=== ThinkFan Hardware Discovery Probe (Linux) ==="
echo "Running read-only probe first..."
"${PROBE_BIN}" --out "${OUT_DIR}" "$@"

echo
echo "Read-only probe complete. Reports saved under: ${OUT_DIR}"
echo
read -r -p "Run guarded write test (levels 2 & 5, restores auto)? Type YES to proceed: " reply
if [[ "${reply}" == "YES" ]]; then
  "${PROBE_BIN}" --out "${OUT_DIR}" --write-test --confirm-write-test "$@"
  echo "Write-test report saved under: ${OUT_DIR}"
else
  echo "Skipped write test."
fi
