#!/bin/sh
# DATV TX (M0CKE) Linux installer. Run it as your normal user (no sudo):
#
#   sh DatvTx-M0CKE-<version>-linux-installer.run
#   sh DatvTx-M0CKE-<version>-linux-installer.run --uninstall
#
# It unpacks itself to a temporary folder and runs install.sh, which installs into
# ~/.local/share/datvtx and adds DATV TX to your applications menu.
set -e
TMP="$(mktemp -d "${TMPDIR:-/tmp}/datvtx-install.XXXXXX")"
trap 'rm -rf "$TMP"' EXIT INT TERM
LINE=$(awk '/^__DATVTX_ARCHIVE__$/ { print NR + 1; exit 0 }' "$0")
tail -n +"$LINE" "$0" | tar -xz -C "$TMP"
sh "$TMP"/datvtx-*/install.sh "$@"
exit $?
__DATVTX_ARCHIVE__
