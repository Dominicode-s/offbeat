# Offbeat

A training companion for osu! players. Find the right offset for your hardware, drill streams and rhythm with accurate timing, and track your progress.

Offbeat is an independent project. It is not affiliated with or endorsed by osu! or ppy Pty Ltd, and it never reads, writes or interacts with the osu! game process.

> Status: early development. Nothing to download yet.

## Building

Requires the .NET 10 SDK (see `global.json`). Windows is the supported platform.

```sh
dotnet build Offbeat.slnx
dotnet test Offbeat.slnx
dotnet run --project src/Offbeat.Desktop
```

Visual tests open in the osu-framework test browser:

```sh
dotnet run --project tests/Offbeat.Game.Tests
```

A release build is one self-contained exe:

```sh
dotnet publish src/Offbeat.Desktop -c Release -r win-x64 -o dist
```

## Releasing

Push a version tag (`git tag v1.2.0 && git push origin v1.2.0`). The Release workflow tests, publishes, zips the exe with
its licences as `Offbeat-win-x64.zip`, writes its SHA-256 next to it, and creates the GitHub release with generated
notes. A tag with a suffix (`v1.3.0-beta.1`) becomes a pre-release.

Installed copies ask GitHub for the latest release once a day (players can turn this off on the Home screen), offer it,
download it, check it against its SHA-256, and swap it in on restart. Builds without a version tag are 0.0.0 and never
update. The exe isn't code-signed yet, so Windows SmartScreen warns on first run.

## Layout

| Path | What |
|---|---|
| `src/Offbeat.Core` | Pure logic shared with the server: clock, scoring, drill generation |
| `src/Offbeat.Game` | The game: screens, UI, drills |
| `src/Offbeat.Desktop` | Windows entry point and platform code |
| `src/Offbeat.Resources` | Embedded fonts, sounds and textures |
| `tests/Offbeat.Core.Tests` | Unit tests for Core |
| `tests/Offbeat.Desktop.Tests` | Raw Input parsing and live Windows input tests |
| `tests/Offbeat.Game.Tests` | Visual tests |

## License

[MIT](LICENSE). The bundled fonts, Offbeat Sans and Offbeat Mono, are IBM Plex Sans and IBM Plex Mono under the [SIL Open Font License](src/Offbeat.Resources/Fonts/LICENSE.txt); release builds include it in `licenses/`. Offbeat is built on [osu-framework](https://github.com/ppy/osu-framework) (MIT). Audio uses [BASS](https://www.un4seen.com/), which is free for non-commercial use only; Offbeat is free and must stay that way unless a BASS licence is bought.

## Contributing

Work is tracked in [issues](https://github.com/Dominicode-s/offbeat/issues), grouped by milestone. Branches are named `<type>/<issue>-<slug>`, for example `feat/3-raw-input`, where type is one of `feat`, `fix`, `chore` or `docs`. Code style is enforced by `.editorconfig`; run `dotnet format Offbeat.slnx` before committing.
