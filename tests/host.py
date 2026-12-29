import ctypes as c
from pathlib import Path
import sys
root = Path.cwd()
asi = sys.argv[1] == 'asi'
binary = root / ('a/plugins/zSpotifyRadioTrial.asi' if asi else 'b/zSpotifyRadioTrial.dll')
logfile = binary.with_name('SpotifyRadioStartup.log')
start = logfile.stat().st_size if logfile.exists() else 0
reverse = sys.argv[1] == 'reverse'
first = c.WinDLL(str(root / ('b' if reverse else 'a') / 'ViceHook.dll'))
dual = sys.argv[1] == 'dual'
second = c.WinDLL(str(root / ('a' if reverse else 'b') / 'ViceHook.dll')) if dual or reverse else None
mod = c.WinDLL(str(binary))
assert first.runTest() == int(not dual)
if second:
    assert second.runTest() == int(dual)
log = logfile.read_bytes()[start:].decode()
assert 'observed=42 expected=1794606036' in log
print(sys.argv[1], 'provider selection and unsupported build refusal passed')
