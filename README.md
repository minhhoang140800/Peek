# Peek

Fast, minimal photo and video viewer for Windows 11, written in Rust.
Free, no ads, no account.

Peek is a fork of [towavue](https://github.com/sheetau/towavue) by sheeta
(Apache-2.0). The original README is kept in [docs/TOWAVUE-README.md](docs/TOWAVUE-README.md).

## Install and update

Download `Peek-Setup.exe` from [Releases](https://github.com/minhhoang140800/Peek/releases).
It installs per user (no admin prompt). Peek checks GitHub for new releases
automatically; **Help > Settings > Check for updates** checks immediately.

**Make Peek the default app:** Help > Settings > *Make Peek the default app*.
Windows opens Peek's own Default apps page, where one **Set default** button
applies Peek to every supported type. (Windows does not allow apps to change
defaults silently.)

## What Peek adds to towavue

- Peek name, icon and separate settings folder (`%APPDATA%\Peek`, `%LOCALAPPDATA%\Peek`),
  so it can run next to towavue.
- Folder order: follows the open Explorer window's order; when the file was
  opened from another file manager (no Explorer window), shows newest modified first.
- Settings dialog with default-app and update actions; updates from this repository's releases.

## Build

Requirements: Visual Studio 2022 Build Tools (Desktop development with C++, Windows SDK),
LLVM, rustup, Git, Inno Setup 6. See [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md).

```powershell
.\Publish.ps1 -NoPush        # build dist\Peek-Setup.exe only
.\Publish.ps1                # build, push main, publish a GitHub Release
```

## License

Apache-2.0. See [LICENSE-APACHE](LICENSE-APACHE) and [NOTICE](NOTICE).
FFmpeg is used under its own license; see the `licenses` folder of an installed copy.
