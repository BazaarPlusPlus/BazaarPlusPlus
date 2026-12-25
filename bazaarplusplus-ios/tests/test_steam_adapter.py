"""The offline adapter can initialize without creating an identity or delivering callbacks."""
from pathlib import Path
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]


class SteamAdapterTests(unittest.TestCase):
    def test_offline(self):
        harness = r'''
#include <assert.h>
#include <stddef.h>
#include "steam_api_runtime.c"
int main(void) {
    assert(SteamAPI_Init());
    assert(!SteamAPI_ISteamUser_BLoggedOn(NULL));
    assert(SteamAPI_ISteamUser_GetSteamID(NULL) == 0);
    assert(SteamAPI_ISteamUser_GetAuthTicketForWebApi(NULL, "game") == 0);
    SteamAPI_ISteamUser_CancelAuthTicket(NULL, 0);
    SteamAPI_ManualDispatch_Init();
    SteamAPI_ManualDispatch_RunFrame(1);
    assert(!SteamAPI_ManualDispatch_GetNextCallback(1, NULL));
    SteamAPI_ManualDispatch_FreeLastCallback(1);
}
'''
        with tempfile.TemporaryDirectory() as folder:
            binary = Path(folder) / 'test'
            subprocess.run(['cc', '-Wall', '-Werror', '-I', str(ROOT / 'middleware/steamworks'),
                            '-x', 'c', '-', '-o', str(binary)], input=harness, text=True, check=True)
            subprocess.run([str(binary)], check=True, timeout=5)
