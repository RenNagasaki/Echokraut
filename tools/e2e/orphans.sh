#!/usr/bin/env bash
# Lists processes still running from the E2E install root on the gaming PC (read-only).
# Usage: tools/e2e/orphans.sh [--root 'E:\EkE2E']   exit 0 = none left, 1 = some left (listed).
source "$(dirname "$0")/lib.sh"

root='E:\EkE2E'
while [[ $# -gt 0 ]]; do
  case "$1" in
    --root) root="$2"; shift 2 ;;
    *) echo "unknown option $1" >&2; exit 64 ;;
  esac
done

eke2e_upload_tools
eke2e_ps orphans.ps1 -InstallRoot "'$root'"
