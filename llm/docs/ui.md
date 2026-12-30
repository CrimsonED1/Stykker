# User interfaces

There is **one** interface that controls everything: the **web UI** (Razor pages in `src/StykkerLlm.Server/Components`). It
is shown in any browser, on the phone and in the app window **StykkerUI**. The terminal program **`stykker`** is a **display
only**: it shows the state and sends the user to the web UI for anything that changes something (key `w`).

## Web UI (areas, in this order)

| # | Area | Where |
|---|---|---|
| 1 | Header: name, main pages, search, ☰ menu at the right (other pages; display: layout, labels, **Hardware bar**, effects, **Alerts** per browser; *Free VRAM* and *Stop server*, both ask first), two columns on a wide window, tiles in a sheet from below in the compact view. Menus are `popover` elements (`.pop` in `app.css`): Escape or a click beside them closes them, links and `data-shut` close them in `ui.js`; tab title and favicon show t/s or a lost server | header bar |
| 1a | Hardware column at the right of every page from 1101 px (`Components/HwRail.razor`): VRAM, GPU, CPU, RAM, fullest drive, disk I/O, network, GPU temperature, folded (72 px: symbol and value) or unfolded (280 px: name, bar, history, VRAM and RAM per program, a hint when a model server reads hard from a drive); it stays in view while the page scrolls; the fold button sets the state per browser (`html[data-hw-rail]`, anchor `#hw`). Up to 1100 px: the same eight fields as a bar at the top of every page (`HwMiniBar`, `Core/MiniBar.cs`, draft `docs/design/minibar-preview.svg`), on the phone VRAM, GPU, temperature and *+5*. Fields link to `/gpu`, the hardware (`#hw`) and `/disks`; a faint line of the last 60 readings behind each (`MiniHistory`); off with the switch in ☰ (no column, no bar) | every page, including the Monitor |
| 1b | Phone (≤ 640 px): the main pages as a fixed bar at the bottom with symbols | every page |
| 1c | Messages for activity events (restart, idle unload, finished tests and benchmarks) with *Show* → `#activity`; not on the Monitor, not for a crash (banner) | every page except the Monitor |
| 1d | Monitor layout from 1101 px: running servers across the full width; below them saved profiles next to proxy and activity; then recent requests and history across the full width. Up to 1100 px one column in that order | Monitor |
| 2 | Status line + notice line (proxy, persistent hints with *Dismiss*, *Open log*) | top of Monitor |
| 3 | Saved profiles (start with pre-check, bench, edit, remove, start script download) | Monitor |
| 4 | Running servers (t/s, slots, chips, proxy chip, record, details, save, stop, **Prompt**; prompt t/s and time to first token, idle time with unload countdown) | Monitor cards, `/serverdetail/{key}` |
| 4b | Details page: header with backend, status and chips (address, port, context, slots, PID, clients) and actions; figures (t/s now with history, prompt t/s and first token, generated, VRAM/RAM, idle); options as pairs, full command line to open and copy; process, /props and model as a list (`Pages/Server.razor`) | `/serverdetail/{key}` |
| 4a | Model view: name, phase now, MoE experts k of n with active parameters, layer strip GPU/CPU (attention above, experts below; from `-ngl`, `--cpu-moe`, `--n-cpu-moe`, `-ot`), slots, requests through the proxy (thinking, answering, tool) (`Core/ModelAnatomy.cs`, `Components/ModelView.razor`); chip *k/n* on the card; *Storage*: load mode, buffers from the load log, mapped part in RAM, hard page faults, reads from the model's drive while paging (`Core/ModelPaging.cs`) | `/serverdetail/{key}` |
| 5 | GPU (load, VRAM, power, temp, clocks, throttling, VRAM per program) | hardware column (right, 1a), `/gpu` |
| 6 | System (CPU, RAM per program) | hardware column (right, 1a) |
| 7 | Recent requests (ttft column, filter *problems*, *Show more*, download `requests.csv` and `proxy.csv`) | Monitor |
| 8 | History with search, start again, save, forget; start script download on the details page | Monitor, `/history/{key}` |
| 8a | Activity: crashes with cause, restarts, idle unloads, finished model tests and benchmarks, with time | Monitor |
| 9 | Model tests: Runs, Results, Catalog, Models | `/runs`, `/results`, `/catalog`, `/models` |
| 10 | Benchmarks, recordings, compare | `/bench`, `/recordings`, `/compare` |
| 10a | Recording details: figures, segments (one model on one server, from start to restart) with a bottleneck assessment (GPU-, CPU-, RAM-bound, PCIe link), charts over time (t/s, GPU load, power, CPU system/server, RAM, VRAM, context, PCIe, clock) with segments as bands and marks as dashed lines (`Core/RecordingAnalysis.cs`, `Core/RecordingChart.cs`) | `/recording?f=…` |
| 11 | Phone access: Home/VPN switch, six-digit code + QR, approve a device that shows a code, devices and roles | `/phone`, `/approve` |
| 12 | Model hosts: pairing code, per-host cards (GPU, servers, model files, start/stop), host servers on the monitor | `/hosts`, Monitor |
| 13 | Prompt tester with tools (read, list, write, edit, cmd/PowerShell; approve per call); answers as Markdown with copy, figures per answer, compare two models side by side | `/prompt` |
| 13b | Image, sound, speech and video models: found and saved under Models (`MediaModels.razor`) or on the monitor below the saved profiles (`MediaCards.razor`, *Use in Prompt*), used on the Prompt page (`MediaPanel.razor`) with uploads, progress, players and saved results (`media/` in the data folder), several versions of an image or sound, an image as template or as start of a video, saved voices, *Load*/*Unload* to keep a model on the card between jobs (not Wan; `MediaStudio.Keep.cs`), the number of images as eight buttons beside *Create*, results as a gallery with the newest job as one block and *Reuse prompt* beside it, a tap opens a result large with all its buttons (`MediaView.razor`), template with preview and *Undo*, the form kept per device (`stykkerDraft`, ui.js), small previews (`?thumb=1`, made by `media_run.py`), on phones the settings behind the model button and a slim bar with *Create* once the input is scrolled away (`html[data-md-away]`, ui.js), looping videos, names and a filter for results, tabs for the kind above the form (`PromptPage.razor`), image to 3D with TRELLIS.2 (`MediaStudio.Program.cs`) and a small viewer of our own (`Media3D.razor`, `model3d.js`, draws only on changes) | `/`, `/models`, `/prompt?server=media:{id}` |
| 14 | Settings: theme, limits, *Keep the server running*, servers by URL, about | `/settings` |
| 15 | Bug report: zip with logs, settings, state (no secrets) + GitHub issue link | `/bugreport` |
| 16 | Keyboard shortcuts (`?`), empty pages with the next step | everywhere |

## UI top 10 (Dec 2026)

What the ten ideas of the UI round added, and where the logic lives:

| # | What | Where |
|---|---|---|
| 1 | **Memory and context balance per server:** a bar *weights · kv · buf* under the chart (weights from the load log, else the GGUF header; KV cache estimated for the set context; buffers = the rest of the measured VRAM), with *+Nk ctx would fit* / *no headroom* / *model max ctx* from the VRAM free now. One context bar per slot instead of the slot tiles: prompt from cache (hatched), prompt read, generated, free (outline), *3.1k / 8k*, *near limit* from 90 % (`CtxPressure.NearlyFull`, the same threshold as everywhere) | `Core/MemoryBudget.cs` (`MemoryBudget`, `SlotBar`), `ServerCard.razor` |
| 2 | **Card chart as an instrument:** the time axis spans the samples there are (at least 60 s) so the curve fills the width; scale top/middle/0, dashed *avg* line (active samples), a glowing mark with the number on the peak, under it an 8 px request lane (one bar per request from the log, running ones with a bright edge, cancelled or cut off in amber). The end point flashes once per new value (not in the window) | `Core/SparkChart.cs`, `ServerWatcher.RequestSpans`, `ServerCard.razor` |
| 3 | **Fit calculator** (*Start with…*, wrench on a profile tile): sliders for context, GPU layers, experts on CPU (MoE only) and KV cache type; a stacked bar weights / KV cache / buffers against *free now*, the verdict (*Fits, 3.1 GB left* / *Over by 2.4 GB*), a mark *fits up to 24k* and the button *Max context that fits*; the pre-check as a list (file, port, VRAM, RAM; word and symbol) with repairs (*Use port 8083*, *Max context that fits*); the command line that will run; *Start* (one-off) or *Save to profile and start* (action `start.with`). Hovering a profile tile shows the same verdict as a ghost block. All values are estimates from the GGUF header | `Core/FitCalc.cs`, `Core/Preflight.cs`, `LlamaServerArgs.WithValue`, `Components/FitDialog.razor` |
| 4 | **Failed start and crash with fix buttons:** the lost banner names the cause in one sentence (with the buffer size llama.cpp could not get) and offers *Retry with 16k context* (from the fit calculation, else half), *Retry with experts on CPU* (MoE) or *Retry with fewer GPU layers*, *Retry on port 8083*; each starts the profile once with that change (`start.with`). Several losses stay as a stack (*+2 more*, up to 5, each with its own fixes and dismiss). A failed start stays on the profile tile with the same sentence and buttons. Titan: hazard stripe on the left. Debug switch `--sim-crash` lets two simulated servers crash for screenshots | `Core/CrashFix.cs`, `EngineHost.Losses`, `MainLayout.razor`, `Monitor.razor` |
| 5 | **Restart, Restart with, Swap model on the card** (↻ next to stop, llama.cpp servers started with a known command line): a menu over the card with *Restart* (same arguments), *Restart with…* (context, slots) and *Swap model…* (another saved profile). One question, then the start checks (missing file, memory, API key) while the old server still runs; only then stop, wait for the port, start on the **same port** (`--port` is written down if it was the default), so the proxy keeps its target. A status band *Stopping → Loading · 12 s → Ready* (or *Restart failed: …*) on the card, or in its place while the server is away | `Core/RestartBoard.cs` (`RestartBoard`, `RestartPlan`), `LaunchCoordinator.RestartAsync`, action `restart`, `Components/RestartBand.razor` |
| 6 | **Start sequence with phases:** while a llama.cpp server starts (profile tile) and loads (card), a band *Process → Weights → Context → Warm-up → Ready* read from its log, a progress bar and *about 12 s left · last start 40 s* from the last start of this profile (`HistoryEntry.ReadySeconds`, with the longest of the last ten starts from `ReadyTimes`, because cold and warm starts differ a lot; the load time then stays on the card, the profile and in the history; first start: *no estimate yet*, the bar then moves by phase). At ready the card lights up once (1.4 s) and the t/s display flashes once at the first token; no animation in the app window or with reduced motion. Simulator: a started profile now loads for 24 s with log lines | `Core/StartSequence.cs`, `ServerWatcher.ReadyAt/FirstTokenAt`, `Library.RecordReady`, `Components/StartSeq.razor` |
| 7 | **Profiles from the running card:** *Save* on a card whose server runs with other arguments than its saved profile (same program and model) opens *Save profile* with the changes (*ctx 16k → 32k*, *-ngl 99 → 40*, *+ -fa*, *− --mlock*) and *Update profile*, *Save as new profile* or *Save as variant* (fast / long context / low VRAM, suggested from the change). Variants stand indented under their profile with a chip. Star on a profile tile = favorite (up to 9); favorites stand as chips above *Running*, keys **1–9** start one or jump to its card | `Core/ProfileDiff.cs`, `Profile.Variant/VariantOf/Favorite`, actions `save` (mode) and `profile.favorite`, `Components/SaveDialog.razor`, `ui.js` |
| 8 | **Health finding on top:** one line above the running cards with a word and symbol (*OK*, *Check*, *Problem*), the most important sentence and one button (e.g. *VRAM is full (0.0 GB free) and Ollama keeps llama3.2:3b loaded.* → *Unload Ollama (2.0 GB)*), a jump to the card concerned and *+N more*. Sources are the existing hints: lost server (10 min), spill into shared memory, full VRAM with an idle Ollama model, paging, context ≥ 90 %, slower than usual. Cards concerned get the warning stripe (now also in Dark). On the phone the line sticks to the top as the glance head | `Core/HealthCheck.cs`, `Monitor.razor` |
| 9 | **Live requests and waterfall:** above *Recent requests* a *Live* block with one row per running request through the proxy: client, server, phase band (frame = waiting, dashed = thinking, full = answering, box = tool call with its name), phase word, tokens, t/s, age. The proxy now remembers the phases of a request (`ProxyLiveState.Past`). An opened table row shows a waterfall *wait → prompt (reused share) → generate* with durations. The table has a *Client* column (symbol and name) and a result word (*ok*, *cancelled*, *ctx full*, *timeout*, *error*). Simplified: no *Stop* per live request (the proxy has no way to cancel one) | `Core/RequestLive.cs`, `ProxyLive.cs`, `Monitor.razor` |
| 10 | **Benchmark verdict:** each result starts with one sentence (*Fast enough for chat. 38 t/s, prompt 900 t/s, limit: long context (52 → 24 t/s).*; medians of the single-request tests, a limit only when the results show it) and two delta chips against the previous run of the same setup (*gen +8 %*, *prompt −3 %*). While a benchmark runs, one cell per chosen context size fills with its t/s. A profile tile shows *Since last edit: gen +8 %, prompt −3 %* once there is a run after the last change of its arguments (`Profile.ArgsChangedAt`). The t/s over context curve already existed | `Core/BenchVerdict.cs`, `Bench.razor`, `Monitor.razor` |
| 11 | **Titan as an instrument** (Spacepunk Titan only, CSS): display windows (t/s, profile t/s, health line, start sequence, restart band, benchmark cells, proxy address …) get a fine static phosphor raster and a hard inset edge, units in amber; section titles are punched plates with two screw dots. Status lamps share one transition (`--t-lamp`: on in 150 ms with overshoot, `--t-afterglow`: 1.5 s afterglow when going out); a lost server card falls to grey in one step. The wordmark diamond shows the connection in every theme: bright when connected, dimmed outline with *disconnected* while Blazor reconnects (`ui.js` watches Blazor's own reconnect overlay). Nothing endless; no transitions in the app window. Dark unchanged | `app.css` (Titan part), `MainLayout.razor`, `ui.js` |
| 13 | **Start card for the empty Monitor:** with no server the Monitor shows *Nothing running yet* with three ways: *Start a model from a file* (up to five GGUF from the models folder, scanned in the background at most every 5 minutes; *Start…* saves a profile for the file and opens the fit calculator), *Connect Ollama, LM Studio or vLLM* (*Add server* → Settings) and *I already started one* (*Looking for servers … last check N s ago*). Below *Setup N of 5 ready*: GPU, llama-server (path or PATH), models folder, proxy, phone, each as word and symbol with a button; gone when all are ready or after *Dismiss* (`AppSettings.SetupDismissed`). Debug switch `--sim-empty` starts the simulator without servers | `Core/SetupCheck.cs`, `ServerRegistry.LastScan`, `Monitor.razor` |

## Calmer cards and effects (Dec 2026)

- **Idle servers in one row:** after two minutes without a token or prompt a card shrinks to name, loaded model, held VRAM
  and actions; it opens by itself (and lights up once) when work arrives, or with the arrow. By the clock, not by samples,
  because Ollama and LM Studio are polled less often; servers of a model host count samples (`Core/CardFold.cs`).
- **Main figures first:** VRAM/RAM, context, slots or models, queue, avg t/s. *All figures* shows the rest on every card,
  remembered per browser (`html[data-card-more]`, `ui.js`).
- **Phone:** proxy and history are folded until opened.
- **Ranking:** rank and model stay in view while the table scrolls sideways; when every row has the same machine its name
  stands above the table instead of in a column (`EvalView.OnlyMachine`).
- **Effects** (switch *Effects* in ☰, per browser, `html[data-fx]`, on by default): drifting background that gets brighter
  while a server works (Dark), a light running around busy cards at a pace that follows the t/s, a sweep over the chart, a
  ring at each new value, gloss on live requests and hardware bars, a light under the mouse. Moves only `transform` and
  `opacity`. None of it in the app window (`html.shell`) or with reduced motion.

## Terminal display (`stykker`)

Read-only view of the server state (`StateSnapshot`): no input line, no commands, no options in a release build.

| Shown | Keys |
|---|---|
| Header with clock, GPU, system | – |
| Running servers: state dot, name, port, sparkline, t/s, VRAM, slots, queue | `↑` `↓` pick, `Enter`/`d` details |
| Web address: local, every network address, Tailscale marked | `w` opens the browser signed in (pair URL with the code) |
| Panels: code + QR, recent requests, memory per program, details, help | `c`, `r`, `m`, `d`, `?`; `Esc` closes; `q` quits |

One-shot commands: `stykker status` (the header once), `web`, `stop`, `bugreport <text>`, `help`, `version`.
The display starts the server when none runs and holds it while open (`ServerSource`); tests and the debug switch `--sim`
feed it from the simulator (`SimSource`).

## Rules

- All text from `src/StykkerLlm.Core/Strings*.cs` (English).
- Every form field has a name: a label connected with `for`/`id`, an enclosing label or `aria-label` (test N111). An empty page says what will appear there and the next step (`EmptyState`).
- No logic in pages: actions (`ActionApi`) and state (`StateJson`) only. A new function goes into the web UI; the terminal
  display only gets it if it is something to *look at*.
- A component that reads live values from `Host` needs its own timer or gets `Tick="Host.Engine.Ticks"`: Blazor skips a
  component whose parameters did not change when the page around it is drawn again (test N142).
- A frozen page must not pass for a live one (`wwwroot/stale.js`): the layout counts up `.page[data-beat]` with every drawing.
  If it stands still for 10 s on a visible page, or Blazor gives up (`#blazor-error-ui`), the page shows *Display is out of
  date* and reloads: only when `/api/ping` answers, at most three times in five minutes, never over typed text, an open
  dialog or a chat. If only the measurements stand still (`data-tick`), it says so and does not reload. If the browser stops
  drawing pictures, it reloads once. Reason and last page error go to the server log through `POST /api/pagelog`.
- Themes: *Dark* and *Spacepunk Titan* in `Core/ThemeCatalog.cs` (the terminal's colors and the window's login and dialog pages),
  plus *System* (`ui.js` picks by `prefers-color-scheme`). The web UI reads its colors, radius and glow from the design system's
  `shared/design-system/tokens.css` under `html[data-theme]` (one source, see `shared/design-system/README.md`); the terminal
  uses the colors of `Tui/Palette.cs`. Titan's shapes (joints, plates, chamfer, hazard stripes) live
  in the Titan section of `app.css`. Design reference: `docs/design/mockup-7.html`, plan `docs/plan-ui-redesign.md`.
- Symbols: one sprite (`Components/IconSprite.razor`), used via `<Icon Name="…" Title="…" />`; a value a backend does not
  report keeps its place as a muted "–" with the reason in the tooltip. A state is never shown by colour alone.
- The window renders without GPU (`html.shell`): no endless animations, blur or large soft shadows there; static glow is fine.
