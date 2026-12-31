<div align="center">

# :sewing_needle: Multiple Hornets (co-op fork)

[![GitHub license](https://img.shields.io/github/license/jochemlam/Multiple-Hornets.svg?style=for-the-badge)](LICENSE)

![](https://raw.githubusercontent.com/michei69/disclaimers/refs/heads/main/ai/x4.png)

**A co-op multiplayer mod for Hollow Knight: Silksong that syncs everything, tuned for playing the whole game together.**

</div>

> [!IMPORTANT]
> **This is a fork.** It is based on [**Multiple Hornets** by SiroxCW](https://github.com/SiroxCW/Multiple-Hornets)
> (credits: [SiroxCW](https://github.com/SiroxCW) and [phimaster0303](https://github.com/phimaster0303)), which does
> the heavy lifting: the networking, the player and enemy sync, and the shared progression. All credit for that goes to
> them. This fork adds features and fixes on top, some of them ported from an earlier fork of
> [Silksong Co-op by Nirok85](https://github.com/Nirok85/silksong-coop-mod). See [Credits](#credits).

> [!NOTE]
> **Made with AI.** The changes in this fork were written with an AI coding assistant (Claude Code by Anthropic),
> directed, reviewed and play-tested by the maintainer. Changes were checked with automated two-player bot tests
> and/or real two-player sessions, but expect rough edges.

## What is in here

The features are split by where they come from, so it is clear what this fork adds.

### From Multiple Hornets (upstream)

**Players**
- See every other player in your room, with Hornet's real animations for every crest, and name tags.
- Pick your own cloak color from the menu, other players see it too.
- Hold the map button and the quick map shows everybody, tinted in the color of their cloak. Players in another area are at
  the edge of the screen, on their side. On the full map you need the compass to see them.
- Chat and notifications (`Y` by default).

**Shared enemies and bosses**
- Everybody in a room fights the *same* enemies and bosses. Health, attacks, deaths and boss phases are in sync.
- Every enemy is simulated by exactly one player (its owner). Enemies are handed over automatically to whoever is
  fighting them.
- On the other players' screens an enemy is a puppet that still runs its own animations, hitboxes, projectiles and
  sounds.
- Your hits on a puppet are shown instantly and applied by the owner, with your needle upgrades and crest bonuses.
- Joining a room in the middle of a fight shows the enemies as they are.
- Fights wait until everybody is there, and players who die in a fight wait in a cocoon until a teammate frees them.

**Shared progression**
- Abilities, tools, silk skills, crests, mask shards, spool fragments, silk hearts, needle and pouch upgrades.
- Key items, wish items, relics, mementos, opened shortcuts, levers, gates, broken walls, stations, fleas, bell shrines.
- Defeated bosses, cleared arenas, wishes, maps, pins and explored rooms.
- Late joiners catch up, progress made at the same time is merged, and saves of different playthroughs never mix.

### Ported from the Silksong Co-op fork

These existed in our earlier fork of Silksong Co-op (MIT) and were rebuilt on top of Multiple Hornets:

- **Speech bubbles:** when you talk to an NPC near the others, or a boss talks to you, the others see the same bubbles.
  For a boss conversation the others are brought along, so everybody starts the fight together.
- **Steam friend list join:** the host opens a friends-only Steam lobby; friends use *Join Game* or an invite. No IP
  address, port forwarding or VPN needed. Also works when the game was closed (Steam starts it).
- **Runtime enemies:** summons and pooled waves get the same id in every game, so they are shared too.
- **Enemy HP per player:** with two players bosses have x1.75 HP and other enemies x1.5 (host setting).
- **The world keeps running** while a player has the pause menu or inventory open, so the other game does not desync.
- **"I'm stuck" button** (F5) and a watchdog that gives Hornet back control when a menu or a bench got stuck.
- **Testing tools for the host** (host setting): send everybody to a boss, respawn it, everyone to a bench, unstuck the
  others.
- **Silk skills** of the others are shown with their attack and sounds, in the cloak color of the player who uses them (red
  for the original cloak). They are harmless copies: only the player who uses a skill hits with it.

### New in this fork

- **Tools of the others**: pins, traps, bombs, the flying cogwork critters and everything else are shown where they really
  are, with their animation and sounds, in the cloak color of the player who used them. They cannot touch you.
- **Revive everywhere:** dying while a teammate is in the same room puts you in a cocoon outside fights too.
- **Parkour is personal:** bounce pods, bounce blooms, balloons and crumbling or collapsing platforms only react to the
  player who uses them, so nobody breaks a platform for the other. The same goes for enemies that are there to bounce on
  and come back by themselves (Wingmould, Mnemonid, Mnemonord, Driftlin, Cogwork Underfly, Bilewater's floaters, ...): everybody has their own,
  with single-player HP.
- **Worms from the walls of the Wormways** are personal too: shared, everybody also got the ones of the others.
- **Wishes are done together:** what a wish asks to collect counts for everybody, whoever picks it up, once per find:
  the same body or drop is then gone in the other games too. Turning a wish in uses its items up for everybody, and
  rosaries or shards for it are paid once, by whoever turns it in. Other enemy drops are everybody's own.
- **Follow to Act 3:** when a teammate reaches Act 3 the others are asked (`F5`) and decide themselves when to follow.
- **Open choices stay on screen**, such as a save that does not take part in the shared playthrough yet.
- **Invite Steam friends** button in the F5 menu, and a status line for the Steam lobby.
- **Controller support** for giving up while waiting at a fight: hold `R3` (the prompt shows the button you use).
- **Bosses that talk first** (Last Judge): the boss only comes in once every player finished the conversation.
- **A running boss stays with its owner** while that player still fights, so it no longer jumps between games.
- **Facing of newer enemies** (SpriteRenderer flip and Y rotation) is synced, so puppets look the way they move.
- **Sea of Sorrow** (game update of December 2026) is supported; its new progression is shared like the rest.

### Fixes compared to upstream

- **Sister Splinter:** the fight now ends when the boss is defeated (its spikes kept it "running").
- **Great Conchflies:** both drillers stay with one player, so the fight ends for everybody.
- **Trobbio:** no longer vanishes under the stage, or leaves a player held after his opening lines.
- **Phantom** (Exhaust Organ): the needle and the fog are where the boss is for every player, and every player can answer
  his guard and his last parry.
- **Coming back into a boss fight:** the boss keeps its phase when it passes to a player who joined late.
- **Widow:** the rage music plays for both players.
- **Attacks that go through a guard:** silk skills and the harpoon hurt a shielded enemy for every player, not only for the
  one whose game runs it.
- **Changing owner:** an enemy keeps the health its last owner saw (Muckmen of Bilewater healed), and one whose script fails
  for a player keeps following its owner.
- **Father of the Flame:** every hit counts for everybody, so the lanterns, the second phase and the end come at the same
  time in every game. Like other bosses it has more health in co-op. The wisps stay everybody's own.
- Boss detection ignores the HP scaling, so scaled normal enemies are not treated as bosses.
- Owner changes are logged with position and state, to find sync problems from the logs.

## Installation

1. Install [BepInEx 5](https://github.com/BepInEx/BepInEx) for Silksong.
2. Put `MultipleHornetsMod.dll` and `LiteNetLib.dll` into `BepInEx/plugins/MultipleHornets/`.
3. Every player needs the **same build**: different network versions refuse to connect.

Do **not** use it together with SSMP, BasicItemSync, BasicEnemySync, Silksong Co-op or upstream Multiple Hornets.
Back up your saves first (`%USERPROFILE%\AppData\LocalLow\Team Cherry\Hollow Knight Silksong`): the mod writes a small
playthrough marker into every save used for co-op.

## How to play

1. Press `F5` (in the main menu or in game) to open the menu and enter your name.
2. **Host:** press *Host*. With Steam running, friends can join from your Steam friend list (*Join Game*) or through
   *Invite Steam friends...*. Without Steam, others need your IP address and the UDP port (default `26960`) forwarded,
   or a VPN such as Tailscale or ZeroTier.
3. **Join:** use *Join Game* in Steam, or enter the host's address and port and press *Join*.
4. Load a save. Everyone plays on their own save, the mod keeps them in sync. The save the host loads decides the
   shared playthrough.

The host chooses in the menu what is synced (enemies, items, world, bosses, wishes, maps), whether enemy HP scales,
and whether the testing tools are available. Settings live in
`BepInEx/config/io.github.siroxcw.multiplehornetsmod.cfg`.

## Logs

Every game start writes a file to `BepInEx/MultipleHornets-logs/` (the last 10 are kept). When something goes wrong,
the files of all players of that session are what is needed to find out why.

A player who joins can tick *Share logs with host* in the `F5` menu (off by default). Their log then goes to the host at
every bench and on exit to menu (after a crash, the rest follows the next time they join the same host), into `BepInEx/MultipleHornets-logs/from-<player name>/` (the last 10 are kept).

## Known limitations

- Enemies target the player who owns them. Normal enemies go to whoever is closer or attacks them; a boss stays with
  one player while that player fights.
- Summons spawned a random number of times stay local to each player.
- Some end cutscenes (Last Judge, the Needolin scene after Widow) were not covered by the bot tests.
- Joining through Steam ignores a host password.

## Building

```
dotnet build MultipleHornetsMod.csproj -c Release -p:SkipPackage=true
```

`-p:SkipPackage=true` skips the Thunderstore packaging step. Without it the build also needs the Thunderstore CLI.

## Credits

- **[Multiple Hornets](https://github.com/SiroxCW/Multiple-Hornets)** by [SiroxCW](https://github.com/SiroxCW) and
  [phimaster0303](https://github.com/phimaster0303): the base of this fork (GPL-3.0).
- **[Silksong Co-op](https://github.com/Nirok85/silksong-coop-mod)** by Nirok85 and contributors (MIT): the parts
  listed under "Ported from the Silksong Co-op fork".
- **HKMultiplayerMOD** by Yesid Robayo (MIT): the idea for tracing spawned enemies.
- **Silksong Together** by Ceplargo (MIT): the boss list used for HP scaling.

See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for the licenses of the ported parts.

## License

GNU General Public License v3.0, like upstream Multiple Hornets. See [LICENSE](LICENSE).
