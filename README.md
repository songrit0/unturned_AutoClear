# AutoCleanup — Unturned RocketMod Plugin

Server-side **timed cleanup of dropped items**. Deletes items that fall from
**players** and **zombies** after a configurable lifetime, and **never touches
naturally map-spawned loot**.

| | |
|---|---|
| Unturned | 3.x |
| RocketMod | 4.9.3.18 |
| Target framework | .NET Framework 4.8 |
| Dependencies | 0Harmony.dll 2.2.2 (ship to `Rocket/Libraries/`) |

---

## ⬇️ Download (server owners)

No build needed — compiled DLLs are in this repo:

- **[➡️ AutoCleanup.dll](https://github.com/songrit0/unturned_AutoClear/raw/main/dist/AutoCleanup.dll)** → `Rocket/Plugins/AutoCleanup/`
- **[➡️ 0Harmony.dll](https://github.com/songrit0/unturned_AutoClear/raw/main/dist/0Harmony.dll)** → `Rocket/Libraries/` (skip if your server already has Harmony)

Start the server once, edit `AutoCleanup.configuration.xml`, then `/rocket reload`.
Players install nothing — 100% server-side.

---

## How it classifies items

Unturned tags every ground item with `ItemData.isDropped`:

- `isDropped == false` → **natural map / loot-table spawn** → **never tracked, never deleted**
- `isDropped == true` → a real drop. We then read the live call stack (the
  `onItemDropAdded` event fires synchronously inside `ItemManager.dropItem`):
  - a `SDG.Unturned.Zombie` frame on the stack → **ZombieDrop** (default 120s)
  - any other origin (manual drop / death drop) → **PlayerDrop** (default 300s)

Only player/zombie drops are stored, in a dictionary keyed by `instanceID`. The
cleanup loop walks that dictionary only — it never scans the whole world.

---

## Install

1. Build (see below) or grab `dist/AutoCleanup.dll` + `dist/0Harmony.dll`.
2. Copy them to:
   ```
   <server>/Rocket/Plugins/AutoCleanup/AutoCleanup.dll
   <server>/Rocket/Libraries/0Harmony.dll      <-- dependency (only if your server doesn't already have Harmony)
   ```
3. Start the server once → RocketMod generates `AutoCleanup.configuration.xml`.
4. Edit the config, then `/rocket reload` (or restart).

> **Why Harmony:** Unturned's `onItemDropAdded` event does not fire on a
> dedicated server, so drops are captured via a Harmony postfix on
> `ItemManager.dropItem` instead (runs server-side, reliably).

### Permission
```xml
<Permission Cooldown="0">autocleanup.run</Permission>
```

---

## Configuration (`AutoCleanup.configuration.xml`)

```xml
<AutoCleanup>
  <Enabled>true</Enabled>
  <CheckIntervalSeconds>30</CheckIntervalSeconds>
  <PlayerDropSeconds>300</PlayerDropSeconds>
  <ZombieDropSeconds>120</ZombieDropSeconds>
  <IgnoreMapItems>true</IgnoreMapItems>
  <DebugLogs>true</DebugLogs>
</AutoCleanup>
```

| Key | Default | Meaning |
|-----|---------|---------|
| `Enabled` | true | Master on/off |
| `CheckIntervalSeconds` | 30 | How often the cleanup loop runs |
| `PlayerDropSeconds` | 300 | Lifetime of player-dropped items |
| `ZombieDropSeconds` | 120 | Lifetime of zombie-dropped loot |
| `IgnoreMapItems` | true | Never track/delete natural map spawns (`isDropped == false`) |
| `DebugLogs` | true | Verbose `[AutoCleanup]` console logs |

---

## Commands

| Command | Alias | Permission | Description |
|---------|-------|------------|-------------|
| `/autocleanup` | `/acleanup` | `autocleanup.run` | Run a cleanup pass now (removes already-expired drops) and report the count |

Config reload: use RocketMod's built-in `/rocket reload`.

---

## Build

This machine has the .NET *runtime* but no .NET *SDK*, so build with the bundled
`build.cmd` (calls the Roslyn `csc` directly — no SDK needed):

```
build.cmd
```
Output: `dist\AutoCleanup.dll`.

With a .NET SDK installed, `dotnet build AutoCleanup.csproj -c Release` also works.

---

## Expected console logs

```
[AutoCleanup] Loaded. interval=30s player=300s zombie=120s ignoreMap=True debug=True
[AutoCleanup] Registered PlayerDrop -> delete in 300s
[AutoCleanup] Registered ZombieDrop -> delete in 120s
[AutoCleanup] Skipped natural map item
[AutoCleanup] Deleted expired item
[AutoCleanup] Cleanup removed 4 expired drop(s); tracking=12
```

---

## Notes / runtime assumptions to verify in-game

- **Zombie vs player split** relies on the `Zombie` frame being present on the
  stack when the drop is registered. If a future Unturned build drops zombie
  loot asynchronously, those items fall back to the **PlayerDrop** timer (still
  cleaned, just later). Map items are excluded by `isDropped`, independent of
  this, so they are never at risk.
- Picked-up items are validated lazily: if a tracked item no longer exists at
  cleanup time it is skipped and its tracking entry removed.

MIT.
