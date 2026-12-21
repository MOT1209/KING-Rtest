# KING RECORDER — Build & Validation Guide

**Last updated:** 2026-12-20. The current `arena/698e43cf-king-rtest` working tree is not yet built or tested; see §3.

---

## 1. Required environment (authoritative)

| Requirement | Value |
|---|---|
| OS | Windows 11 build 22621+ (22H2 or newer), x64 |
| .NET SDK | `10.0.100` exactly as pinned by `global.json` (`rollForward: latestMinor`); the CI step installs the SDK **from `global.json`** |
| IDE (optional) | Visual Studio 2022 17.10+ with *.NET Desktop Development* and the Windows App SDK C# templates |
| Windows SDK | Provided per-project by `Microsoft.Windows.SDK.BuildTools` 10.0.26100.1742 |
| Architecture | `x64` only; the solution declares `Debug|x64` and `Release|x64` |

No other SDK, runtime, workload or global tool is required for a command-line build.

---

## 2. Commands

Run from the repository root in PowerShell (or any shell where `dotnet` resolves):

```powershell
dotnet --info
dotnet --list-sdks

dotnet restore KINGRecorder.sln

dotnet build KINGRecorder.sln -c Debug -p:Platform=x64

dotnet test KINGRecorder.sln -c Debug --no-build -p:Platform=x64 --logger trx

dotnet build KINGRecorder.sln -c Release -p:Platform=x64
```

Notes:

- `--no-build` on `dotnet test` reuses the Debug x64 output produced by the previous step; drop it for a
  one-shot local run.
- `-p:Platform=x64` is required. Passing no platform lets MSBuild default to `AnyCPU`, which is not a declared
  solution configuration.
- Each test project writes its own TRX under `tests/<project>/TestResults/` (git-ignored). Do not force one
  shared file name: `--logger "trx;LogFileName=..."` makes the five projects overwrite each other's results.
- `TreatWarningsAsErrors=true` is inherited from `Directory.Build.props`; warnings fail the build by design.

---

## 3. Validation status

### 3.1 Most recent remote baseline — successful, but predates this branch's changes

| Property | Value |
|---|---|
| Workflow | `Windows Build & Test` (`.github/workflows/windows-build.yml`) |
| Run | [46636778178](https://github.com/MOT1209/KING-Rtest/actions/runs/46636778178) — conclusion `success` |
| Branch / commit | `main` @ `dbef522a0dd24427fc55678f6641f77b9f2d375c` |
| Created | 2026-12-01 |
| Scope | Parent commit for the current branch; **does not validate local code, tests, or workflow edits in this working tree** |

The successful run provides a remote baseline only. The latest source changes require a new Windows CI run before they can
be considered validated. The earlier detailed test-count report is retained as historical evidence, not as a result for
this branch.

Historical detailed result: run [42677180920](https://github.com/MOT1209/KING-Rtest/actions/runs/42677180920) on
`phase-0.2.1-lifecycle-hardening` @ `9542c1b9a091` passed 138 tests; run
[42662083139](https://github.com/MOT1209/KING-Rtest/actions/runs/42662083139) @ `0c40e28bc242` passed 116 tests.
Those reports predate the current code and are not substitutes for a new run.

### 3.2 Current agent workspace — no .NET SDK

The current Linux sandbox has no `dotnet` executable on `PATH` (`dotnet --info` cannot run). No restore, build, or test
has been executed against the uncommitted changes in this branch. The app and target frameworks are Windows-specific,
so the required validation is the Windows GitHub Actions workflow plus manual device checks.

### 3.3 Defects the first CI runs found (all fixed)

These are historical defects from the earlier phase and were found by executing Windows CI; this list is not a status
claim about the current branch.

| Failure | Root cause | Fix |
|---|---|---|
| `NU1510` at restore | `System.Text.Json` referenced explicitly although .NET 10 ships it | Removed the `PackageReference`; the `using` still resolves against the in-box assembly |
| `CS1061`: `MMDevice` has no `Selected` | The audio project never compiled | Microphones are flagged against `GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications)` |
| `CS0169`/`CS0414`/`CS0649` | Unused capture item, size and frame counters; a null event assignment | Dead state removed; contract events keep a documented `CS0067` pragma |
| Duplicate `Program` / `Main` | WinUI generated an entry point beside `Program.cs` | `<DefineConstants>...;DISABLE_XAML_GENERATED_MAIN</DefineConstants>` |
| `TypeLoadException` on `DEVMODE` | `dmFormName` was a `string` at explicit offset 102 | The unread field is no longer projected; every other offset and the 220-byte size are unchanged |
| No run started for a newly pushed branch | `on.push.branches` listed one literal phase branch | Trigger widened to `phase-*` so any phase branch is validated |
| `CS0718: 'Program': static types cannot be used as type arguments` | `ILogger<Program>` where `Program` is a `static class` | Log through `ILoggerFactory.CreateLogger("KINGRecorder.App.Program")` |

---

## 4. GitHub Actions workflow

The single workflow is **`.github/workflows/windows-build.yml`** (the previous file
`.github/workflows/woindos-build-yml` was not YAML and has been removed).

| Property | Value |
|---|---|
| Name | `Windows Build & Test` |
| Runner | `windows-latest` |
| Triggers | Push to `main`, `phase-*`, `repair/**`, `ccr-*`, `arena/**`, and `v*` tags; pull requests to `main`; manual dispatch |
| Permissions | Default `contents: read`; only the tag-gated release job receives `contents: write` |
| Concurrency | one run per ref, `cancel-in-progress: true` |
| Timeout | 60 minutes for build/package; 15 minutes for release |
| SDK install | `actions/setup-dotnet@v4` with `global-json-file: global.json` |
| Artifacts | TRX reports; self-contained installer and portable ZIP on package runs |
| Retention | 14 days for test reports; 30 days for package artifacts |

Pipeline jobs: Windows restore → Debug x64 build → automated tests → Release x64 build; package job runs after successful
build/tests; a separate release job runs only for valid `v<SemVer>` tag pushes. Checkout credentials are not persisted.

The workflow is not configured with `continue-on-error` or `|| true`: any restore, build, test, or package failure fails
its job. Only the release job can write repository contents.

**Workflow status for this working tree: NOT YET VERIFIED.** The latest known successful remote run is
[46636778178](https://github.com/MOT1209/KING-Rtest/actions/runs/46636778178) on parent commit
`dbef522a0dd24427fc55678f6641f77b9f2d375c`. The local changes and updated workflow have not run in Windows CI. Pushes
to `arena/**` now trigger the validation workflow; pull requests to `main` also run it.

---

## 5. Keeping the run verified

1. Every push to `main`, `phase-*`, `repair/**`, `ccr-*`, or `arena/**`, and every pull request to `main`, runs the
   validation job. Version tags also run build/package; only valid SemVer tags reach the release job. A red run is a
   real failure: fix the cause, never add `continue-on-error`, `|| true`, or a suppression that hides it.
2. Download the TRX artifact after each run and confirm all five test-project reports are present; a missing file means
   one project did not execute.
3. Record the run URL and commit SHA here whenever the baseline changes. Keep historical reports dated and do not imply
   that a successful parent-commit run validates later source or workflow changes.
4. GitHub requires workflow-update permission when pushing changes under `.github/workflows/`.

---

## 6. Inspecting a failed run

| Symptom | Likely cause | What to check |
|---|---|---|
| `dotnet: command not found` / SDK mismatch | `global.json` version unavailable on the runner | Stage A logs (`dotnet --list-sdks`) |
| `NETSDK1005` / assets file errors | restore ran for a different platform | Stage B log; `-p:Platform=x64` present on build steps |
| `MSB4126` invalid solution configuration | `Platform` not passed | Stage C command line |
| XAML compiler / WinUI errors | WindowsAppSDK tooling missing for the target framework | Stage C log; `Microsoft.WindowsAppSDK` version in `Directory.Packages.props` |
| `NU1510` at restore | a package is already part of the .NET 10 shared framework | Stage B log; remove the explicit `PackageReference` instead of disabling the warning |
| No workflow run at all after a push | the branch does not match `on.push.branches` | workflow trigger list; `gh run list -b <branch>` returns nothing |
| `CS0718` "static types cannot be used as type arguments" | `ILogger<T>` where `T` is a `static class` | Stage C log; use `ILoggerFactory.CreateLogger("name")` for non-instantiable types |
| Duplicate `Program`/`Main` | WinUI generated an entry point beside a hand-written one | Stage C log; define `DISABLE_XAML_GENERATED_MAIN` |
| `TypeLoadException` at test time | a reference-type field on an unaligned explicit struct offset | Stage D log; project only the fields that are read |
| Tests build but none discovered | test project not marked `IsTestProject`, or runner package missing | Stage D log; `xunit.runner.visualstudio` in each test project |
| Only one TRX in artifacts | all projects wrote the same file name | Stage D log; use `--logger trx` so each project writes its own file |

Artifacts are retained for 14 days. Re-run a failed job with **Re-run failed jobs** after fixing the cause; do not
weaken assertions or add suppressions to obtain a green run.
