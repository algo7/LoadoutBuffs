# LoadoutBuffs

[![CI](https://github.com/algo7/LoadoutBuffs/actions/workflows/ci.yml/badge.svg)](https://github.com/algo7/LoadoutBuffs/actions/workflows/ci.yml)
[![Thunderstore](https://img.shields.io/badge/Thunderstore-LoadoutBuffs-blue)](https://thunderstore.io/c/valheim/p/Algo7/LoadoutBuffs/)
[![Hexium](https://img.shields.io/badge/Hexium-LoadoutBuffs-purple)](https://valheim.hexium.gg/mods/Algo7/LoadoutBuffs)

A client-side [BepInEx](https://github.com/BepInEx/BepInEx) mod for Valheim: **buffs** of extra "while worn" effects
and stats per equipment slot, picked in an in-game window (built with [Jötunn](https://github.com/Valheim-Modding/Jotunn)).
![The Buffs window](images/buffs-window.png)

What it does for players, the buffs file format and the console commands are in [package/README.md](package/README.md),
which is also the mod's Thunderstore and Hexium page. Changes: [CHANGELOG.md](CHANGELOG.md).

Made with AI assistance.

## Building

Needs the .NET SDK 8 (tests) and 10 (the ILRepack tool), and Valheim's game DLLs for compile-time references: by default
from a local Steam install (`~/.local/share/Steam/steamapps/common/Valheim`). BepInEx, HarmonyX and Jötunn come from NuGet
(`nuget.config` adds the BepInEx feed).

```sh
make test       # builds the plugin, then the unit tests and the hook check (no game needed at runtime, only its DLLs)
make package    # → Algo7-LoadoutBuffs-<version>.zip (manifest.json is generated from LoadoutBuffs.csproj)
make test MANAGED_DIR=/path/to/Valheim/valheim_Data/Managed    # game DLLs from elsewhere
```

Install the zip with r2modman ("Import local mod"), or copy `LoadoutBuffs.dll` into `BepInEx/plugins/`.
The Makefile looks for the SDK in `~/.dotnet`; pass `DOTNET=dotnet` if it's on your PATH.

## CI / CD

- **CI** (`.github/workflows/ci.yml`, every push and pull request): build, unit tests, the hook check and the zip as an
  artifact (`package-zip`). The game DLLs come from Valheim's free dedicated server (Steam app 896660, anonymous login):
  only its `Managed` DLLs, fetched with [DepotDownloader](https://github.com/SteamRE/DepotDownloader) (pinned,
  checksum-verified) in a few seconds; nothing from the game is committed. The run summary names the server build it
  tested.
- **Daily check** (`.github/workflows/daily.yml`, 06:00 UTC, or "Run workflow" in Actions): the same CI against the
  latest server, so a game update that breaks a hook turns it red within a day. GitHub switches it off after 60 days
  without repository activity; turn it back on under Actions → Daily check.
- **Hook check** (`tests/HookCheck.cs`): reads the built DLL and the game DLLs with Mono.Cecil and fails when a Harmony
  hook's target, its parameters, a member named in a string or a transpiler's insertion point no longer matches the
  game, or a target became small enough to be inlined.
- **Release** (`.github/workflows/release.yml`): the version comes from the git tag
  ([MinVer](https://github.com/adamralph/minver)); nothing else holds a version number. To release:
  1. add a `## X.Y.Z` section with the release notes to [CHANGELOG.md](CHANGELOG.md), **above the previous release's `##` section**
     (not appended at the end: the whole file is shown as the Thunderstore Changelog tab and on Hexium's versions page,
     newest first), and push it;
  2. tag the commit that has those notes: `git tag vX.Y.Z && git push origin vX.Y.Z` (the release stops if the tagged
     commit has no `## X.Y.Z` section);
  3. approve the run in the `release` environment: it creates the GitHub Release, then publishes the same zip to
     Thunderstore and Hexium in parallel (`tcli`, secrets `TCLI_AUTH_TOKEN` and `HEXIUM_AUTH_TOKEN` in the
     `mod-databases` environment).
- **Dependabot**: NuGet packages and GitHub Actions, weekly.

## Layout

```
LoadoutBuffs.csproj        net48 plugin; ILRepack merges YamlDotNet; Package target (zip + generated manifest)
src/                       plugin: entry, game glue, commands (lb_stats report), parry help
src/Bundles/               buffs: file, rules, stats, runtime, Harmony hooks, buff, window
example/                   first-run buffs file (embedded in the DLL)
package/                   mod page (Thunderstore and Hexium) and icon
tests/                     unit tests and the hook check (net8.0)
thunderstore.toml          Thunderstore publishing settings (tcli)
hexium.toml                Hexium publishing settings (tcli)
.github/                   workflows, Dependabot, the CI helper that fetches the game DLLs
```

## License

[MIT](LICENSE)
