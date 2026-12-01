# gdb -batch -x stackscan.py -p PID: the unwinder cannot cross the driver's frames, so scan the main thread's stack for return addresses
# that fall inside named symbols of the libraries the process loaded (window system, Vulkan loader, runtime).
import gdb

gdb.execute('thread 1')
sp = int(gdb.parse_and_eval('$sp'))
inf = gdb.selected_inferior()
mem = inf.read_memory(sp, 64 * 1024)
seen = []
for i in range(0, len(mem) - 8, 8):
    v = int.from_bytes(bytes(mem[i:i + 8]), 'little')
    if v < 0x1000:
        continue
    try:
        s = gdb.execute('info symbol 0x%x' % v, to_string=True).strip()
    except gdb.error:
        continue
    if s.startswith('No symbol') or 'libnvidia' in s or 'libc.so' in s and 'poll' in s:
        continue
    seen.append((i, s))
for i, s in seen[:80]:
    print('sp+%5d  %s' % (i, s))
