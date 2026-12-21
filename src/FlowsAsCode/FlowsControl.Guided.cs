using FlowsAsCode.AppCode;
using FlowsAsCode.Forms;
using FlowsAsCode.UI.Guided;
using McTools.Xrm.Connection;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using XrmTools.UI;

namespace FlowsAsCode
{
    public partial class FlowsControl
    {
        private const int StepLoad = 0;
        private const int StepFolder = 1;
        private const int StepReview = 2;
        private const int StepPush = 3;

        private readonly ToolTip tips = new ToolTip { AutoPopDelay = 12000, InitialDelay = 450 };

        private HeaderBar header;
        private StepperBar stepper;
        private FooterBar footer;
        private BusyBar busyBar;
        private NoticeStrip notice;
        private Panel pagesHost;
        private Control[] pages;
        private ContextMenuStrip moreMenu;
        private int step;
        private bool busy;
        private string statusText = "Load the flows of a solution to start.";
        private FlowBucket flowFilter = FlowBucket.All;
        private bool pushDone;
        private List<PushResult> lastPushResults = new List<PushResult>();

        // Step 0 controls
        private PageHost pageLoad;
        private VStack recentCard;
        private WrapLabel lblLoadSummary;
        private CheckBox chkReopenLast;

        // Step 1 controls
        private PageHost pageFolder;
        private ActionRow rowFolderPath;
        private ActionRow rowBuildCmd;
        private ActionRow rowSaveToFolder;
        private Callout folderEnvCallout;
        private VStack folderEnvQuestionCard;
        private WrapLabel lblFolderEnvQuestion;

        // Step 2 controls
        private Centered pageReview;
        private WrapLabel reviewHeadline;
        private string reviewSummary = string.Empty;
        private WrapLabel reviewSubline;
        private StatTile tileChanged;
        private StatTile tileInvalid;
        private StatTile tileSame;
        private StatTile tileAll;
        private Callout reviewCallout;
        private ToolStrip searchStrip;
        private FlatButton btnReviewSave;
        private FlatButton btnReviewRefresh;
        private FlatButton btnReviewCompare;
        private FlatButton btnReviewWatch;
        private FlatButton btnReviewReload;

        // Step 3 controls
        private PageHost pagePush;
        private VStack pushPreCard;
        private WrapLabel lblPushSummary;
        private Callout pushConflictCallout;
        private VStack pushDoneCard;
        private WrapLabel lblPushDoneHeadline;
        private Callout pushDoneCallout;
        private ActionRow pushDoneDetailsRow;

        private enum FlowBucket
        {
            All,
            Changed,
            Invalid,
            Same
        }

        private void InitGuidedUi()
        {
            BackColor = Look.Page;
            ForeColor = Look.Ink;
            Font = Look.Body;
            MinimumSize = new Size(Look.Px(760), Look.Px(480));

            BuildShell();
            BuildLoadPage();
            BuildFolderPage();
            BuildReviewPage();
            BuildPushPage();
            BuildMoreMenu();
            Native.WatchTheme(this, RefreshAfterThemeChange);
            RefreshAfterThemeChange();
        }

        private void RefreshAfterThemeChange()
        {
            Native.StyleMenu(moreMenu);
            Native.StyleMenu(contextMenu);
            Native.StyleMenu(searchStrip);
            if (tabFlows != null)
            {
                tabFlows.BackColor = Look.Surface;
                tabFlows.ForeColor = Look.Ink;
            }

            if (tabRuns != null)
            {
                tabRuns.BackColor = Look.Surface;
                tabRuns.ForeColor = Look.Ink;
            }

            if (tabs != null)
            {
                Theme.StyleTabs(tabs);
            }

            if (chkReopenLast != null)
            {
                chkReopenLast.BackColor = Look.Surface;
                chkReopenLast.ForeColor = Look.Ink;
            }

            runsPanel?.RefreshTheme();
            RecolorList();
            lv?.Invalidate();
            if (pages != null && step >= 0 && step < pages.Length && pages[step] is PageHost currentHost)
            {
                currentHost.Fit();
            }

            Invalidate(true);
        }

        private void BuildShell()
        {
            header = new HeaderBar();
            stepper = new StepperBar("Load flows", "Local files", "Review & edit", "Push") { Name = "stepper" };
            stepper.StepClicked += idx =>
            {
                if (!busy && idx <= MaxReachableStep())
                {
                    GoTo(idx);
                }
            };
            header.Host(stepper);
            header.Help.Click += (s, e) => ShowHelp();
            header.More.Click += (s, e) => moreMenu.Show(header.More, new Point(0, header.More.Height));
            tips.SetToolTip(header.ThemeButton, "Switch visual theme (Light, Dark, Midnight, Forest, Sand)");
            tips.SetToolTip(header.Help, "Open Flows as Code Help (F1)");
            tips.SetToolTip(header.More, "Load options, create flows, connection references, turn flows on/off, and settings");

            notice = new NoticeStrip();
            notice.VisibleChanged += (s, e) => ArrangeDocking();

            busyBar = new BusyBar();
            busyBar.Stop.Visible = false;

            footer = new FooterBar();
            footer.Back.Click += (s, e) =>
            {
                if (!busy && step > StepLoad)
                {
                    GoTo(step - 1);
                }
            };
            footer.Primary.Click += (s, e) => OnPrimary();

            pagesHost = new Panel { Name = "pagesHost", Dock = DockStyle.Fill, BackColor = Look.Page };
            pages = new Control[4];

            Controls.Add(pagesHost);
            Controls.Add(busyBar);
            Controls.Add(notice);
            Controls.Add(footer);
            Controls.Add(header);
        }

        private void BuildMoreMenu()
        {
            moreMenu = new ContextMenuStrip { ShowItemToolTips = true };

            var miChooseSolution = new ToolStripMenuItem("Flows of a solution...", null, (s, e) => ExecuteMethod(ChooseSolution))
            {
                ToolTipText = "Pick a solution and load its cloud flows"
            };
            var miLoadAll = new ToolStripMenuItem("All cloud flows of the organization", null, (s, e) => ExecuteMethod(() => LoadFlows(null)))
            {
                ToolTipText = "Load every cloud flow of the organization"
            };
            miRecent = new ToolStripMenuItem("Recent solutions")
            {
                ToolTipText = "Solutions loaded recently in this environment"
            };
            var miReload = new ToolStripMenuItem("Reload flows (F5)", null, (s, e) => ExecuteMethod(Reload))
            {
                ToolTipText = "Read the flows of the loaded solution again from Dataverse (F5)"
            };

            var miTurnOnTicked = new ToolStripMenuItem("Turn on ticked flows", null, (s, e) => ExecuteMethod(() => SetFlowsState(GetTicked(), true)))
            {
                ToolTipText = "Turn on the ticked flows in the list"
            };
            var miTurnOffTicked = new ToolStripMenuItem("Turn off ticked flows", null, (s, e) => ExecuteMethod(() => SetFlowsState(GetTicked(), false)))
            {
                ToolTipText = "Turn off the ticked flows in the list"
            };

            miReopen = new ToolStripMenuItem("Reopen last solution")
            {
                CheckOnClick = true,
                Checked = settings.ReopenLastSolution,
                ToolTipText = "Load the flows of the last solution when connecting"
            };
            miReopen.CheckedChanged += (s, e) =>
            {
                settings.ReopenLastSolution = miReopen.Checked;
                settings.Save();
                RefreshLoadPage();
            };

            var miBuildCmd = new ToolStripMenuItem("Build command...", null, (s, e) => ChangeBuildCommand())
            {
                ToolTipText = "Command run before each push (for example python build-all.py)"
            };
            var miBuildDir = new ToolStripMenuItem("Build folder...", null, (s, e) => ChangeBuildFolder())
            {
                ToolTipText = "Folder the build command runs in"
            };
            var miEditorCmd = new ToolStripMenuItem("Editor command...", null, (s, e) => ChangeEditorCommand())
            {
                ToolTipText = "Command used to open flow files in your editor"
            };
            var miCompareTool = new ToolStripMenuItem("Compare tool...", null, (s, e) => ChangeCompareTool())
            {
                ToolTipText = "External program for comparing flow JSON files"
            };
            var miForgetEnv = new ToolStripMenuItem("Forget environment answers...", null, (s, e) => ForgetEnvironmentAnswers())
            {
                ToolTipText = "Ask again whether remembered environments are development/test or production"
            };

            moreMenu.Opening += (s, e) =>
            {
                FillRecentMenu();
                miReload.Enabled = !busy && (loadedSolution != null || loadedAll) && Service != null;
                miTurnOnTicked.Enabled = !busy && flows.Count > 0 && Service != null;
                miTurnOffTicked.Enabled = !busy && flows.Count > 0 && Service != null;
            };

            moreMenu.Items.AddRange(new ToolStripItem[]
            {
                miChooseSolution, miLoadAll, miRecent, miReload,
                new ToolStripSeparator(),
                miCreate, miSolutionConnectionReferences,
                new ToolStripSeparator(),
                miTurnOnTicked, miTurnOffTicked,
                new ToolStripSeparator(),
                miReopen, miBuildCmd, miBuildDir, miEditorCmd, miCompareTool,
                new ToolStripSeparator(),
                miForgetEnv,
                new ToolStripSeparator(),
                ThemeToggleButton.CreateThemeSubmenu()
            });
            Native.StyleMenu(moreMenu);
        }

        private void BuildLoadPage()
        {
            pageLoad = new PageHost();
            var col = pageLoad.Column;
            col.Controls.Add(Ui.Title("Flows as Code"));
            col.Controls.Add(Ui.Muted("Edit cloud flows of your Dataverse solutions as JSON files in your repo, watch edits on disk, and push changes back."));

            var loadCard = new VStack
            {
                Card = true,
                Gap = Look.Px(4),
                Inset = new Padding(Look.Px(18)),
                BackColor = Look.Surface
            };
            loadCard.Controls.Add(new ActionRow("Flows of a solution", "Pick a solution and load its cloud flows.", "Choose solution...", () => ExecuteMethod(ChooseSolution)));
            loadCard.Controls.Add(new ActionRow("All cloud flows", "Load every solution cloud flow across the environment.", "Load all flows", () => ExecuteMethod(() => LoadFlows(null)))
            {
                Divider = false
            });
            lblLoadSummary = Ui.Muted(string.Empty);
            loadCard.Controls.Add(lblLoadSummary);
            chkReopenLast = new CheckBox
            {
                AutoSize = true,
                Text = "Reopen last solution automatically when connecting",
                Checked = settings.ReopenLastSolution,
                Font = Look.Body,
                ForeColor = Look.Ink,
                BackColor = Look.Surface
            };
            chkReopenLast.CheckedChanged += (s, e) =>
            {
                settings.ReopenLastSolution = chkReopenLast.Checked;
                if (miReopen != null) miReopen.Checked = chkReopenLast.Checked;
                settings.Save();
            };
            loadCard.Controls.Add(chkReopenLast);
            col.Controls.Add(loadCard);

            recentCard = new VStack
            {
                Card = true,
                Gap = Look.Px(6),
                Inset = new Padding(Look.Px(18)),
                BackColor = Look.Surface,
                Visible = false
            };
            col.Controls.Add(recentCard);

            RegisterPage(StepLoad, pageLoad);
        }

        private void BuildFolderPage()
        {
            pageFolder = new PageHost();
            var col = pageFolder.Column;
            col.Controls.Add(Ui.Title("Repo folder and environment check"));
            col.Controls.Add(Ui.Muted("Pick the folder of your repository holding flow JSON files and flows.links.json, and confirm where pushes go."));

            var folderCard = new VStack
            {
                Card = true,
                Gap = Look.Px(6),
                Inset = new Padding(Look.Px(18)),
                BackColor = Look.Surface
            };
            rowFolderPath = new ActionRow("Flows folder", "No folder picked yet.", "Choose folder...", ChooseFolder);
            rowBuildCmd = new ActionRow("Build before push", "No build command configured.", "Build command...", ChangeBuildCommand);
            rowSaveToFolder = new ActionRow("Save loaded flows", "Write loaded flows as JSON files and update flows.links.json.", "Save to folder", () => SaveToFolder(GetTickedOrAll()))
            {
                Divider = false
            };
            folderCard.Controls.Add(rowFolderPath);
            folderCard.Controls.Add(rowBuildCmd);
            folderCard.Controls.Add(rowSaveToFolder);
            col.Controls.Add(folderCard);

            folderEnvCallout = new Callout();
            col.Controls.Add(folderEnvCallout);

            folderEnvQuestionCard = new VStack
            {
                Card = true,
                Gap = Look.Px(10),
                Inset = new Padding(Look.Px(18)),
                BackColor = Look.Surface,
                Visible = false
            };
            folderEnvQuestionCard.Controls.Add(Ui.Heading("Confirm environment type"));
            lblFolderEnvQuestion = Ui.Text(string.Empty);
            folderEnvQuestionCard.Controls.Add(lblFolderEnvQuestion);
            var btnDevTest = Ui.Secondary("Development or test", () => RecordEnvironmentAnswer(true));
            var btnProd = Ui.Secondary("Production (block writes)", () => RecordEnvironmentAnswer(false));
            folderEnvQuestionCard.Controls.Add(Ui.Buttons(btnDevTest, btnProd));
            col.Controls.Add(folderEnvQuestionCard);

            RegisterPage(StepFolder, pageFolder);
        }

        private void BuildReviewPage()
        {
            var reviewBody = new Panel { BackColor = Look.Page };

            var reviewTop = new VStack
            {
                Dock = DockStyle.Top,
                Gap = Look.Px(10),
                Inset = new Padding(0, 0, 0, Look.Px(10)),
                BackColor = Look.Page
            };

            reviewHeadline = Ui.Title(string.Empty);
            reviewSubline = Ui.Muted(string.Empty);
            reviewTop.Controls.Add(reviewHeadline);
            reviewTop.Controls.Add(reviewSubline);

            tileChanged = new StatTile();
            tileInvalid = new StatTile();
            tileSame = new StatTile();
            tileAll = new StatTile();
            tileChanged.Click += (s, e) => ToggleFlowBucket(FlowBucket.Changed);
            tileInvalid.Click += (s, e) => ToggleFlowBucket(FlowBucket.Invalid);
            tileSame.Click += (s, e) => ToggleFlowBucket(FlowBucket.Same);
            tileAll.Click += (s, e) => ToggleFlowBucket(FlowBucket.All);
            tips.SetToolTip(tileChanged, "Filter to flows changed locally and ready to push");
            tips.SetToolTip(tileInvalid, "Filter to flows with JSON/schema errors");
            tips.SetToolTip(tileSame, "Filter to flows in sync with the organization");
            tips.SetToolTip(tileAll, "Show all loaded flows");

            var tiles = new TileRow();
            tiles.Controls.AddRange(new Control[] { tileChanged, tileInvalid, tileSame, tileAll });
            reviewTop.Controls.Add(tiles);

            reviewCallout = new Callout { Visible = false };
            reviewTop.Controls.Add(reviewCallout);

            var reviewBar = new Panel { Dock = DockStyle.Top, Height = Look.Px(46), BackColor = Look.Page };
            searchStrip = new ToolStrip
            {
                Name = "searchStrip",
                Dock = DockStyle.None,
                GripStyle = ToolStripGripStyle.Hidden,
                BackColor = Look.Page,
                AutoSize = true
            };
            searchStrip.Items.Add(new ToolStripLabel("Search:") { ToolTipText = "Search flows by name (Ctrl+F)" });
            searchStrip.Items.Add(txtSearch);

            btnReviewSave = Ui.Quiet("Save to folder", () => SaveToFolder(GetTickedOrAll()));
            btnReviewRefresh = Ui.Quiet("Refresh disk", RefreshFromDisk);
            btnReviewCompare = Ui.Secondary("Compare...", () => CompareFlow(SelectedFlow));
            btnReviewWatch = Ui.Quiet("Watching...", ShowWatchDetails);
            btnReviewReload = Ui.Secondary("Reload", () => ExecuteMethod(Reload));
            tips.SetToolTip(btnReviewSave, "Write ticked flows (or all flows) as JSON files");
            tips.SetToolTip(btnReviewRefresh, "Read all linked flow files from disk again");
            tips.SetToolTip(btnReviewCompare, "Compare the selected flow with its organization version");
            tips.SetToolTip(btnReviewWatch, "Inspect watched files and latest file-change events");
            tips.SetToolTip(btnReviewReload, "Read flows from Dataverse again (F5)");

            reviewBar.Controls.AddRange(new Control[] { searchStrip, btnReviewWatch, btnReviewSave, btnReviewRefresh, btnReviewCompare, btnReviewReload });
            reviewBar.Layout += (s, e) =>
            {
                var midY = reviewBar.Height / 2;
                searchStrip.Location = new Point(0, midY - searchStrip.Height / 2);
                btnReviewReload.Location = new Point(reviewBar.Width - btnReviewReload.Width, midY - btnReviewReload.Height / 2);
                btnReviewCompare.Location = new Point(btnReviewReload.Left - Look.Px(6) - btnReviewCompare.Width, midY - btnReviewCompare.Height / 2);
                btnReviewRefresh.Location = new Point(btnReviewCompare.Left - Look.Px(4) - btnReviewRefresh.Width, midY - btnReviewRefresh.Height / 2);
                btnReviewSave.Location = new Point(btnReviewRefresh.Left - Look.Px(4) - btnReviewSave.Width, midY - btnReviewSave.Height / 2);
                btnReviewWatch.Location = new Point(btnReviewSave.Left - Look.Px(4) - btnReviewWatch.Width, midY - btnReviewWatch.Height / 2);
            };

            var tabsFrame = new Panel { Dock = DockStyle.Fill, BackColor = Look.Line, Padding = new Padding(1) };
            tabsFrame.Controls.Add(tabs);

            reviewBody.Controls.Add(tabsFrame);
            reviewBody.Controls.Add(reviewBar);
            reviewBody.Controls.Add(reviewTop);
            foreach (var c in new Control[] { tabsFrame, reviewBar, reviewTop })
            {
                reviewBody.Controls.SetChildIndex(c, reviewBody.Controls.Count - 1);
            }

            pageReview = new Centered(reviewBody, Look.Px(1120));
            RegisterPage(StepReview, pageReview);
        }

        private void BuildPushPage()
        {
            pagePush = new PageHost();
            var col = pagePush.Column;

            pushPreCard = new VStack
            {
                Card = true,
                Gap = Look.Px(10),
                Inset = new Padding(Look.Px(18)),
                BackColor = Look.Surface
            };
            pushPreCard.Controls.Add(Ui.Title("Push changes to Dataverse"));
            lblPushSummary = Ui.Text(string.Empty);
            pushPreCard.Controls.Add(lblPushSummary);
            pushConflictCallout = new Callout { Tone = Severity.Warn, Visible = false };
            pushPreCard.Controls.Add(pushConflictCallout);
            var extraRow = new FlowLayoutPanel { AutoSize = true, WrapContents = true, BackColor = Look.Surface, Margin = Padding.Empty };
            var btnCreateNew = Ui.Secondary("Create new flows...", () => ExecuteMethod(CreateNewFlows));
            var btnRefs = Ui.Secondary("Connection references...", () => ExecuteMethod(ShowSolutionConnectionReferences));
            extraRow.Controls.Add(btnCreateNew);
            extraRow.Controls.Add(btnRefs);
            pushPreCard.Controls.Add(extraRow);
            col.Controls.Add(pushPreCard);

            pushDoneCard = new VStack
            {
                Card = true,
                Gap = Look.Px(10),
                Inset = new Padding(Look.Px(18)),
                BackColor = Look.Surface,
                Visible = false
            };
            lblPushDoneHeadline = Ui.Title(string.Empty);
            pushDoneCard.Controls.Add(lblPushDoneHeadline);
            pushDoneCallout = new Callout();
            pushDoneCard.Controls.Add(pushDoneCallout);
            pushDoneDetailsRow = new ActionRow("Push results", "Review every flow outcome.", "View details...", () => ShowLastPushDetailsDialog())
            {
                Divider = false
            };
            pushDoneCard.Controls.Add(pushDoneDetailsRow);
            col.Controls.Add(pushDoneCard);

            RegisterPage(StepPush, pagePush);
        }

        private void RegisterPage(int index, Control page)
        {
            pages[index] = page;
            page.Visible = false;
            pagesHost.Controls.Add(page);
        }

        private void GoTo(int nextStep)
        {
            step = Math.Max(StepLoad, Math.Min(StepPush, nextStep));
            XrmTools.UI.RenderUpdates.Transition(pagesHost, pages, step, RefreshCurrentPage);

            ArrangeDocking();
        }

        private int MaxReachableStep()
        {
            if (flows.Count > 0) return StepPush;
            return StepFolder;
        }

        private void RefreshCurrentPage()
        {
            switch (step)
            {
                case StepLoad:
                    RefreshLoadPage();
                    break;
                case StepFolder:
                    RefreshFolderPage();
                    break;
                case StepReview:
                    RefreshReviewPage();
                    break;
                case StepPush:
                    RefreshPushPage();
                    break;
            }

            RefreshStepper();
            UpdateFooter();
        }

        private void RefreshStepper()
        {
            var max = MaxReachableStep();
            stepper.Set(step, new[] { true, max >= StepFolder, max >= StepReview, max >= StepPush });
        }

        private string recentKey;

        private void RefreshLoadPage()
        {
            if (chkReopenLast != null)
            {
                chkReopenLast.Checked = settings.ReopenLastSolution;
            }

            lblLoadSummary.Text = flows.Count > 0
                ? $"Loaded: {flows.Count} flow(s) from {(loadedSolution != null ? loadedSolution.Name : "the organization")}."
                : statusText;

            var recent = ConnectionDetail == null ? new List<RecentSolution>() : settings.GetRecentSolutions(ConnectionDetail.WebApplicationUrl);
            var key = string.Join("\n", recent.Take(5).Select(r => $"{r.Url}|{r.Id}|{r.Name}|{r.UniqueName}"));
            if (recentKey == key)
            {
                pageLoad.Fit();
                return;
            }
            recentKey = key;
            XrmTools.UI.RenderUpdates.ClearOwned(recentCard);
            if (recent.Count > 0)
            {
                recentCard.Controls.Add(Ui.Heading("Recent solutions"));
                foreach (var r in recent.Take(5))
                {
                    var sol = r.ToSolution();
                    recentCard.Controls.Add(new ActionRow(r.Name, r.UniqueName, "Load", () => ExecuteMethod(() => LoadFlows(sol)))
                    {
                        Divider = true
                    });
                }

                recentCard.Visible = true;
            }
            else
            {
                recentCard.Visible = false;
            }

            pageLoad.Fit();
        }

        private void RefreshFolderPage()
        {
            rowFolderPath.Description = links == null
                ? "No flows folder picked yet. Pick the folder of your repo holding flows.links.json."
                : $"{links.Folder} ({links.Links.Count} linked flow(s))";
            var build = GetBuildCommand();
            rowBuildCmd.Description = build == null
                ? "No build command set."
                : $"{build.Item1} {(build.Item3 ? "(from links file)" : "(personal setting)")}";
            rowSaveToFolder.Button.Enabled = flows.Count > 0;
            rowSaveToFolder.Button.Apply();

            folderEnvQuestionCard.Visible = false;
            if (ConnectionDetail == null)
            {
                folderEnvCallout.Tone = Severity.Info;
                folderEnvCallout.Text = "Connect to Dataverse at the top of XrmToolBox to load and push flows.";
            }
            else
            {
                var name = ConnectionDetail.ConnectionName ?? ConnectionDetail.OrganizationFriendlyName ?? "this environment";
                var known = settings.GetEnvironmentType(ConnectionDetail.WebApplicationUrl);
                if (known != null)
                {
                    folderEnvCallout.Tone = known.IsDevOrTest ? Severity.Good : Severity.Danger;
                    folderEnvCallout.Text = known.IsDevOrTest
                        ? $"{name} is confirmed as development or test."
                        : $"{name} is production: pushing and state changes are blocked.";
                }
                else if (IsProduction(ConnectionDetail))
                {
                    folderEnvCallout.Tone = Severity.Danger;
                    folderEnvCallout.Text = $"{name} is production (PROD label): pushing is blocked.";
                }
                else
                {
                    folderEnvCallout.Tone = Severity.Warn;
                    folderEnvCallout.Text = $"Confirm whether {name} is development/test or production before pushing.";
                    lblFolderEnvQuestion.Text = $"Is {name} a development or test environment?";
                    folderEnvQuestionCard.Visible = true;
                }
            }

            pageFolder.Fit();
        }

        private void RefreshReviewPage()
        {
            var changed = flows.Count(f => f.State == LocalState.Changed);
            var invalid = flows.Count(f => f.State == LocalState.Invalid);
            var same = flows.Count(f => f.State == LocalState.Same);

            if (flows.Count == 0)
            {
                reviewHeadline.Text = "No flows loaded";
                reviewSummary = statusText;
            }
            else if (changed + invalid == 0)
            {
                reviewHeadline.Text = "All linked flows match the organization";
                reviewSummary = $"{(loadedSolution != null ? loadedSolution.Name : "All cloud flows")} · {links?.Folder ?? "No folder chosen"} · {watcher.WatchedFiles.Count} watched";
            }
            else
            {
                reviewHeadline.Text = $"{changed} changed flow(s)" + (invalid > 0 ? $", {invalid} with errors" : string.Empty);
                reviewSummary = $"{(loadedSolution != null ? loadedSolution.Name : "All cloud flows")} · {links?.Folder ?? "No folder chosen"} · {statusText}";
            }

            UpdateCheckCount();
            tileChanged.Set(changed, "Changed locally", Severity.Good);
            tileInvalid.Set(invalid, "With errors", Severity.Danger);
            tileSame.Set(same, "In sync", Severity.Info);
            tileAll.Set(flows.Count, "All flows", Severity.Info);

            tileChanged.Selected = flowFilter == FlowBucket.Changed;
            tileInvalid.Selected = flowFilter == FlowBucket.Invalid;
            tileSame.Selected = flowFilter == FlowBucket.Same;
            tileAll.Selected = flowFilter == FlowBucket.All;

            if (ConnectionDetail != null && IsProduction(ConnectionDetail))
            {
                reviewCallout.Tone = Severity.Danger;
                reviewCallout.Text = $"{ConnectionDetail.ConnectionName ?? "This environment"} is production: pushes are blocked here.";
                reviewCallout.Visible = true;
            }
            else if (invalid > 0)
            {
                reviewCallout.Tone = Severity.Warn;
                reviewCallout.Text = $"{invalid} flow file(s) have validation errors (hover a row to see them). Fix before pushing.";
                reviewCallout.Visible = true;
            }
            else if (links == null && flows.Count > 0)
            {
                reviewCallout.Tone = Severity.Info;
                reviewCallout.Text = "Choose a repo folder (Local files) or click Save to folder to export flows as JSON.";
                reviewCallout.Visible = true;
            }
            else
            {
                reviewCallout.Visible = false;
            }

            if (btnReviewCompare != null)
            {
                btnReviewCompare.Enabled = SelectedFlow?.LocalContent != null;
                btnReviewCompare.Apply();
            }

            if (btnReviewWatch != null)
            {
                btnReviewWatch.Text = links == null ? "Watching (0)" : $"Watching ({watcher.WatchedFiles.Count})";
            }
        }

        private void RefreshPushPage()
        {
            pushPreCard.Visible = !pushDone;
            pushDoneCard.Visible = pushDone;

            if (!pushDone)
            {
                var changed = flows.Count(f => f.State == LocalState.Changed);
                var invalid = flows.Count(f => f.State == LocalState.Invalid);
                var build = GetBuildCommand();
                lblPushSummary.Text =
                    $"Target environment: {EnvironmentText()}{Environment.NewLine}"
                    + $"Loaded scope: {(loadedSolution != null ? loadedSolution.Name : "All cloud flows")}{Environment.NewLine}"
                    + $"Changed files ready: {changed}  ·  Files with errors: {invalid}{Environment.NewLine}"
                    + (build != null ? $"Pre-push build: {build.Item1}" : "Pre-push build: none");

                if (invalid > 0)
                {
                    pushConflictCallout.Visible = true;
                    pushConflictCallout.Text = $"{invalid} file(s) have errors and cannot be pushed until fixed.";
                }
                else
                {
                    pushConflictCallout.Visible = false;
                }
            }
            else
            {
                var updated = lastPushResults.Count(r => r.Updated);
                var leftOff = lastPushResults.Count(r => r.LeftOff);
                var failed = lastPushResults.Count(r => !r.Updated);
                lblPushDoneHeadline.Text = leftOff == 0 && failed == 0
                    ? $"Pushed {updated} flow(s)"
                    : $"Pushed {updated} of {lastPushResults.Count} flow(s)";
                pushDoneCallout.Tone = leftOff > 0 || failed > 0 ? Severity.Warn : Severity.Good;
                pushDoneCallout.Text = leftOff > 0
                    ? $"{leftOff} flow(s) remained OFF. Fix connection bindings or errors and turn them back on."
                    : failed > 0
                        ? $"{failed} flow(s) failed to update."
                        : "All selected flows updated cleanly.";
                pushDoneDetailsRow.Description = $"{lastPushResults.Count} flow result(s)";
            }

            pagePush.Fit();
        }

        private void UpdateFooter()
        {
            footer.Back.Visible = step > StepLoad;
            footer.Back.Enabled = !busy;
            footer.Back.Text = step == StepPush && pushDone ? "Back to review" : "Back";

            var changedTotal = flows.Count(f => f.State == LocalState.Changed || f.State == LocalState.Invalid);
            switch (step)
            {
                case StepLoad:
                    footer.Primary.Text = flows.Count > 0 ? "Next" : "Choose solution...";
                    footer.Primary.Enabled = !busy;
                    footer.Hint = flows.Count > 0
                        ? $"{flows.Count} flow(s) loaded. Continue to folder & review."
                        : "Load the cloud flows of a solution to start.";
                    break;

                case StepFolder:
                    footer.Primary.Text = flows.Count > 0 ? "Next: review & edit" : "Load flows...";
                    footer.Primary.Enabled = !busy;
                    footer.Hint = links == null
                        ? "Pick a flows folder for local JSON editing, or continue."
                        : $"Using flows folder: {links.Folder}";
                    break;

                case StepReview:
                    footer.Primary.Text = changedTotal > 0 ? $"Next: push ({changedTotal})" : "Push & create options";
                    footer.Primary.Enabled = !busy && flows.Count > 0;
                    footer.Hint = statusText;
                    break;

                case StepPush:
                    if (pushDone)
                    {
                        footer.Primary.Text = "Back to review";
                        footer.Primary.Enabled = !busy;
                        footer.Hint = "Return to the flows list.";
                    }
                    else
                    {
                        footer.Primary.Text = changedTotal > 0 ? $"Push changes ({changedTotal})" : "Push changes";
                        footer.Primary.Enabled = !busy && changedTotal > 0 && !(ConnectionDetail != null && IsProduction(ConnectionDetail));
                        footer.Hint = ConnectionDetail != null && IsProduction(ConnectionDetail)
                            ? "Production environment: pushes are blocked."
                            : changedTotal == 0
                                ? "Edit and save a linked flow file first, then push."
                                : "Opens Push dialog to review differences before updating Dataverse.";
                    }
                    break;
            }

            footer.Primary.Apply();
            footer.Back.Apply();
            footer.PerformLayout();
        }

        private void OnPrimary()
        {
            if (busy) return;

            switch (step)
            {
                case StepLoad:
                    if (flows.Count > 0) GoTo(StepFolder);
                    else ExecuteMethod(ChooseSolution);
                    break;

                case StepFolder:
                    if (flows.Count > 0) GoTo(StepReview);
                    else ExecuteMethod(ChooseSolution);
                    break;

                case StepReview:
                    pushDone = false;
                    GoTo(StepPush);
                    break;

                case StepPush:
                    if (pushDone)
                    {
                        pushDone = false;
                        GoTo(StepReview);
                    }
                    else
                    {
                        ExecuteMethod(PushChanges);
                    }
                    break;
            }
        }

        private void RecordEnvironmentAnswer(bool isDevOrTest)
        {
            if (ConnectionDetail?.WebApplicationUrl == null) return;
            var name = ConnectionDetail.ConnectionName ?? ConnectionDetail.OrganizationFriendlyName ?? "this environment";
            settings.SetEnvironmentType(ConnectionDetail.WebApplicationUrl, name, isDevOrTest);
            settings.Save();
            UpdateEnvironmentChip();
            RefreshCurrentPage();
        }

        private void ToggleFlowBucket(FlowBucket bucket)
        {
            flowFilter = flowFilter == bucket && bucket != FlowBucket.All ? FlowBucket.All : bucket;
            RenderFlows(false);
        }

        private bool MatchesFlowBucket(CloudFlow f)
        {
            switch (flowFilter)
            {
                case FlowBucket.Changed: return f.State == LocalState.Changed;
                case FlowBucket.Invalid: return f.State == LocalState.Invalid;
                case FlowBucket.Same: return f.State == LocalState.Same;
                default: return true;
            }
        }

        private void UpdateEnvironmentChip()
        {
            var detail = ConnectionDetail;
            if (detail == null)
            {
                header.Chip.Set("Not connected", Severity.Info);
                header.PerformLayout();
                return;
            }

            var name = detail.ConnectionName ?? detail.OrganizationFriendlyName ?? "this environment";
            var known = settings.GetEnvironmentType(detail.WebApplicationUrl);
            if (known != null)
            {
                header.Chip.Set(known.IsDevOrTest ? name + ": dev/test" : name + ": production, writes blocked", known.IsDevOrTest ? Severity.Good : Severity.Danger);
            }
            else if (IsProduction(detail))
            {
                header.Chip.Set(name + ": production, writes blocked", Severity.Danger);
            }
            else
            {
                header.Chip.Set(name + ": type not confirmed", Severity.Warn);
            }

            header.PerformLayout();
        }

        private void UpdateBadge() => UpdateEnvironmentChip();

        private void UpdateFolderLabel()
        {
            if (step == StepFolder || step == StepReview) RefreshCurrentPage();
        }

        private void UpdateGuidance()
        {
            if (step == StepReview || step == StepLoad || step == StepFolder || step == StepPush)
            {
                RefreshStepper();
                UpdateFooter();
            }
        }

        private void SetStatus(string text)
        {
            statusText = text ?? string.Empty;
            if (footer != null && step == StepReview)
            {
                footer.Hint = statusText;
            }
        }

        private void SetBusy(bool running, string message = null)
        {
            busy = running;
            busyBar.Message = message ?? string.Empty;
            busyBar.SetProgress(running ? -1 : (int?)null);
            UpdateFooter();
            RefreshStepper();
            ArrangeDocking();
        }

        private void ArrangeDocking()
        {
            XrmTools.UI.RenderUpdates.DockOrder(this, pagesHost, busyBar, notice, footer, header);
        }

        private void ShowLastPushDetailsDialog()
        {
            if (lastPushResults.Count == 0) return;
            var text = new System.Text.StringBuilder();
            foreach (var r in lastPushResults.OrderByDescending(r => r.LeftOff).ThenBy(r => r.Updated))
            {
                text.AppendLine($"{(r.LeftOff ? "OFF   " : r.Updated ? "OK    " : "FAILED")} {r.Name}");
                text.AppendLine($"       {r.Message}");
                text.AppendLine();
            }

            DetailsDialog.Show(this, "Push results", text.ToString());
        }
    }
}
