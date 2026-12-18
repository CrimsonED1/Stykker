# Stykker

Source of truth for the Stykker tools: local programs for your own machine, kept in one repository.
Each tool builds on its own and has its own README and license.

| Tool | Folder | What it does | License |
| --- | --- | --- | --- |
| **StykkerHub** | [`hub/`](hub/) | The hub: every Stykker tool in one window and one browser page, plus the system monitor (processor, memory, graphics, storage, network) | BUSL-1.1 |
| **StykkerSYS** | [`sys/`](sys/) | Process list: CPU, memory and GPU per process, with end, priority and open file location | BUSL-1.1 |
| **StykkerLLM** | [`llm/`](llm/) | Monitor and control center for local LLM servers (llama.cpp, Ollama, LM Studio, vLLM) | BUSL-1.1 |
| **StykkerCmd** | [`cmd/`](cmd/) | Two-panel, keyboard-first file manager for Windows and Linux | BUSL-1.1 |
| **Stykker Starter** | [`starter/`](starter/) | Runs programs from a source folder as local copies and keeps them up to date | BUSL-1.1 |
| **StykkerMeshShare** | [`meshshare/`](meshshare/) | A shared folder on every PC, synced between the PCs without a central server; the phone opens it in the browser | BUSL-1.1 |
| **Stykker Display** | [`display/`](display/) | Turns single displays (a TV) on and off from the tray and keeps the choice across restarts | BUSL-1.1 |
| **StykkerZip** | [`zip/`](zip/) | Finds the broken part of a split ZIP archive (.z01, .z02, … .zip) with 7-Zip, for Windows and Linux | BUSL-1.1 |

The license of a tool is the `LICENSE` file in its folder. Since 2026-11-21 every tool is under the Business Source License 1.1 with the terms of StykkerLLM (personal and non-commercial use allowed, Apache-2.0 four years after a release), because the hub ships them together with StykkerLLM. Versions published before that date stay under the license they were published with (Apache-2.0). The shared code in `shared/` stays under Apache-2.0: the tools under BUSL-1.1 may use it, and others may reuse the building blocks.

Working on the code, by hand or with a coding agent: read [`AGENTS.md`](AGENTS.md) first.

[`shared/`](shared/) holds the code the tools share (`Stykker.Shared`, C#, see its [README](shared/README.md)) and the design system they are styled with ([`shared/design-system/`](shared/design-system/)).

## Build

Each tool has its own solution:

```bash
dotnet build cmd/StykkerCmd.slnx
dotnet build hub/StykkerHub.slnx
dotnet build sys/StykkerSys.slnx
dotnet build llm/StykkerLlm.slnx
dotnet build starter/StykkerStarter.slnx
dotnet build meshshare/StykkerMeshShare.slnx
dotnet build display/StykkerDisplay.slnx
dotnet build zip/StykkerZip.slnx
dotnet build shared/Stykker.Shared.slnx
```

Tests run per test project with `dotnet test`, e.g. `dotnet test hub/tests/StykkerHub.Tests`. If a run stops with "Failed to negotiate protocol" (German: "Fehler beim Verhandeln des Protokolls"), an older StykkerLLM or StykkerHub was running: its server discovery sent `GET /props` to the short-lived port on which `vstest.console` waits for `testhost`, and the test run lost that port. Current builds skip the .NET test platform. With an older build running, stop it or run the tests again; deleting `testhost.exe` or turning off the app host only changes the timing.

The browser checks and screenshots of StykkerHub and StykkerSYS run from their `tools/` folders with Node.js and Google Chrome. Run `npm install` once in `hub/tools` and in `sys/tools`.

## History

The folders were imported with `git subtree` from the individual repositories Stykker-CMD, Stykker-HUD and
Stykker-LLM. Their commits keep their original hashes, so the history of each tool is reachable from here; the
individual repositories were deleted in December 2026.

StykkerSYS was split out of the HUD (now `hub/`) in October 2026. The earlier history of the process code is under the old folder `hud/`. In November 2026 StykkerHUD was renamed StykkerHub (folder `hub/`).

[`legacy/`](legacy/) is not part of the suite: experiments for old systems (Windows NT 4.0 in VirtualBox, see
[`legacy/nt4/README.md`](legacy/nt4/README.md)). It was copied in December 2026 from
[Stykker-legacy](https://github.com/CrimsonED1/Stykker-legacy) without its history, with host names, network
addresses and local paths replaced by placeholders; its history stays in that repository. It has no license file yet.
