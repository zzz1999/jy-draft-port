# JY DraftPort

[![Build and release](https://github.com/zzz1999/jy-draft-port/actions/workflows/release.yml/badge.svg)](https://github.com/zzz1999/jy-draft-port/actions/workflows/release.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

An unofficial Windows GUI for decrypting and re-encrypting Jianying draft JSON
files, with safe backups and native drag-and-drop export to compatible apps and
browser upload areas.

> JY DraftPort is not affiliated with, endorsed by, or supported by Jianying or
> ByteDance.

## Features

- Decrypts `draft_content.json` and `draft_meta_info.json` from a selected draft.
- Accepts plaintext files with names such as
  `draft_content_project-a.dec.json`,
  `draft_content.json.dec.json`, and browser-added suffixes.
- Re-encrypts both JSON files, restores their canonical names, and installs them
  into the selected draft directory.
- Publishes both files as one transaction and restores previous files if a
  replacement fails.
- Stores timestamped safety backups outside the Jianying draft directory.
- Lets both decrypted JSON files be dragged together or individually to a
  compatible browser upload control, Explorer, or another desktop application.
- Auto-detects common Jianying installation locations.
- Runs entirely on the local machine and does not upload draft data.
- Ships as one self-contained `JYDraftPort.exe`.

## Download

1. Open the repository's
   [Releases](https://github.com/zzz1999/jy-draft-port/releases) page.
2. Download `JYDraftPort.exe` from the latest release.
3. Double-click the file.

The release is self-contained and does not require a separate .NET
installation. Builds are currently unsigned, so Windows SmartScreen may ask for
confirmation on first launch.

## Requirements

- 64-bit Windows 10 or Windows 11.
- A local Jianying installation whose selected version directory contains
  `videoeditor.dll`.
- A local draft directory containing `draft_content.json` and
  `draft_meta_info.json`.

The native backend follows the compatibility range documented by
[`jy-draftc`](https://github.com/wenshui330/jy-draftc). Compatibility can change
when Jianying changes its internal DLL exports.

## Usage

### Shared setup

1. Select the Jianying version directory that directly contains
   `videoeditor.dll`, or use **Auto-detect**.
2. Select the draft directory that directly contains the two draft JSON files.
3. Close Jianying before replacing draft files.

JY DraftPort remembers these paths for the current Windows user.

### Decrypt a draft

1. Open the **Decrypt** tab.
2. Choose a persistent output directory.
3. Select **Decrypt Draft**.
4. Drag the combined result card to any compatible app or browser upload
   area, or drag either file row individually.

The output names include the draft directory name, for example:

```text
draft_content_MyDraft.dec.json
draft_meta_info_MyDraft.dec.json
```

### Re-encrypt and install edited files

1. Open the **Encrypt** tab.
2. Drop or browse for one `draft_content...json` file and one
   `draft_meta_info...json` file.
3. Choose the encrypted output directory.
4. Select **Encrypt & Install**.

Both inputs must be valid JSON. Encryption completes in a staging directory
first. Only after both files succeed are they published as:

```text
draft_content.json
draft_meta_info.json
```

The canonical files are written to both the selected output directory and the
selected Jianying draft directory.

## Backups and local data

Application data is stored under:

```text
%LOCALAPPDATA%\JYDraftPort
```

This directory contains settings, the extracted native backend, temporary work
directories, and timestamped backups. JY DraftPort never bundles or copies
`videoeditor.dll`; it loads the DLL from the Jianying directory selected by the
user.

## Build from source

Prerequisites:

- .NET 8 SDK
- MSYS2 MinGW-w64 with a 64-bit `g++`
- PowerShell 7 or Windows PowerShell 5.1

Build the unmodified native backend:

```powershell
.\scripts\build-native.ps1
```

Build and run the WPF application:

```powershell
dotnet run --project .\src\JYDraftPort.App\JYDraftPort.App.csproj
```

Run the dependency-free core test suite:

```powershell
dotnet run --project .\tests\JYDraftPort.Core.Tests\JYDraftPort.Core.Tests.csproj
```

## Release automation

Every push and pull request validates the managed projects. A tag matching
`v*` also builds the untouched C++ backend, embeds it into a self-contained
single-file WPF publish, generates `SHA256SUMS.txt`, and creates or updates the
matching GitHub Release.

```powershell
git tag v0.1.0
git push origin v0.1.0
```

The workflow can also be run manually from the GitHub Actions page to produce a
downloadable build artifact without creating a release.

## Architecture

- `src/JYDraftPort.App` — .NET 8 WPF desktop UI.
- `src/JYDraftPort.Core` — workflows, validation, process isolation, backups,
  and transactional publishing.
- `native/upstream` — an unmodified, license-preserving copy of the upstream
  `jy-draftc` Windows source.
- `tests/JYDraftPort.Core.Tests` — dependency-free integration-style tests.

The native executable is isolated in a short-lived child process because the
upstream implementation loads Jianying's C++ DLL and changes its process DLL
search state. In packaged builds, that executable is embedded in
`JYDraftPort.exe` and extracted to the current user's local application data
directory when needed.

## Legal and safety notice

Use this project only with local draft files that you are authorized to access
and modify. It is not intended to bypass licensing, account checks, cloud
authorization, copyright protection, or any commercial restriction. Keep an
independent backup of important projects.

## License and attribution

JY DraftPort is released under the [MIT License](LICENSE).

The native backend is derived from
[`wenshui330/jy-draftc`](https://github.com/wenshui330/jy-draftc) and remains
under its original MIT license and copyright notice. See
[`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md) and the files under
`native/upstream`.

