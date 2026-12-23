#!/bin/bash
# Kiosk session: screen, Parso (Linux Controller) and the kiosk app, without the GNOME desktop.
# The argument is the app: entry (LG1, the default) or exit (N42). Closing the app (Alt+F4) ends the session and returns to the login screen.
APP_DIR=$HOME/lg1/${1:-entry}

# The screen's output (HDMI-1, HDMI-2, ...) depends on the port it is plugged into
OUT=$(xrandr | awk '/ connected primary/{print $1; exit}')
[ -n "$OUT" ] || OUT=$(xrandr | awk '/ connected/{print $1; exit}')
xrandr --newmode "1600x900_60.00" 118.25 1600 1696 1856 2112 900 903 908 934 -hsync +vsync
xrandr --addmode "$OUT" 1600x900_60.00
xrandr --output "$OUT" --mode 1600x900_60.00
echo "$(date "+%F %T") screen $OUT: $(xrandr | awk '/\*/{print $1; exit}')" >>"$APP_DIR/kiosk-session.txt"
xset s off -dpms s noblank

openbox &

cd $HOME/Documents/TREA && ./TREA >/dev/null 2>&1 &
sleep 5

cd "$APP_DIR"
MONO_WINFORMS_XIM_STYLE=disabled mono AA.Pango.App.exe >>"$APP_DIR/kiosk-session.txt" 2>&1

pkill -x TREA
pkill -x openbox
