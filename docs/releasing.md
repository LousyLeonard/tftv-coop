# Releasing

Releases are built on Lawrence's PC against the installed game (the repo has no game DLLs), so the build you play is the build you release.

## What players get

One zip, `tftv-<tag>.zip` (e.g. `tftv-coop-2026.12.14.zip`, about 215 MB: TFTV's own assets are 160 MB and MinGit 45 MB), holding a `TFTV` folder that players extract into `<game>\Mods`:
- `TFTV.dll` (+ `.pdb`), `meta.json`, `thumbnail.png`, `Assets\` (localization, textures);
- `mingit\`: portable git (the official MinGit from Git for Windows), so players install nothing else;
- `COOP-BUILD.txt` (tag, commit, MinGit version) and `COOP-README.md` (the repo README: install and setup).

The game DLLs the mod compiles against are not in it: each player's game has its own.

## Make one

With the game closed, everything committed on `coop`:

```powershell
powershell -ExecutionPolicy Bypass -File tools\make-release.ps1 -Publish
```

It:
1. checks you're on `coop` with no uncommitted changes (and, with `-Publish`, up to date with `origin/coop`);
2. fetches MinGit into `Dist\mingit` the first time (checked against GitHub's SHA-256; git-ignored);
3. rebuilds in Release against `D:\SteamLibrary\steamapps\common\Phoenix Point` (`-GameDir` to change), which also installs that build into TestMod;
4. zips `Dist` as `out\tftv-<tag>.zip` (tag `coop-<date>`, `-2`, `-3`... if taken; `-Tag` to choose);
5. with `-Publish`: tags the commit, pushes the tag, and creates the GitHub release with the zip, marked Latest (`gh`, logged in).

Without `-Publish` it stops after the zip and prints the commands to publish it by hand.

Then tell the group to update; everyone must run the same release. Test it yourself first: after the script, TestMod holds exactly the released build.

## After a game patch

The build compiles against whatever game is installed, so after a Phoenix Point patch just build and release again (and merge the matching upstream TFTV release into `coop` if there is one).

