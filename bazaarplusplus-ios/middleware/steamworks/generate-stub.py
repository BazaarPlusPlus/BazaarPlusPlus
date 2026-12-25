#!/usr/bin/env python3
"""Emit offline P/Invoke definitions from the supplied game's actual import table."""
import json
from pathlib import Path
import re
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[2]

OVERRIDES = {
    'SteamAPI_GetHSteamPipe': 'return 1;',
    'SteamAPI_GetHSteamUser': 'return 1;',
    'SteamInternal_CreateInterface': 'return (uint64_t)(uintptr_t)bpp_steam_iface;',
    'SteamInternal_FindOrCreateUserInterface': 'return (uint64_t)(uintptr_t)bpp_steam_iface;',
    'SteamAPI_ISteamApps_GetCurrentGameLanguage': 'return (uint64_t)(uintptr_t)"english";',
    'SteamAPI_ISteamApps_GetAvailableGameLanguages': 'return (uint64_t)(uintptr_t)"english";',
    'SteamAPI_ISteamUtils_GetSteamUILanguage': 'return (uint64_t)(uintptr_t)"english";',
    'SteamAPI_ISteamFriends_GetPersonaName': 'return (uint64_t)(uintptr_t)"iOS Player";',
    'SteamAPI_ISteamUtils_GetIPCountry': 'return (uint64_t)(uintptr_t)"US";',
}
# Interface accessors (SteamAPI_SteamUser_v023, SteamAPI_ISteamClient_GetISteamUser, ...) must be non-null.
IFACE = re.compile(r'^(SteamAPI_Steam\w+_v\d+|SteamAPI_ISteamClient_GetISteam\w+|SteamAPI_SteamGameServer\w*_v\d+)$')

def generate(managed, out, silent):
    audit = ROOT / 'tools/game-audit'
    subprocess.run(['dotnet', 'build', str(audit), '-c', 'Release', '--nologo', '-v', 'q'], check=True)
    metadata = json.loads(subprocess.check_output([
        'dotnet', str(audit / 'bin/Release/net10.0/GameAudit.dll'), managed]))
    lines = ['#include <stdint.h>', '#define API __attribute__((visibility("default"), used))',
             'static uint64_t bpp_steam_iface[64];']
    sources = {'steam_api': ROOT / 'middleware/steamworks/steam_api_runtime.c'}
    if silent:
        sources['fmodstudio'] = ROOT / 'middleware/fmod/fmod_stub.c'
    for library, source in sources.items():
        handwritten = set(re.findall(r'^API \w+ (\w+)\(', source.read_text(), re.M))
        names = {e['entry'] for e in metadata['imports'] if e['library'] == library}
        for name in sorted(names - handwritten):
            if not re.fullmatch(r'[A-Za-z_]\w*', name):
                raise ValueError(f'Invalid native entry point: {name!r}')
            body = OVERRIDES.get(name) or ('return (uint64_t)(uintptr_t)bpp_steam_iface;' if IFACE.match(name) else 'return 0;')
            lines.append(f'API uint64_t {name}(void) {{ {body} }}')
        print(f'{library}: {len(names)} imported entry points')
    Path(out).write_text('\n'.join(lines) + '\n')


if __name__ == '__main__':
    generate(sys.argv[1], sys.argv[2], '--fmod-stub' in sys.argv)
