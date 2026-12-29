#!/bin/bash
# Streams from the mock PC inside the app and runs the self-test. Usage: tools/run-tests.sh [--native] [--hevc] [screenshot folder]
# --hevc streams 480p HEVC instead of 720p H.264.
# --native uses the phone's compiler (.NET Native). The test itself takes about 40 seconds after building.
cd "$(dirname "$0")/.."
export NATIVE="" SELFTEST=1
[ "$1" = "--native" ] && { NATIVE="-Native"; shift; }
[ "$1" = "--hevc" ] && { export TESTOPTIONS="480 0 hevc"; shift; }
mkdir -p build
bash tools/test-flow.sh "Desktop" "$1" > build/test-flow.log 2>&1 || { cat build/test-flow.log; exit 1; }
STATE="$LOCALAPPDATA/Packages/$(powershell -NoProfile -Command '(Get-AppxPackage MoonlightW10M).PackageFamilyName')/LocalState"
for i in $(seq 70); do grep -q "PASSED\|FAILED" "$STATE/selftest.log" 2>/dev/null && break; sleep 0.5; done
cat "$STATE/selftest.log" || cat build/test-flow.log
cat "$STATE/crash.log" 2>/dev/null
grep -q "ALL .* PASSED" "$STATE/selftest.log"
