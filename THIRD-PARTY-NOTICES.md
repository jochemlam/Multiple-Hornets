# Third-party notices

Multiple Hornets is licensed under the GNU General Public License v3.0 (see `LICENSE`).

Parts of this branch are ported from the Silksong Co-op Mod fork (branch `host-authority`), which is released
under the MIT License:

```
MIT License

Copyright (c) 2026 Nirok85 and contributors

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

Ported parts:

- `Sync/World/DialogueMirror.cs` (speech bubbles shown to the other players).
- `Net/SteamBridge.cs` (Steam lobbies, friend list join, `connect_lobby`; reduced to a datagram tunnel).
- `Sync/Enemies/RuntimeSpawns.cs` (tracing pool spawns back to the running spawn action).

The spawn tracing in `Sync/Enemies/RuntimeSpawns.cs` follows HKMultiplayerMOD (MIT License,
Copyright (c) 2026 Yesid Robayo, EnemySync.OnSpawned/OnSpawn), as the Silksong Co-op fork did.
- `Sync/Enemies/EnemyHpScaling.cs` and `Sync/Enemies/BossCatalog.cs` (enemy HP per player; the boss list comes from Silksong Together's bosses.json, MIT, Copyright (c) 2026 Ceplargo).
- `Game/Players/CoopPauseHooks.cs` (the world keeps running while a menu is open in co-op).
- `Game/Players/Unstuck.cs` (way out when Hornet cannot move; bench/menu watchdog; input reset).
- `Game/Players/TestingTools.cs` (host testing tools: teleport to a boss, respawn it, bench, unstuck).
- `Game/Players/HeroSpawnMirror.cs` (thrown tools and silk skills shown to the others as visual copies).
