# StykkerZip

Finds the broken part of a split ZIP archive (`name.z01`, `name.z02`, …, `name.zip`). 7-Zip only says which *files* fail their CRC check; StykkerZip tells you which *part* to download again. Part of the Stykker suite. Runs on Windows and Linux.

## Use

Click **Choose a part and check…** and pick any part of the archive. StykkerZip collects all parts with the same name, runs `7z t` on the archive and shows:

- **Parts:** every part with its size, the number of broken files in it, and a verdict. **SUSPECT** marks the part to download again.
- **Broken files:** each file 7-Zip rejects, with the error and the part(s) it lies in.
- **7-Zip output:** the full output of the test.

The window uses the Stykker design system (`Dark` and `Spacepunk Titan`); the button at the top right switches the theme, and the choice is kept. A part given on the command line (or dropped on the program) is checked at start.

The verdicts:

| Situation | What StykkerZip says |
|---|---|
| All files pass | Everything is OK. |
| A part is smaller than the other `.zNN` parts | That part is SUSPECT (incomplete download). |
| Broken files, all parts the right size | The part holding the most broken files is SUSPECT. |
| A part is missing from the sequence | Missing part: `name.zNN` |
| The end of the last part is unreadable | The last part (`.zip`) is probably broken: it holds the table of contents. |

A broken file that lies across the border of two parts names both. Without checksums from the source of the download, that cannot be narrowed further.

## Requirements

- .NET 10 runtime
- 7-Zip: on Windows under `Program Files\7-Zip`, on Linux `7z`, `7zz` or `7za` in the `PATH` (package `7zip` or `p7zip-full`).

## How it works

7-Zip reports the offset of a file in a split archive relative to its own part and does not say which part that is. StykkerZip therefore reads the central directory itself (`ZipDirectory.cs`, ZIP64 included): each entry carries its disk number and offset, which gives its position in the joined stream. The number of parts comes from the end record, so a missing part is noticed even when it is the last `.zNN`.

## Layout

| Path | What it is |
|---|---|
| `src/StykkerZip.Core/` | `Analyzer` (find the parts, run 7-Zip, match errors to parts, verdicts), `ZipDirectory` (central directory of a split ZIP), `SevenZip` (find and run 7-Zip). No UI. |
| `src/StykkerZip.UI/` | `StykkerZip`, the Avalonia window. |
| `tests/StykkerZip.Tests/` | xUnit tests on real split archives built by `SpannedZip`: intact, flipped byte, truncated part, missing part, broken end. Tests that need 7-Zip are skipped without it. |

## Build

```bash
dotnet build zip/StykkerZip.slnx
dotnet test zip/StykkerZip.slnx
```
