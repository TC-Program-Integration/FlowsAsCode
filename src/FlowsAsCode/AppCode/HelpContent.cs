using System.Collections.Generic;

namespace FlowsAsCode.AppCode
{
    /// <summary>One page of the help window</summary>
    public class HelpTopic
    {
        public HelpTopic(string title, string body)
        {
            Title = title;
            Body = body;
        }

        /// <summary>
        /// Lines of text: "## " starts a heading, "- " a bullet, "1. " a numbered step, "> " a tip;
        /// **text** is bold
        /// </summary>
        public string Body { get; }

        public string Title { get; }

        public override string ToString() => Title;
    }

    /// <summary>The help shown in the tool, written for teammates who start using it</summary>
    public static class HelpContent
    {
        public static readonly IReadOnlyList<HelpTopic> Topics = new List<HelpTopic>
        {
            new HelpTopic("Getting started", @"
Flows as Code lets you edit the cloud flows of your solutions as JSON files, in your own editor and in git, and push them back without exporting and importing a solution.

## The usual day
1. **Load flows** > **Flows of a solution...** and pick your solution.
2. **Choose folder...** once: pick the folder of your repo that holds the flows.
3. **Save to folder** writes each flow as a JSON file, plus **flows.links.json**, which says which file is which flow.
4. Edit and save the files. The tool sees the saved changes and marks those flows as changed (blue).
5. **Push changes** checks the files, shows what will happen, then updates the flows.

## Helpers
- The **last solution reopens** when you connect again; **Load flows** > **Recent solutions** lists the others. Turn it off in **Settings** > **Reopen last solution**.
- While nothing is loaded, the start page explains the steps and lists your recent solutions.
- **F5** reloads, **F1** opens this help, **Ctrl+F** searches the flows by name.
- The **Runs** tab shows the recent runs of the flows listed, failed ones in red.

> Commit the flows folder with flows.links.json: teammates who pick the same folder get the same links."),

            new HelpTopic("The list of flows", @"
Each row is a cloud flow of the organization.

- **On / Off**: whether the flow is turned on.

Click the **Flow**, **On / Off** or **Managed** heading to sort on it (on and managed flows first); click it again to reverse the order.
- **Managed**: managed flows are read-only here. Change them where they are developed, then import the solution.
- **State**: **Same as the organization**, **Changed, not pushed** (blue), **Changed, has errors** (red), or **Not saved to the folder** (gray).

Right-click a flow to compare it, open its file, save it to the folder, open it in Power Automate, or turn it on or off. Tick flows (or select several) to act on several at once; with nothing ticked, Save to folder acts on every flow listed."),

            new HelpTopic("Files and the links file", @"
**Save to folder** clones the organization version: each flow is saved as **<flow name>.json** in the folder, indented so that git diffs stay readable. The file holds exactly the flow definition stored by Power Automate (the clientdata column).

## Already have the flow files?
If your repo already holds a flow (a **flow.json** built by your scripts, for example), link it instead of writing a copy:
- Right-click the flow > **Link to an existing file...** and pick the file. It must be inside the flows folder. Nothing is written to it; if it differs from the organization, the flow shows as changed, ready to push.
- **Save to folder** also looks for files in the folder that hold the same flows (same trigger and same action names) and offers to link them instead of writing new copies.
- **Unlink** forgets the link and keeps the file.

## The links file
**flows.links.json** lists, for each flow, its id, its name and its file. Flow ids stay the same in every environment the solution is imported to, so the same folder works for dev and test.

- Renaming a file: change its path in flows.links.json too.
- Paths in flows.links.json can only point inside the folder; anything like ../ is ignored.
- Save to folder never overwrites a file with changes you haven't pushed without asking first, and leaves files that already hold the same definition untouched."),

            new HelpTopic("Watching files", @"
When you save a flow file, the tool reads it again and updates its state. The status bar shows how many files are watched.

- A notice bar at the top names the files read again, and how many have errors.
- Click **Watching N file(s)** in the status bar to see the folders watched and the last change seen. If a save isn't picked up, that tells you whether it reached the tool.
- Indentation and line endings don't count as changes: only the JSON content does.
- **Refresh from disk** reads every file again, after a git pull or a branch switch for example."),

            new HelpTopic("Build before push", @"
If your flow files come out of a build (for example **python flows/build-all.py**), the tool can run it before each push, so you never push stale files.

- **Settings** > **Build command...** and **Build folder...** (the root of your repo; the flows folder when empty).
- Or for the whole team: add **""buildCommand"": ""python flows/build-all.py""** to flows.links.json. It runs in the flows folder and wins over your setting. Because it comes from the repo, the tool shows it and asks before running it the first time, and again whenever it changes.

If the build fails, nothing is pushed and a window shows its output. A build is stopped after 10 minutes.

> The command runs on your computer with your rights, like typing it in a terminal."),

            new HelpTopic("Turning flows on and off", @"
Right-click a flow > **Turn on** or **Turn off**, for example after a push or a solution import left a flow off. Like pushes, this works only on development and test environments.

**Several at once**: select several flows (Ctrl or Shift + click) and right-click, or tick them and use **More** > **Turn on ticked flows** or **Turn off ticked flows** in the toolbar. You're asked once with the list; the flows are then turned on or off one after the other. A flow that fails doesn't stop the others.

**Errors**: failures are listed at the end with their **error codes**: the Dataverse code (0x...) and the Power Automate codes in the message, such as `InvalidOpenApiFlow`. **Copy** puts the whole text on the clipboard, with the environment and the flow ids. Every other error window has the same Copy button.

A flow whose connections aren't set (for example an unbound connection reference) can't be turned on from here: use **More** > **Connection references in solution...** or right-click > **View connection references...** to bind its connection references directly, or open the flow in Power Automate.

**Open in Power Automate** opens the flow's page, to check its runs or its connections. The **Runs** tab lists recent runs without leaving XrmToolBox. It needs the environment id, which XrmToolBox knows for most connections."),

            new HelpTopic("Runs", @"
The **Runs** tab shows the recent runs of the flows listed on the **Flows** tab, newest first. They are read from the run history Dataverse keeps for solution flows (the **Flow Run** table).

- **Show**: **All runs** or **Failed only**. **Failed first** puts failed runs at the top.
- **Last N days**: 7 by default, from 1 to 60. Dataverse keeps runs for 28 days unless your admin changed it.
- **Refresh** (or **F5** on this tab) reads the runs again, for example right after a push.
- Columns: flow, status (**Success**, **Failed** in red, **Cancelled** in gray), start, duration, trigger type, error code and error message. Hover a run to read the whole error message.
- Double-click a run, or right-click > **Open run in Power Automate**, to see its actions and their inputs and outputs.
- Right-click > **Copy error** (or **Ctrl+C**) copies the flow, run id, start, error code, error message and the run's address, ready to paste in a chat or a work item.

Reading runs changes nothing, so it works on every environment, production included. The newest 5,000 runs are shown at most.

## No runs, or the history can't be read
- **The run history can't be read**: cloud flow run history in Dataverse may be off for this environment (Power Platform admin center > the environment > **Settings** > **Product** > **Features** > **Cloud flow run history in Dataverse**), or your security role has no read access on the **Flow Run** table. Ask your admin.
- **No runs in the last N days**: the flows didn't run, the history is kept for fewer days, or it was turned off. Each flow owner also needs read access on Flow Run for their runs to be stored.

> The history in Dataverse can miss runs under heavy load. Power Automate's own run history is complete: open the flow there when in doubt."),

            new HelpTopic("Checks before pushing", @"
Before anything is pushed, each changed file is checked. Errors block the push of that flow:

- The file must be valid JSON, with **properties.definition**, a trigger, and actions that are objects with a type.
- Every **runAfter** must name an action of the same block. A renamed or deleted action is the usual cause.
- Every connection used by an action (**host.connectionName**) must be declared in **properties.connectionReferences**.

Warnings, like more than one trigger, are shown but don't block.

> The checks catch common mistakes, not everything: Power Automate may still refuse a definition, or fail when turning the flow back on. The push result tells you."),

            new HelpTopic("Pushing changes", @"
**Push changes** reads the files again, checks them, and reads each changed flow from the organization to see whether someone else changed it.

The push window then lists each flow with what will happen:
- A flow that is **on** is **turned off, updated, then turned back on**. Dataverse doesn't accept a new definition for a flow that is on.
- A flow that is **off** is updated and stays off.
- Flows with errors, and managed flows, can't be ticked.
- Flows changed by someone else are unticked; **Compare...** shows their changes. Tick one to overwrite them, after confirming.

If an update is refused, a flow that was on is turned back on with its previous definition. If a flow can't be turned back on, the result says so in red: **the flow is off** until you fix it and turn it on (for example in Power Automate).

> Runs already started finish with the previous definition.

## Creating new flows
**More** > **Create new flows...** creates, in the loaded solution, the flows of **flows.links.json** that aren't in the organization yet. Each flow is created **off**, from its file, with the id of the links file, so it keeps the same id in every environment.

Before a flow is created, the tool checks that:
- its file exists and is a valid flow definition;
- no flow with its id exists outside the solution. Add that flow to the solution instead.

## Prerequisites are created first
A flow that uses **environment variables** or **connection references** the organization doesn't have yet is still ticked, and its **Ready** column says what is created first. The tool creates them in the same solution, before the flow:
- an **environment variable** gets the name, type and description of the file, and the default value of the file. Its current value stays empty: set it in Power Apps, in the solution.
- a **connection reference** is automatically bound when a matching connection is configured in `.flows/connections.<env>.json`, `flows.links.json`, or already exists on another reference for the same connector; otherwise it is created unbound and can be configured via **More** > **Connection references in solution...** or right-click > **View connection references...**.

Items that already exist are not created again. The window lists what was created, then what happened to each flow.

A link may carry a **description**: it is given to the new flow. Flows that can't be created are gray and can't be ticked; the **Ready** column says why.

> Turn a new flow on once its connection references have connections: pick them in Power Apps > the solution > the connection reference."),

            new HelpTopic("Solutions of a flow", @"
A cloud flow can belong to **several unmanaged solutions**. Belonging only says which solutions ship the flow: adding or removing never copies or deletes the flow.

## Add to solution
Right-click one or more unmanaged flows > **Add to solution...**, then tick the solutions to add them to. The loaded solution isn't offered: the flow is already in it. The flow stays where it is and also belongs to the solutions ticked.
- **Also add its connection references and environment variables** is ticked by default: the ones the flow uses that exist in this environment are added to the same solutions too. A name that doesn't exist here is reported and not added.

## Remove from this solution
With a solution loaded, right-click unmanaged flows > **Remove from this solution**. The confirmation lists, for each flow, the other solutions it stays in.
- A flow that is **only** in this solution is refused: removing it would leave it outside every solution, where this tool can't see it.
- Connection references and environment variables are **never removed**: other flows may use them.

## Moving a flow
Add it to the new solution first, then remove it from the old one. The flow is in the new solution before it leaves the old one.

## Creating new flows
**Create new flows...** has a button **Also add to other solutions...**: each flow created in the loaded solution is also added to the solutions ticked.

> Managed solutions and the system solutions Default, Active and Basic are never offered. Hidden solutions don't count as places a flow stays."),

            new HelpTopic("Development and test only", @"
The team pushes flows directly only to development and test environments. Production gets its changes through solutions.

- The first time you push to an environment, the tool asks whether it is a development or test environment. The answer is remembered.
- Environments labelled PROD in XrmToolBox are refused without asking.
- To change an answer, use **Settings** > **Forget environment answers**."),

            new HelpTopic("Comparing", @"
Right-click a flow > **Compare with organization**, or double-click it, to see the differences between the organization and your file. Removed lines start with - (red), added lines with + (green).

Both sides are indented the same way before comparing, so only real changes show.

To use your own tool (WinMerge, Beyond Compare, VS Code...), set **Settings** > **Compare tool...**, then use **Open in compare tool** in the compare window. For VS Code, pick Code.exe and the argument **--diff**."),

            new HelpTopic("Open in your editor", @"
Right-click a flow > **Open in your editor**. The command is **code** (VS Code) by default; change it in **Settings** > **Editor command**. If the command can't be started, the file opens in Notepad."),

            new HelpTopic("Security", @"
- **Sign-in**: the tool uses your XrmToolBox connection. It can only do what your Dataverse security role allows, and never sees passwords or tokens.
- **Network**: it talks only to the environment you are connected to, through the official SDK.
- **Writes**: nothing changes on the organization without Push changes (only for the flows you tick), Create new flows (only flows of flows.links.json that aren't there yet, created off, with the environment variables and connection references they need) or Turn on / Turn off. The Runs tab only reads.
- **Commands**: the build command, the editor command and the compare tool run on your computer with your rights. A build command from the repo runs only after you allow it.
- **Production**: direct pushes go only to development and test environments.
- **Files**: paths from flows.links.json can't leave the flows folder.
- Settings stay on your computer: folders, environment addresses and the editor command."),
        };
    }
}
