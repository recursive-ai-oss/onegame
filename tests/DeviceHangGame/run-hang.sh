#!/bin/bash
# Runs DeviceHangGame on a real GPU through a real X server (the NVIDIA driver, a virtual screen) and reports how the process ended.
#   run-hang.sh <built DeviceHangGame folder> <X display, for example :91> <xorg conf> [handler] [grace-off]
# It resets a GPU channel on purpose: run it only on a machine where that is acceptable, alone on the GPU.
set -u
exe="$1/DeviceHangGame"; disp="$2"; conf="$3"; handler="${4:-none}"; grace="${5:-on}"
work=$(mktemp -d); xpid=""; gpid=""
cleanup() { [ -n "$gpid" ] && kill -9 "$gpid" 2>/dev/null; [ -n "$xpid" ] && kill "$xpid" 2>/dev/null; sleep 1; rm -f "/tmp/.X11-unix/X${disp#:}" "/tmp/.X${disp#:}-lock"; rm -rf "$work"; }
trap cleanup EXIT
rm -f "/tmp/.X11-unix/X${disp#:}" "/tmp/.X${disp#:}-lock"
(cd "$work" && Xorg "$disp" -config "$conf" -configdir "${XORG_CONFDIR:-xorg-none.d}" -noreset -nolisten tcp -novtswitch > "$work/xorg.out" 2>&1) &
xpid=$!
for i in $(seq 1 30); do DISPLAY=$disp xdpyinfo >/dev/null 2>&1 && break; sleep 1; done
DISPLAY=$disp xdpyinfo >/dev/null 2>&1 || { echo "no X server"; grep -h "(EE)\|rror\|ermission" "$work/xorg.out" "/var/log/Xorg.${disp#:}.log" 2>/dev/null | head -14; exit 70; }
mark=$(date +%s); xids0=$(dmesg 2>/dev/null | grep -c Xid)
DISPLAY=$disp ONEGAME_TEST_REAL_HANG=1 ONEGPU_ADAPTER=discrete ONEGPU_DEVICE_LOST_TIMEOUT=2 DEVICE_HANG_HANDLER=$handler DEVICE_HANG_GRACE=$grace DEVICE_HANG_PTRACE=1 \
  "$exe" --present immediate > "$work/out.txt" 2> "$work/err.txt" &
gpid=$!
start=$(date +%s.%N); code=alive
for i in $(seq 1 600); do
  if ! kill -0 "$gpid" 2>/dev/null; then wait "$gpid"; code=$?; break; fi
  if [ "$i" = 400 ] && [ "$grace" = off ]; then
    echo "--- still alive after 40 s: main thread stack"
    gdb -p "$gpid" -batch -ex 'thread 1' -ex 'bt 80' -x "$(dirname "$0")/stackscan.py" > "$work/gdb.txt" 2>&1
    grep -v '^\[New\|^warning\|^Using host\|^$' "$work/gdb.txt" | head -150 | cut -c1-220
    break
  fi
  sleep 0.1
done
end=$(date +%s.%N)
echo "exit=$code elapsed=$(echo "$end - $start" | bc) s"
echo "--- stderr"; tail -12 "$work/err.txt" | cut -c1-400
xids1=$(dmesg 2>/dev/null | grep -c Xid)
echo "--- kernel: $((xids1 - xids0)) new Xid line(s)"; (dmesg 2>/dev/null || journalctl -k --no-pager --since "@$mark" 2>/dev/null) | grep -i xid | tail -$((xids1 - xids0 > 0 ? xids1 - xids0 : 1))
