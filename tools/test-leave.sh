#!/bin/bash
# Run after a test with the app still streaming: disconnects and collects what ended up on the tiles.
# Usage: tools/test-leave.sh <folder for screenshots>
cd "$(dirname "$0")/.."
ui() { powershell -NoProfile -ExecutionPolicy Bypass -File tools/Test-Ui.ps1 "$@" || exit 1; }
ST=$(ls -d "$LOCALAPPDATA"/Packages/MoonlightW10M_*/LocalState)
rm -rf "$ST/screens" "$ST/screens.json"
ui press menu; sleep 0.5; ui shot "$1/m.png"; ui press "disconnect"
ui wait "Desktop"
for i in $(seq 20); do [ -s "$ST/screens.json" ] && break; sleep 0.25; done
cat "$ST/screens.json"; echo; grep -a "FAILED\|key down 71" "$ST/mock.log"; cat "$ST/crash.log" 2>/dev/null
ui size 400 760; sleep 6; ui shot "$1/g.png"; ui tab pcs; sleep 1.6; ui shot "$1/p.png"
python - "$1" "$ST" <<'PY'
import glob, os, sys
from PIL import Image
S, state = sys.argv[1:]
o = Image.new('RGB', (1590, 1100), (60, 60, 60))
o.paste(Image.open(S + '/g.png').convert('RGB'), (0, 0)); o.paste(Image.open(S + '/p.png').convert('RGB'), (410, 0)); o.paste(Image.open(S + '/m.png').convert('RGB'), (820, 0))
y = 480
for f in sorted(glob.glob(state + '/screens/*.jpg')):
    i = Image.open(f); print(os.path.basename(f), i.size, os.path.getsize(f) // 1024, 'KB'); i.thumbnail((360, 200)); o.paste(i, (820, y)); y += 205
o.save(S + '/leave.png')
PY
