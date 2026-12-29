#!/bin/bash
# Pairs with the mock PC and starts a game, then leaves the app streaming. Usage: tools/test-flow.sh [game] [screenshot folder]
cd "$(dirname "$0")/.."
T=ui; ui() { powershell -NoProfile -ExecutionPolicy Bypass -File tools/Test-Ui.ps1 "$@" || exit 1; }
powershell -NoProfile -ExecutionPolicy Bypass -File tools/Start-TestApp.ps1 $NATIVE || exit 1
$T size 760 460
$T press "add pc"; $T text 127.0.0.1:57989; $T press add
$T press MOCK-PC; $T wait "waiting for your PC"; sleep 5; $T press MOCK-PC; $T wait "${1:-Desktop}"; sleep 1.2
[ -n "$2" ] && $T shot "$2/games.png"
$T press "${1:-Desktop}"; sleep 0.4
[ -n "$2" ] && $T shot "$2/connecting.png"
sleep 3
[ -n "$2" ] && $T shot "$2/stream.png"
tail -n 14 "$LOCALAPPDATA/Packages/$(powershell -NoProfile -Command '(Get-AppxPackage MoonlightW10M).PackageFamilyName')/LocalState/mock.log"
cat "$LOCALAPPDATA"/Packages/MoonlightW10M_*/LocalState/crash.log 2>/dev/null; true
