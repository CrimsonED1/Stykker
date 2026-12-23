# Stykker.Shared

Code that the Stykker tools share. It is a library, not a program: nothing in it starts by itself. Each tool references it as a project, so a change here reaches every tool when that tool is built.

## What belongs here and what does not

Only common parts belong in `shared/`.

| Belongs here | Does not belong here |
|---|---|
| Code that at least two tools use now | Code that only one tool uses; it stays in that tool's folder |
| Code that would otherwise be copied from one tool to another | Code that a second tool might need one day; it moves here when that tool really uses it |
| The design system the tools are styled with | A whole tool, a server or an app; it gets its own folder at the top of the repository, next to `shared/` |
| Tests for the shared code | Plans, notes, experiments and test data of a single tool |

Before adding something, name the two tools that use it, and enter them in the table below. If there is only one, it does not go in.

## What is in it

| Folder | Contents | Used by |
|---|---|---|
| `Gpu/` | `GpuRows.cs`: the rows of a GPU reading, per-process values and engine percentages. | StykkerHub, StykkerSYS |
| `Windows/Pdh.cs` | A thin wrapper over `pdh.dll`: open, collect and read counters, and split instance names into PID and engine. | StykkerHub, StykkerSYS |
| `Windows/GpuCounters.cs` | `GpuUtilQuery` (utilisation per engine and per process), `GpuProcessMemoryQuery` (graphics memory per process) and `GpuPidMemoryQuery` (dedicated and shared graphics memory of one PID). | StykkerHub, StykkerSYS, StykkerLLM |
| `Windows/SystemCounters.cs` | `SystemCounters`: whole-machine processor load (and per core), RAM and commit, and the largest programs by working set. `SystemLoad` is the record. Read only. | StykkerLLM |
| `Windows/ProcessNames.cs` | PID to program name, with a cache that forgets after five minutes (PIDs are reused). | StykkerLLM |
| `Hardware/SystemMath.cs` | The arithmetic of processor load, per-core load and the top list of programs, without Windows. | StykkerLLM |
| `Disk/` | `DiskRows.cs`: the records of the drives (physical disks with type NVMe, SSD, HDD, USB or unknown; volumes; programs with disk traffic; a sample). `DiskMath.cs`: the conversion and the mapping of the raw counter values, without Windows. | StykkerLLM, StykkerSYS |
| `Windows/DiskCounters.cs` | Drives and disk traffic from Windows: volumes (`DriveInfo`), counters (PDH `PhysicalDisk`, `LogicalDisk`, `Process`), type and model per disk and the volume-to-disk mapping (`DeviceIoControl`). Read only, no administrator rights; a missing value stays `null`. | StykkerLLM, StykkerSYS |
| `Net/` | `NetRates.cs`: `NetSample` (received, sent, link speed in bytes per second) and `NetRateMeter` (rate from two counter readings, starts over when a counter goes back). `NetCounters.cs`: the byte counters of all connected adapters without loopback and tunnels, IPv4 and IPv6, with .NET only. | StykkerHub, StykkerLLM |
| `Windows/TrayIcon.cs` | Tray icon with a context menu, on a message-only window in its own thread. | StykkerHub, StykkerSYS |
| `Web/DesignSystemHost.cs` | Serves the design system under `/ds` from a folder: `--design-system`, the environment variable, or the default `shared/design-system`. | StykkerHub, StykkerSYS |
| `Web/LocalRequests.cs` | Guard for local actions: same-origin check (403), failed action (409), done (200). | StykkerSYS |
| `Web/ToolHost.cs` | One server per port (a named mutex `Local\<tool>-server-<port>`) and opening the browser. | StykkerHub, StykkerSYS |
| `Web/OneDecimalJson.cs` | JSON converter that rounds every number to one decimal place. | StykkerHub, StykkerSYS |
| `Sampling/ViewerLoop.cs` | Measures only while someone looks: the first read starts a one-second loop, and 15 seconds without a read stop it. | StykkerHub, StykkerSYS |
| `ActionResult.cs` | `ActionResult(bool Ok, string Message)`: the answer of an action. | StykkerSYS |
| `Config/HubModules.cs` | The hub's modules from `stykker.json`: own modules by port, outside services by `url`, and forwarded services with `port`, `target` and an optional `token` (plain text). A `start` is still read but no longer run. Without the file, the defaults. | StykkerHub |
| `Config/ServiceTargetRule.cs` | Where a forwarded service may point: `127.0.0.1`, `localhost`, an IPv4 address of this PC, or a name from `hostNames`; `http` or `https`, with a port. The rule is a function without network access; the addresses are read by `ReadThisPcAddresses`. | StykkerHub |
| `Config/HubConfigFile.cs` | `stykker.json` as it stands now: read again when its time or length changes, so a new address or token works without a restart. A file that cannot be read keeps the last good state. | StykkerHub |
| `Config/HubConfigWriter.cs` | Adds, replaces and removes forwarded services in `stykker.json`, keeping every other entry and field; written atomically; a file that is not JSON is not touched. Comments in the file are lost. The list shows the token only as "set". | StykkerHub |
| `Web/LocalControlExchange.cs` | Qwen's Local Control: parses the URL (address with port, secret in the fragment) and trades the secret for a device token with one request (`POST …/workspace/local-control/devices`, User-Agent "Stykker hub"). | StykkerHub |
| `Web/ServiceProxyRules.cs` | The rules for a forwarded service, without HTTP: who may open it (host name, origin, this PC, network switch, device, role `admin` for that module), the status and text of a refusal, the cookie filter, the origin rewrite, and `frame-ancestors`. | StykkerHub |
| `Web/PairingGate.cs` | The access check of a module: this PC gets in without a sign-in, the network only with the switch on and a paired device. The sign-in page `/pair` with the code, and the other way round (`/pair/request`, `/pair/poll`, never a token in the body). | StykkerHub, StykkerSYS |
| `Push/` | Web Push with .NET only: `VapidKeys` (P-256 key pair as base64url), `PushSubscription`, `PushMessage` (TTL, urgency, topic), `WebPushEncryption` (RFC 8291, `aes128gcm`, tested against the RFC's own test vector), `VapidAuthorization` (RFC 8292 JWT and `Authorization` header) and `WebPushSender`, which answers `Delivered`, `Gone` (drop the subscription), `RetryLater` or `Failed`. | Home (a separate repository); planned for StykkerHub |
| `Logging/FileLog.cs` | A plain log file: one file per day, a writer thread with a queue so logging never blocks, old files deleted after a set number of days. `AddStykkerFileLog(...)` sets folder, file prefix, retention and minimum levels. | Home (a separate repository) |
| `Web/LocalCertificateAuthority.cs` | HTTPS on the home network without outside help: a small local certificate authority in the user's certificate store issues the server certificate for this PC's addresses and renews it when an address is missing or it expires soon. Names are options; the decision to renew is a plain function. | Home (a separate repository) |

## Stykker.Pairing

A second library in `src/Stykker.Pairing`: pairing for all tools. One file, `%APPDATA%\Stykker\pairing.dat`, holds the access code, the paired devices with a role per tool, and the model hosts. A tool that starts later reads the same file and knows the devices that paired elsewhere; there they are viewers until someone gives them more.

Hub, SYS and StykkerLLM use it. StykkerLLM moved over last (`docs/plan-llm-modul.md`, step L2).

| File | Contents |
|---|---|
| `PairingStore.cs` | The file. Several processes read and write it: a named mutex per file, a fresh read before every write, atomic replace. Bound to the Windows user with DPAPI; plain JSON elsewhere. |
| `PairingService.cs` | The rules: a six-digit code that lasts ten minutes and one sign-in, pairing in both directions, devices, roles per tool, hosts. |
| `PairingCodes.cs` | Codes, tokens and their hash. The hash is the one StykkerLLM stored devices with, so they stay signed in. |
| `LegacyLlmImport.cs` | Takes over `access.dat` and `hosts.dat` from StykkerLLM's data folder, once. StykkerLLM then renames them to `*.bak`; the file records what it imported. |
| `QrCode.cs` | QR code without a package (byte mode, versions 1 to 10): `QrCode.Encode(text).ToSvg(...)` for the web, `ToAscii` for a terminal. Taken over from StykkerLLM (`llm/src/StykkerLlm.Core/Server/QrCode.cs` before 2026-10-14, then BUSL-1.1); the code is unchanged, the namespace is `Stykker.Pairing`, and the license here is Apache-2.0. Used by StykkerLLM. |

It has no ASP.NET reference and no package dependency.

## Build and test

```powershell
dotnet build Stykker.Shared.slnx -c Debug
dotnet test Stykker.Shared.slnx
```

The PDH and tray parts only work on Windows. `Stykker.Shared` targets `net10.0` and references ASP.NET Core (`FrameworkReference Microsoft.AspNetCore.App`), because `Web/` uses its types.

`tests/Stykker.Pairing.LockProbe` is a helper program, not a test project: the pairing tests start it several times at once to write the same file.

Last run on 2026-11-22: 366 of 366 tests passed in `Stykker.Shared.Tests` and 109 of 109 in `Stykker.Pairing.Tests`, the build shows no warnings.

## Using it from a tool

```xml
<ProjectReference Include="..\..\..\shared\src\Stykker.Shared\Stykker.Shared.csproj" />
```

The tool's own solution lists the project under a `/shared/` folder, so it builds with the tool.

License: Apache-2.0 (see [`LICENSE`](LICENSE)).
