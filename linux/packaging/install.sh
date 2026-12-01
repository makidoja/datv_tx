#!/bin/sh
# DATV TX (M0CKE) - install for the current user (no sudo needed).
#
#   ./install.sh              install or update
#   ./install.sh --uninstall  remove it again (your settings in ~/.config/DatvTx are kept)
#
# Puts the program in ~/.local/share/datvtx, a "datvtx" command in ~/.local/bin,
# and "DATV TX (M0CKE)" with its icon in the applications menu.
set -e

HERE="$(cd "$(dirname "$0")" && pwd)"
DATA="${XDG_DATA_HOME:-$HOME/.local/share}"
DEST="$DATA/datvtx"
BIN="$HOME/.local/bin"
APPS="$DATA/applications"
ICONS="$DATA/icons/hicolor"

refresh_menu() {
    command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database -q "$APPS" 2>/dev/null || true
    command -v gtk-update-icon-cache >/dev/null 2>&1 && gtk-update-icon-cache -q -t "$ICONS" 2>/dev/null || true
    command -v xdg-desktop-menu >/dev/null 2>&1 && xdg-desktop-menu forceupdate 2>/dev/null || true
}

# The copy kept in ~/.local/share/datvtx is called uninstall.sh: running it removes the program.
[ "$(basename "$0")" = "uninstall.sh" ] && set -- --uninstall

if [ "$(id -u)" = "0" ] && [ -z "$DATVTX_ALLOW_ROOT" ]; then
    echo "Please run this as your normal user, not with sudo: it installs into your own home folder."
    exit 1
fi

if [ "$1" = "--uninstall" ]; then
    rm -rf "$DEST"
    rm -f "$BIN/datvtx" "$APPS/datvtx.desktop"
    for f in "$ICONS"/*/apps/datvtx.png; do [ -e "$f" ] && rm -f "$f"; done
    refresh_menu
    echo "DATV TX removed. Your settings are still in ~/.config/DatvTx (delete that folder to remove them too)."
    exit 0
fi

if [ ! -x "$HERE/app/datvtx" ]; then
    echo "Can't find app/datvtx next to this script - unpack the whole download first."
    exit 1
fi

VERSION="$(cat "$HERE/VERSION" 2>/dev/null || echo "")"
echo "Installing DATV TX (M0CKE) ${VERSION} into $DEST ..."

# Replace the old program files (settings live elsewhere, in ~/.config/DatvTx).
rm -rf "$DEST.new"
mkdir -p "$DEST.new"
cp -a "$HERE/app" "$DEST.new/app"
cp "$HERE/install.sh" "$DEST.new/uninstall.sh"
[ -n "$VERSION" ] && echo "$VERSION" > "$DEST.new/VERSION"
chmod +x "$DEST.new/app/datvtx" "$DEST.new/uninstall.sh"
for x in "$DEST.new"/app/datvtx_mod "$DEST.new"/app/*.sh; do [ -f "$x" ] && chmod +x "$x"; done
rm -rf "$DEST"
mv "$DEST.new" "$DEST"

# Command
mkdir -p "$BIN"
ln -sf "$DEST/app/datvtx" "$BIN/datvtx"

# Icons (same artwork as Windows)
for d in "$HERE"/icons/*x*; do
    [ -f "$d/datvtx.png" ] || continue
    size="$(basename "$d")"
    mkdir -p "$ICONS/$size/apps"
    cp "$d/datvtx.png" "$ICONS/$size/apps/datvtx.png"
done

# Menu entry
mkdir -p "$APPS"
sed -e "s|^Exec=.*|Exec=\"$DEST/app/datvtx\"|" \
    -e "s|^Icon=.*|Icon=datvtx|" \
    "$HERE/datvtx.desktop" > "$APPS/datvtx.desktop"
chmod 644 "$APPS/datvtx.desktop"
refresh_menu

echo
echo "Done. Open \"DATV TX (M0CKE)\" from your applications menu"
case ":$PATH:" in
    *":$BIN:"*) echo "or type: datvtx" ;;
    *)          echo "or run: $BIN/datvtx   (log out and back in to use just \"datvtx\")" ;;
esac
echo "To remove it later: $DEST/uninstall.sh --uninstall"

# Friendly checks - nothing here stops the install.
echo
command -v ffmpeg >/dev/null 2>&1 || echo "Note: FFmpeg isn't installed. Install it with:  sudo apt install ffmpeg"
if ! id -nG 2>/dev/null | tr ' ' '\n' | grep -qx dialout; then
    echo "Note: for a Muntjac or ESP32-C3 on USB, add yourself to the dialout group, then log out and in:"
    echo "      sudo usermod -aG dialout $(id -un)"
fi
exit 0
