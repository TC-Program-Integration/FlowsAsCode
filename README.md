# Flows as Code

An XrmToolBox plugin to edit the Power Automate cloud flows of your Dataverse solutions as JSON
files in your repo, and push them back without exporting and importing a solution. Version 1.10.3.

**Documentation**: [Flows as Code documentation](https://tc-program-integration.github.io/docs/tools/plugins/flows-as-code/)

## What it does
- **Load flows** of a solution (or of the whole organization) through your XrmToolBox connection.
- **Link to an existing file**: use a flow file you already have in the repo (a `flow.json`, for example). **Save to folder** also finds such files and offers to link them.
- **Save to folder**: clones the organization version; each flow becomes an indented `<flow name>.json` file. `flows.links.json`
  records which file is which flow, with paths relative to the folder, so the team can commit it.
- **Watches the files**: when you save one, its state changes to *Changed, not pushed*.
- **Checks before pushing**: valid JSON, a trigger, `runAfter` naming actions of the same block,
  and every connection declared in `connectionReferences`.
- **Push changes**: a flow that is on is turned off, updated, then turned back on. A flow that is
  off is updated and stays off. If turning it back on fails, the result says the flow is OFF.
- **Changed by someone else**: before pushing, each flow is read again; flows changed on the
  organization since you loaded them are unticked and can be compared.
- **Runs tab**: the recent runs of the flows listed (last 1 to 60 days, 7 by default), read from the
  Dataverse `flowrun` table: flow, status, start, duration, trigger type, error code and message.
  All runs or failed only, failed first, open a run in Power Automate, copy its error (`Ctrl+C` or right-click). Read-only, so it
  works on every environment. If cloud flow run history in Dataverse is off, or you lack read access on
  Flow Run, the tab says so.
- **Turn on / off in bulk**: select several flows and right-click, or tick them and use **More** > **Turn on ticked flows** / **Turn off ticked flows**
  in the header. Asked once with the list, then one flow after the other; a failure doesn't stop the
  others. Useful after a solution import turned flows off.
- **Error details**: error notices open a selectable details window with the environment, flow IDs, and **error codes** (Dataverse `0x...` codes and Power Automate codes such as `BadRequest`, `InvalidOpenApiFlow`, `InvalidRequestContent`); build and save errors open a window with **Copy** and **Save as...** buttons, and the **Runs** tab has right-click **Copy error** (`Ctrl+C`).
- **Development and test only**: you're asked once per environment whether it is dev or test;
  production is refused (and environments labelled PROD in XrmToolBox are refused without asking).
- **Workflow helpers**: the last solution reopens on connect, recent solutions, inline notice banners (`NoticeStrip`), **Watching (N)** details on the Review step, search (`Ctrl+F`), column sorting (`Flow`, `On / Off`, `Managed`), double-click to compare, `F5` (reloads flows, or refreshes runs on the **Runs** tab), `F1` help, build before push (with an allow-once `buildCommand` in the links file), an external compare tool, Open in your editor, Open in Power Automate, and Turn on / Turn off.

Only flows that live in Dataverse solutions are supported (workflow records with category 5, whose
`clientdata` column holds the definition). Flows outside solutions ("My flows") would need the
Power Automate management API and its own Azure app registration. New flows are created only inside
a solution, from the links file (see below): the tool doesn't create flows outside one.

## New flows
**More** > **Create new flows...** (or **Create new flows...** on Step 4 **Push**) creates, in the loaded solution, the flows of `flows.links.json` that aren't in the organization yet.

- Each flow is created **off**, from its file, with the id of the links file: the same id in every environment.
- Before creating, it checks the file is a valid flow definition, and that no flow with its id exists outside the solution.
- Environment variables and connection references the flow needs and the organization lacks are **created first**, in the same solution, from the file (see below). A flow with only those missing is ticked; its Ready column says what is created first.
- A link may carry a `description`, given to the new flow.
- Connection references are auto-bound when possible (from `.flows/connections.<env>.json`, `flows.links.json`, or existing bound references for the same connector), and unbound references can be configured in-tool via **More** > **Connection references in solution...**, Step 4 **Connection references...**, or right-click > **View connection references...** (or in Power Apps when creating new connections) before turning the flow on.

## Solutions of a flow
A cloud flow can belong to several unmanaged solutions. Belonging only says which solutions ship the flow: adding or removing never copies or deletes it.

- **Add to solution...** (right-click unmanaged flows): tick the solutions to add them to. The connection references and environment variables of the flow are added too, by default, when they exist in this environment.
- **Remove from this solution** (right-click, with a solution loaded): the confirmation lists the other solutions each flow stays in. A flow that is only in this solution is refused. Connection references and variables are never removed.
- **Create new flows...** has **Also add to other solutions...**: each created flow is also added to the solutions ticked.
- Moving a flow is adding it to the new solution, then removing it from the old one.

## What's new

### 1.11.0

- **CLI `create`**: creates, off, the flows of `flows.links.json` that the solution doesn't have yet, with their missing environment variables and connection references first (the `Create new flows...` window, headless).
- **`--flow`** on `create`, `turn-on` and `turn-off`: only the flows named (separated by semicolons), picked without a prompt.
- **Connection binding**: a new connection reference tries each connection other references of its connector use, skipping those the caller can't use (403), and is created unbound when none fits, instead of failing.

### 1.10.3
- **NuGet.org & Tool Library packaging**: embedded 80×80 plugin icon (`assets/icon.png`), added Tool Library `.nuspec` metadata (`owners`, `iconUrl`, `summary`, `releaseNotes`, `copyright`), and enabled automated NuGet.org Trusted Publishing.

### 1.10.2
- **Plugin metadata**: set plugin author to Mohammed Elhasnaoui.
- **CLI workflow (`xtb run flows-as-code`)**: added 7 CLI commands (`validate`, `list`, `diff`, `pull`, `push`, `turn-on`, `turn-off`), an interactive CLI session, `--json` output, and fail-closed safety guards (requires the `TC-Program-Integration/XrmToolBox` fork CLI host); CLI settings save failures now surface as warnings rather than failing silently; added SDK checks project `tools/checks/FlowChecks.csproj`.

### 1.10.1
- **Rounded buttons**: all guided UI and shared kit dialog buttons render with antialiased rounded corners and focus rings (`FlatButton` and `XrmTools.UI` v1.4.1).

### 1.10.0
- **Theme toggle and 5 themes**: added a header theme toggle and **More > Theme** submenu with 5 explicit themes (**Light**, **Dark**, **Midnight**, **Forest**, **Sand**) plus **Follow Windows**, and dark-mode styling across all dialogs and tabs.

### 1.9.0
- **Guided 4-step UI**: replaced the old toolbar and start page with the four-step guided workspace (**Load flows → Local files → Review & edit → Push**).

### 1.8.0
- **Connection references management**: inspect and bind connection references for a solution (**More** > **Connection references in solution...** or Step 4 **Connection references...**) or selected flows (right-click > **View connection references...**), reuse existing connections for the same connector, clear bindings, copy connection IDs, or open in Power Apps.
- **Pre-activation and pre-push diagnostics**: prevent turning flows on when any connection reference is unbound and report the exact unbound logical name.
- **Auto-binding on flow creation**: automatically bind newly created connection references from `.flows/connections.<env>.json`, `flows.links.json`, or existing bound references for the same connector.

### 1.7.0
- **Add to solution...** and **Remove from this solution** in the list's context menu: a flow can belong to several unmanaged solutions (see above).
- **Create new flows...** can also add the new flows to other unmanaged solutions.
- Membership is read from the solution components of Dataverse; managed solutions are shown as holding a flow, but never offered.

### 1.6.0
- **More** > **Create new flows...** creates the missing prerequisites of each flow itself, in the loaded solution, before the flow:
  - an environment variable takes the name, type, description and default value of the flow file (its current value stays empty);
  - a connection reference is created without a connection, since connections aren't stored in Dataverse: auto-bound when a known connection exists, or pick it in-tool / in Power Apps before turning the flow on.
- Items that already exist are not created again. The result window lists what was created first, then each flow.

### 1.5.0
- **More** > **Create new flows...** creates the flows of the links file that aren't in the organization yet, in the loaded solution, off (see above).

## Guided 4-step UI
- Header stepper (**Load flows → Local files → Review & edit → Push**), **Theme** toggle button (5 themes + Follow Windows), environment safety chip, **Help** (`F1`), and **More** (solution loading, create new flows, solution connection references, turn flows on/off, build folder, settings, theme), with **Back** / primary action in the footer, `BusyBar`, and non-modal notices (`NoticeStrip`).
- **Load flows** offers solution picking, all cloud flows, recent solutions, and the auto-reopen toggle.
- **Local files** manages the flows folder, **Build before push** (`Build command...`), **Save loaded flows** (`Save to folder`), and inline dev/test environment confirmation (**Build folder...** is under **More**).
- **Review & edit** shows clickable `StatTile` summary cards (*Changed locally*, *With errors*, *In sync*, *All flows*), search (`Ctrl+F`), **Watching (N)** details, **Save to folder**, **Refresh disk**, **Compare...**, **Reload**, and the **Flows** / **Runs** tabs.
- **Push** offers **Create new flows...** and **Connection references...**, summarizes pending changes and build hooks before opening `PushDialog`, and displays the post-push outcome with **View details...**.

## CLI workflow
Run `xtb run flows-as-code` using the `TC-Program-Integration/XrmToolBox` fork CLI host (omit the subcommand to run `validate` by default, or use the interactive CLI menu):
- `validate` (`--folder`/`-f`, default `.`): offline validation of `flows.links.json` or `*.json` flow definitions.
- `list` (aliases `scan`, `status`, `--folder`/`-f`, `--solution`/`-s`): list flows and sync state against local files.
- `diff` (alias `compare`, `--folder`/`-f`, `--solution`/`-s`): show line diffs between local files and Dataverse.
- `pull` (alias `save`, `--folder`/`-f`, `--solution`/`-s`, `--overwrite`): save Dataverse flows as formatted JSON and update `flows.links.json`.
- `push` (alias `apply`, `--folder`/`-f`, `--solution`/`-s`, `--build`, `--allow-repo-build`, `--env-type dev|prod`): validate, optionally build, confirm, and push modified flows to dev/test.
- `create` (alias `new`, `--folder`/`-f`, `--solution`/`-s`, `--env-type dev|prod`, `--flow "A;B"`): create, off, the linked flows the solution lacks (environment variables and connection references first).
- `turn-on` (alias `enable`, `--folder`/`-f`, `--solution`/`-s`, `--env-type dev|prod`, `--flow "A;B"`) and `turn-off` (alias `disable`, same options): bulk toggle cloud flows after checking connection references.

Supports `--json` output and `--non-interactive` fail-closed safety guards (blocks production or unclassified environments without `--env-type`, blocks untrusted repo `buildCommand` without `--allow-repo-build`, and refuses to overwrite modified files on `pull` without `--overwrite`). Exit codes: `0` success, `1` error, `2` invalid command or option, `4` not connected, `5` blocked/refused action, `130` cancelled.

## Install

- **XrmToolBox Tool Library / NuGet**: install `TCProgramIntegration.FlowsAsCode` once published to NuGet / the XrmToolBox Tool Library.
- **GitHub Releases**: download `FlowsAsCode-v*.zip` from [Releases](https://github.com/TC-Program-Integration/FlowsAsCode/releases), extract `FlowsAsCode.dll` into `%AppData%\MscrmTools\XrmToolBox\Plugins`, run `Unblock-File` on it if downloaded via browser, and restart XrmToolBox.
- **Compatibility**: the plugin GUI runs on **standard upstream XrmToolBox** as well as the `TC-Program-Integration/XrmToolBox` fork. Headless and interactive CLI commands (`xtb run flows-as-code`) require the `TC-Program-Integration/XrmToolBox` fork CLI host (`XrmToolBox.Cli.exe`).

## Build
Clone with the shared UI kit: `git clone --recurse-submodules https://github.com/TC-Program-Integration/FlowsAsCode.git` (or `git submodule update --init` after a plain clone).
The kit is `external/XrmTools.UI`, compiled into the plugin.

Building requires `XrmToolBox.Extensibility.dll` from the `TC-Program-Integration/XrmToolBox` fork (resolved from `external\XrmToolBox\...`, a sibling `XrmToolBox` repo next to `XrmTools` (`..\..\..\..\XrmToolBox\...` from `src\FlowsAsCode`), or `-p:XrmToolBoxExtensibilityDll=<path>`). Open `FlowsAsCode.sln` in Visual Studio 2022 (or run `dotnet build -c Release`) with the .NET Framework 4.8 developer pack (or .NET SDK). Debug builds automatically deploy `FlowsAsCode.dll` to `%AppData%\MscrmTools\XrmToolBox\Plugins` (override with `-p:DeployToXrmToolBox=false`); for Release, copy `src/FlowsAsCode/bin/Release/net48/FlowsAsCode.dll` there and restart XrmToolBox. The plugin GUI has no dependency besides what XrmToolBox ships (SDK, Newtonsoft.Json), so the one DLL is enough (CLI usage requires the fork CLI host).

## Code
| Part | File |
| --- | --- |
| Plugin entry point & CLI metadata | `src/FlowsAsCode/FlowsAsCodePlugin.cs` |
| Guided screen, 4-step workflow, list, watching, push flow | `src/FlowsAsCode/FlowsControl*.cs`, `src/FlowsAsCode/UI/Guided/` |
| Core model (`CloudFlow`, `FlowSolution`, `LocalState`) | `src/FlowsAsCode/AppCode/CloudFlow.cs` |
| Reading flows, solutions, turn off / update / turn on | `src/FlowsAsCode/AppCode/FlowService.cs` |
| Creating new flows in a solution, their prerequisites | `src/FlowsAsCode/AppCode/FlowCreator.cs`, `src/FlowsAsCode/Forms/CreateDialog.cs` |
| Connection references, binding and configuration | `src/FlowsAsCode/AppCode/ConnectionReferenceService.cs`, `src/FlowsAsCode/Forms/ConnectionReferencesDialog.cs` |
| Solutions a flow belongs to: add, remove, component types | `src/FlowsAsCode/AppCode/SolutionMembership.cs`, `src/FlowsAsCode/Forms/SolutionChoice.cs` |
| Reading runs from `flowrun`, Power Automate addresses | `src/FlowsAsCode/AppCode/FlowRunService.cs` |
| Runs tab | `src/FlowsAsCode/Forms/RunsPanel.cs` |
| Formatting, comparing and checking definitions | `src/FlowsAsCode/AppCode/FlowJson.cs` |
| Links file and auto-matching existing files | `src/FlowsAsCode/AppCode/FlowLinks.cs`, `src/FlowsAsCode/AppCode/FlowFileMatcher.cs`, `src/FlowsAsCode/AppCode/PathSafety.cs` |
| Error formatting (`0x...` & Power Automate codes) and Help topics | `src/FlowsAsCode/AppCode/ErrorReport.cs`, `src/FlowsAsCode/AppCode/HelpContent.cs` |
| CLI workflow (`validate`, `list`, `diff`, `pull`, `push`, `turn-on`, `turn-off`) | `src/FlowsAsCode/AppCode/FlowsAsCodeCliWorkflow.cs` |
| Build before push | `src/FlowsAsCode/AppCode/BuildRunner.cs` |
| File watcher | `src/FlowsAsCode/AppCode/LinkedFileWatcher.cs` |
| Settings (folders, environment answers, editor) | `src/FlowsAsCode/AppCode/Settings.cs` |
| Compare options and the compare tool (uses the kit's compare window) | `src/FlowsAsCode/AppCode/FlowCompare.cs` |
| Push window, solution picker, details log | `src/FlowsAsCode/Forms/` |
| Shared UI kit (`Theme`, `CompareForm`/`LineDiff`, `ConfirmListDialog`, `EnvironmentPrompt`, `HelpForm`, `InputDialog`, `ListViewHelpers`, `TextOutputDialog`) | `external/XrmTools.UI` (submodule) |
| Core & CLI checks project | `tools/checks/FlowChecks.csproj` |

## Tests
- **Core & CLI checks**: `dotnet run --project tools/checks/FlowChecks.csproj -c Release` runs 12 checks (6 core JSON/links checks + 6 CLI workflow checks against a fake Dataverse service; requires the fork `XrmToolBox.Extensibility.dll`).
- **Full UI & service checks**: `tools/mono-checks/FlowChecks.cs` runs 274 runtime checks (266 call sites) against a fake Dataverse service: JSON checks, links file safety, linking existing files, recent solutions, the build runner, paging and solution filter, the off / update / on sequence and its failure cases, the runs query and its mapping (filters, paging, missing table, no privilege, zero runs), the watcher, `NoticeStrip`, search, conflict detection, the push window, creating new flows (prerequisites, the create window), solution membership (which solutions hold a flow, add with its prerequisites, the last-solution refusal, the solution choice, the menu items), connection reference management, guided 4-step UI shell, and 5-theme switching. See `tools/mono-checks/README.md`.

Not tested yet against a real environment. The Runs tab relies on the `flowrun` columns documented by
Microsoft (`workflow`, `status`, `starttime`, `endtime`, `duration`, `errorcode`, `errormessage`,
`triggertype`); how the elastic table answers an `In` filter on `workflow` with paging is still to be
confirmed on a real environment.

## License

Licensed under the [MIT License](LICENSE).
