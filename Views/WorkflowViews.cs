using Microsoft.EntityFrameworkCore;
using NDFMS.Controllers;
using NDFMS.Models;
using NDFMS.Services;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace NDFMS.Views;

public static class WorkflowViews
{
    static UIElement HoverPanel(string title, params (string Label, string Value)[] rows)
    {
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock
        {
            Text = title,
            FontWeight = FontWeights.Bold,
            FontSize = 13,
            Foreground = Ui.Br("BrushDeepest"),
            Margin = new Thickness(0, 0, 0, 6)
        });
        foreach (var (lbl, val) in rows)
        {
            if (string.IsNullOrWhiteSpace(val)) continue;
            var g = new Grid { Margin = new Thickness(0, 0, 0, 3) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.Children.Add(new TextBlock { Text = lbl, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Ui.Br("BrushMutedText") });
            var tv = new TextBlock { Text = val, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Ui.Br("BrushDeepest"), TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(tv, 1);
            g.Children.Add(tv);
            sp.Children.Add(g);
        }
        return sp;
    }

    static void SafeRun(Action act)
    {
        try { act(); }
        catch (SessionRevokedException sre) { (Application.Current.MainWindow as MainWindow)?.HandleSessionRevoked(sre); }
        catch (Exception ex) { Ui.Warn(Ui.FriendlyError(ex)); }
    }

    static MenuItem CtxItem(string header, Action onClick)
    {
        var mi = new MenuItem { Header = header };
        mi.Click += (_, _) => onClick();
        return mi;
    }

    // =================================================================================
    //  APPROVING OFFICER
    // =================================================================================
    public static UIElement BuildApproverDashboard(Action<string> navigate)
    {
        var sp = new StackPanel();
        var all = ExpenseService.List();
        var waiting = all.Where(r => r.Status is "Pending" or "Partially Approved").ToList();
        var actionable = waiting.Where(r => r.CanCurrentApproverAct).ToList();
        var decided = all.Where(r => r.Status is "Approved" or "Rejected" or "Returned" or "Disbursed").Take(8).ToList();
        var stats = SmartService.GetBottleneckStats();

        var pal = Ui.ChartPalette();
        sp.Children.Add(Ui.KpiRow(
            Ui.KpiCard("Waiting for Your Review", actionable.Count.ToString(), Fmt.Peso(actionable.Sum(r => r.Amount)) + " awaiting decision",
                darkAccent: true, formulaTip: "Pending or Step 2 requests you have not yet signed.", onClick: () => navigate("Review Requests")),
            Ui.KpiCard("Queue SLA & Overdue", stats.OverdueCount > 0 ? $"{stats.OverdueCount} Overdue" : "On Track",
                $"Avg turnaround: {(stats.AvgApprovalDays > 0 ? $"{stats.AvgApprovalDays:0.#} day(s)" : "N/A")} • {waiting.Count} waiting",
                formulaTip: "Overdue requests have waited more than 3 days since submission.", onClick: () => navigate("Review Requests"), accentStripe: pal[4]),
            Ui.KpiCard("Approved / Disbursed", all.Count(r => r.Status is "Approved" or "Disbursed").ToString(),
                Fmt.Peso(all.Where(r => r.Status is "Approved" or "Disbursed").Sum(r => r.Amount)),
                formulaTip: "Combined total of fully approved and paid expense requests.", accentStripe: pal[0]),
            Ui.KpiCard("Returned / Rejected", all.Count(r => r.Status is "Rejected" or "Returned").ToString(),
                $"{all.Count(r => r.Status == "Returned")} Returned • {all.Count(r => r.Status == "Rejected")} Rejected",
                formulaTip: "Requests returned for revision or rejected with remarks.", accentStripe: pal[2])
        ));

        sp.Children.Add(Analytics.InsightBanner("Approver Digest", SmartService.GetExecutiveDigest(),
            warn: stats.OverdueCount > 0, onClick: () => navigate("Review Requests")));

        var quick = new WrapPanel { Margin = new Thickness(0, 0, 0, 14) };
        quick.Children.Add(Ui.Btn("Review Requests", (_, _) => navigate("Review Requests"), "PrimaryButton", new Thickness(0, 0, 8, 4)));
        quick.Children.Add(Ui.Btn("Program Balances", (_, _) => navigate("Program Balances"), "SecondaryButton", new Thickness(0, 0, 8, 4)));
        quick.Children.Add(Ui.Btn("Reports & Analytics", (_, _) => navigate("Reports"), "OutlineButton", new Thickness(0, 0, 0, 4)));
        sp.Children.Add(quick);

        var charts = new Grid { Margin = new Thickness(0, 0, 0, 14) };
        charts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        charts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        charts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });

        int coSignerCount = Math.Max(0, waiting.Count - actionable.Count);
        int approvedDisbCount = all.Count(r => r.Status is "Approved" or "Disbursed");
        int rejCancCount = all.Count(r => r.Status is "Rejected" or "Cancelled");
        charts.Children.Add(Analytics.DonutChartCard("Request Pipeline", "Current status mix across queue",
        [
            new Analytics.ChartItem("Actionable by You", actionable.Count, actionable.Count.ToString(), pal[4]),
            new Analytics.ChartItem("Awaiting Co-Signer", coSignerCount, coSignerCount.ToString(), pal[2]),
            new Analytics.ChartItem("Approved / Disbursed", approvedDisbCount, approvedDisbCount.ToString(), pal[0]),
            new Analytics.ChartItem("Rejected / Cancelled", rejCancCount, rejCancCount.ToString(), pal[3])
        ], actionable.Count.ToString(), "Actionable"));

        var availByProg = ProgramService.ListWithBalances().ToDictionary(p => p.ProgramID, p => p.AvailableBalance);
        var demandComp = all.GroupBy(r => new { r.ProgramID, r.ProgramName })
            .OrderByDescending(g => g.Sum(x => x.Amount))
            .Take(5)
            .Select(g =>
            {
                decimal reqVol = g.Sum(x => x.Amount);
                decimal avail = availByProg.GetValueOrDefault(g.Key.ProgramID, 0m);
                return (g.Key.ProgramName, reqVol, Fmt.Peso(reqVol), avail, Fmt.Peso(avail));
            }).ToList();
        var compCard = Analytics.ComparisonBarChartCard(
            "Program Demand vs Available Balance",
            "Requested volume compared to spendable funds",
            "Requested Volume", pal[3], "Available Balance", pal[1], demandComp);
        Grid.SetColumn(compCard, 2);
        charts.Children.Add(compCard);
        sp.Children.Add(charts);

        var split = new Grid();
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var waitGrid = Ui.Grid();
        waitGrid.Height = 250;
        waitGrid.ToolTip = "Double-click any waiting request to review and decide immediately";
        waitGrid.Columns.Add(Ui.Col("Req No.", "RequestNo", 105));
        waitGrid.Columns.Add(Ui.FlexCol("Program", "ProgramName", 1));
        waitGrid.Columns.Add(Ui.Col("Amount", "AmountText", 110, true));
        waitGrid.Columns.Add(Ui.Col("SLA", "SlaText", 82));
        waitGrid.Columns.Add(Ui.StatusCol("Status", "Status", 130));
        waitGrid.ItemsSource = waiting;
        waitGrid.MouseDoubleClick += (_, _) =>
        {
            if (waitGrid.SelectedItem is not ExpenseService.RequestRow req) return;
            if (req.CanCurrentApproverAct)
            {
                if (new ApproveRejectDialog(req).ShowDialog() == true)
                {
                    Ui.Toast($"Decision recorded for {req.RequestNo}.");
                    navigate("Dashboard");
                }
            }
            else
            {
                new RequestDetailsDialog(req).ShowDialog();
            }
        };

        var waitPanel = new StackPanel();
        waitPanel.Children.Add(Ui.SectionTitle("Requests Waiting for Approval (Double-Click to Review)"));
        waitPanel.Children.Add(waitGrid);
        split.Children.Add(Ui.Card(waitPanel, new Thickness(0)));

        var decGrid = Ui.Grid();
        decGrid.Height = 250;
        decGrid.ToolTip = "Double-click to view full approval trail";
        decGrid.Columns.Add(Ui.Col("Req No.", "RequestNo", 110));
        decGrid.Columns.Add(Ui.FlexCol("Program", "ProgramName", 1));
        decGrid.Columns.Add(Ui.Col("Amount", "AmountText", 115, true));
        decGrid.Columns.Add(Ui.StatusCol("Status", "Status", 110));
        decGrid.ItemsSource = decided;
        decGrid.MouseDoubleClick += (_, _) =>
        {
            if (decGrid.SelectedItem is ExpenseService.RequestRow req)
                new RequestDetailsDialog(req).ShowDialog();
        };

        var decPanel = new StackPanel();
        decPanel.Children.Add(Ui.SectionTitle("Recently Decided"));
        decPanel.Children.Add(decGrid);
        var decCard = Ui.Card(decPanel, new Thickness(0));
        Grid.SetColumn(decCard, 2);
        split.Children.Add(decCard);

        sp.Children.Add(split);
        return sp;
    }

    public static UIElement BuildReviewRequests()
    {
        var sp = new StackPanel();
        var pg = new PaginatedGrid<ExpenseService.RequestRow>(375, 10);
        pg.Grid.Columns.Add(Ui.Col("Req No.", "RequestNo", 110));
        pg.Grid.Columns.Add(Ui.Col("Date", "DateText", 100));
        pg.Grid.Columns.Add(Ui.FlexCol("Program", "ProgramName", 1.1));
        pg.Grid.Columns.Add(Ui.Col("Category", "CategoryName", 105));
        pg.Grid.Columns.Add(Ui.Col("Requested By", "RequestedByName", 125));
        pg.Grid.Columns.Add(Ui.Col("Amount", "AmountText", 110, true));
        pg.Grid.Columns.Add(Ui.Col("Available", "AvailableText", 110, true));
        pg.Grid.Columns.Add(Ui.Col("Step", "ApprovalProgress", 68));
        pg.Grid.Columns.Add(Ui.Col("SLA", "SlaText", 92));
        pg.Grid.Columns.Add(Ui.Col("Supporting Doc", "AttachmentName", 110));
        pg.Grid.Columns.Add(Ui.StatusCol("Status", "Status", 130));

        var txtSearch = Ui.SearchBox("Search req no., program, requester...", 220);
        var cbMode = new ComboBox { Style = (Style)Application.Current.FindResource("ModernComboBox"), Width = 210 };
        cbMode.Items.Add("Actionable for Me");
        cbMode.Items.Add("Pending 1st Approval");
        cbMode.Items.Add("Pending 2nd Approval");
        cbMode.Items.Add("Overdue (>3 days)");
        cbMode.Items.Add("Returned / Rejected");
        cbMode.Items.Add("All Requests");
        cbMode.SelectedIndex = 0;

        var cbProg = new ComboBox { Style = (Style)Application.Current.FindResource("ModernComboBox"), Width = 170, DisplayMemberPath = "ProgramName" };
        var progs = new List<Models.Program> { new() { ProgramID = 0, ProgramName = "All Programs" } };
        progs.AddRange(ProgramService.List());
        cbProg.ItemsSource = progs;
        cbProg.SelectedIndex = 0;

        var chips = new FilterChipsBar();
        bool syncing = false;

        void Load(bool autoSelectNext = false)
        {
            int? pid = (cbProg.SelectedItem as Models.Program)?.ProgramID;
            var all = ExpenseService.List(programId: pid, search: txtSearch.Text);
            if (!syncing)
            {
                chips.SetChips([
                    ("0", "Actionable for Me", all.Count(r => r.CanCurrentApproverAct)),
                    ("1", "Pending 1st Approval", all.Count(r => r.Status == "Pending")),
                    ("2", "Pending 2nd Approval", all.Count(r => r.Status == "Partially Approved")),
                    ("3", "Overdue", all.Count(r => r.IsOverdue)),
                    ("4", "Returned / Rejected", all.Count(r => r.Status is "Returned" or "Rejected")),
                    ("5", "All Requests", all.Count)
                ], cbMode.SelectedIndex.ToString(), new Dictionary<string, string>
                {
                    ["3"] = "Requests waiting more than 3 days for approval."
                });
            }

            var filtered = cbMode.SelectedIndex switch
            {
                0 => all.Where(r => r.CanCurrentApproverAct),
                1 => all.Where(r => r.Status == "Pending"),
                2 => all.Where(r => r.Status == "Partially Approved"),
                3 => all.Where(r => r.IsOverdue),
                4 => all.Where(r => r.Status is "Returned" or "Rejected"),
                _ => all
            };
            pg.SetItems(filtered);

            if (autoSelectNext)
            {
                var next = pg.Grid.Items.OfType<ExpenseService.RequestRow>().FirstOrDefault(r => r.CanCurrentApproverAct)
                    ?? pg.Grid.Items.OfType<ExpenseService.RequestRow>().FirstOrDefault();
                if (next != null) pg.Grid.SelectedItem = next;
            }
        }

        chips.SelectionChanged += key =>
        {
            syncing = true;
            if (int.TryParse(key, out int idx)) cbMode.SelectedIndex = idx;
            syncing = false;
            Load();
        };

        void OpenReviewOrDetails(ExpenseService.RequestRow req)
        {
            try
            {
                if (req.CanCurrentApproverAct)
                {
                    if (new ApproveRejectDialog(req).ShowDialog() == true)
                    {
                        Load(autoSelectNext: true);
                        Ui.Toast($"Decision recorded for {req.RequestNo}.");
                    }
                }
                else
                {
                    new RequestDetailsDialog(req).ShowDialog();
                }
            }
            catch (Exception ex) { Ui.Warn(Ui.FriendlyError(ex)); }
        }

        pg.SetRowHover(r => HoverPanel($"{r.RequestNo} — {r.AmountText}",
            ("Program", $"{r.ProgramCode} — {r.ProgramName}"),
            ("Category", r.CategoryName),
            ("Requested By", $"{r.RequestedByName} on {r.DateText}"),
            ("Available / Impact", $"{r.AvailableText} → {Fmt.Peso(r.AvailableBalance - r.Amount)}"),
            ("Approval & SLA", $"{r.ApprovalProgress} • {r.SlaText}"),
            ("Supporting Doc", r.HasAttachment ? r.AttachmentName! : "None"),
            ("Purpose", r.Purpose),
            ("Revision Notes", r.IsReturned && !string.IsNullOrEmpty(r.RevisionNotes) ? r.RevisionNotes : ""),
            ("Step 1 Note", string.IsNullOrEmpty(r.Step1Approver) ? "" : $"{r.Step1Display}: {(string.IsNullOrEmpty(r.Step1Remarks) ? "Approved" : r.Step1Remarks)}"),
            ("Step 2 Note", string.IsNullOrEmpty(r.Step2Approver) ? "" : $"{r.Step2Approver}: {(string.IsNullOrEmpty(r.Step2Remarks) ? "Decided" : r.Step2Remarks)}"),
            ("Storage", r.StorageText)));

        pg.SetRowContextMenu(r =>
        {
            var cm = new ContextMenu();
            if (r.CanCurrentApproverAct) cm.Items.Add(CtxItem("Review & Decide", () => OpenReviewOrDetails(r)));
            cm.Items.Add(CtxItem("View Full Details", () => new RequestDetailsDialog(r, () => { Load(autoSelectNext: true); Ui.Toast($"Decision recorded for {r.RequestNo}."); }).ShowDialog()));
            return cm;
        });

        pg.SetEmptyState("Approval Queue Clear", "No expense requests match the selected queue filter.");

        Load();
        txtSearch.TextChanged += (_, _) => Load();
        cbMode.SelectionChanged += (_, _) => { if (!syncing) Load(); };
        cbProg.SelectionChanged += (_, _) => Load();
        pg.Grid.MouseDoubleClick += (_, _) => { if (pg.Grid.SelectedItem is ExpenseService.RequestRow req) OpenReviewOrDetails(req); };

        var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        bar.Children.Add(Ui.Labeled("Search", txtSearch));
        bar.Children.Add(Ui.Labeled("Queue Filter", cbMode));
        bar.Children.Add(Ui.Labeled("Program", cbProg));
        bar.Children.Add(Ui.Btn("Review & Decide", (_, _) =>
        {
            if (pg.Grid.SelectedItem is not ExpenseService.RequestRow req) { Ui.Warn("Select an expense request first."); return; }
            if (req.Status is not ("Pending" or "Partially Approved")) { Ui.Warn($"Request {req.RequestNo} is already {req.Status}."); return; }
            if (!req.CanCurrentApproverAct) { Ui.Warn("You have already recorded a decision on this request. Another Approving Officer must complete Step 2."); return; }
            OpenReviewOrDetails(req);
        }, "PrimaryButton", new Thickness(0, 19, 8, 4)));
        bar.Children.Add(Ui.Btn("View Details", (_, _) =>
        {
            if (pg.Grid.SelectedItem is not ExpenseService.RequestRow req) { Ui.Warn("Select an expense request first."); return; }
            new RequestDetailsDialog(req, () => { Load(autoSelectNext: true); Ui.Toast($"Decision recorded for {req.RequestNo}."); }).ShowDialog();
        }, "OutlineButton", new Thickness(0, 19, 0, 4)));

        var card = new StackPanel();
        card.Children.Add(bar);
        card.Children.Add(chips);
        card.Children.Add(pg);
        sp.Children.Add(Ui.Card(card));
        return sp;
    }

    // =================================================================================
    //  PROGRAM COORDINATOR
    // =================================================================================
    public static UIElement BuildCoordinatorDashboard(Action<string> navigate)
    {
        var sp = new StackPanel();
        var myPrograms = ProgramService.ListWithBalances();
        var myReqs = ExpenseService.List(onlyMine: true);

        int cntDraft = myReqs.Count(r => r.Status == "Draft");
        int cntPending = myReqs.Count(r => r.Status == "Pending");
        int cntPartial = myReqs.Count(r => r.Status == "Partially Approved");
        int cntReturned = myReqs.Count(r => r.Status == "Returned");
        int cntApproved = myReqs.Count(r => r.Status == "Approved");
        int cntRejected = myReqs.Count(r => r.Status == "Rejected");
        int cntDisbursed = myReqs.Count(r => r.Status is "Disbursed" or "Partially Disbursed");

        var pal = Ui.ChartPalette();
        sp.Children.Add(Ui.KpiRow(
            Ui.KpiCard("Assigned Programs", myPrograms.Count.ToString(), $"Available: {Fmt.Peso(myPrograms.Sum(p => p.AvailableBalance))}",
                darkAccent: true, formulaTip: "Total spendable balance across all programs assigned to you.", onClick: () => navigate("My Programs")),
            Ui.KpiCard("Drafts & Returned", $"{cntDraft + cntReturned}", $"{cntDraft} Draft (not submitted) • {cntReturned} Returned",
                formulaTip: "Draft requests remain unsubmitted and separate from Awaiting Review.", onClick: () => navigate("My Requests"), accentStripe: cntReturned > 0 ? Ui.Br("BrushGold") : pal[3]),
            Ui.KpiCard("Awaiting Review", $"{cntPending + cntPartial}", $"{cntPending} Step 1 Pending • {cntPartial} Step 2 Review",
                formulaTip: "Submitted requests currently queued for Approving Officer review (excludes Drafts).", onClick: () => navigate("My Requests"), accentStripe: pal[1]),
            Ui.KpiCard("Approved & Disbursed", $"{cntApproved + cntDisbursed}", $"{cntApproved} Approved • {cntDisbursed} Disbursed • {cntRejected} Rejected",
                formulaTip: "Requests ready for Finance release, already disbursed, or rejected.", onClick: () => navigate("Liquidations"), accentStripe: pal[0])
        ));

        sp.Children.Add(Analytics.InsightBanner("Coordinator Digest", SmartService.GetExecutiveDigest()));

        if (cntReturned > 0)
        {
            sp.Children.Add(Analytics.InsightBanner("Action Required: Returned Requests",
                $"{cntReturned} request(s) were returned by an Approving Officer for revision. Open My Requests to edit and resubmit.",
                warn: true, onClick: () => navigate("My Requests")));
        }

        var lowProg = myPrograms.Where(p => p.IsLowBalance).ToList();
        if (lowProg.Count > 0)
        {
            sp.Children.Add(Analytics.InsightBanner("Low Program Balance Alert (Under 15% of Budget Left)",
                string.Join(", ", lowProg.Select(p => $"{p.ProgramCode} ({p.AvailableText})")), warn: true, onClick: () => navigate("My Programs")));
        }

        var quick = new WrapPanel { Margin = new Thickness(0, 0, 0, 14) };
        quick.Children.Add(Ui.Btn("+ Submit Request", (_, _) => navigate("Submit Request"), "PrimaryButton", new Thickness(0, 0, 8, 4)));
        quick.Children.Add(Ui.Btn("My Requests", (_, _) => navigate("My Requests"), "SecondaryButton", new Thickness(0, 0, 8, 4)));
        quick.Children.Add(Ui.Btn("Expense Liquidations", (_, _) => navigate("Liquidations"), "SecondaryButton", new Thickness(0, 0, 8, 4)));
        quick.Children.Add(Ui.Btn("My Programs", (_, _) => navigate("My Programs"), "OutlineButton", new Thickness(0, 0, 0, 4)));
        sp.Children.Add(quick);

        var charts = new Grid { Margin = new Thickness(0, 0, 0, 14) };
        charts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
        charts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        charts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var progComp = myPrograms.Take(5)
            .Select(p => ($"{p.ProgramCode} — {p.ProgramName}", p.Allocated, p.AllocatedText, p.AvailableBalance, p.AvailableText))
            .ToList();
        charts.Children.Add(Analytics.ComparisonBarChartCard(
            "Assigned Programs: Allocated vs Available",
            "Remaining spendable capacity per program",
            "Allocated", pal[0], "Available", pal[1], progComp));

        var reqMix = Analytics.DonutChartCard("My Request Statuses", "Breakdown of submitted and draft requests",
        [
            new Analytics.ChartItem("In Review", cntPending + cntPartial, (cntPending + cntPartial).ToString(), pal[2]),
            new Analytics.ChartItem("Approved / Disbursed", cntApproved + cntDisbursed, (cntApproved + cntDisbursed).ToString(), pal[0]),
            new Analytics.ChartItem("Returned / Draft", cntReturned + cntDraft, (cntReturned + cntDraft).ToString(), pal[1]),
            new Analytics.ChartItem("Rejected", cntRejected, cntRejected.ToString(), pal[4])
        ], myReqs.Count.ToString(), "Submitted");
        Grid.SetColumn(reqMix, 2);
        charts.Children.Add(reqMix);
        sp.Children.Add(charts);

        var split = new Grid();
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });

        var progGrid = Ui.Grid();
        progGrid.Height = 250;
        progGrid.ToolTip = "Double-click any program to submit an expense request for it";
        progGrid.Columns.Add(Ui.Col("Code", "ProgramCode", 90));
        progGrid.Columns.Add(Ui.FlexCol("Program", "ProgramName", 1));
        progGrid.Columns.Add(Ui.Col("Available", "AvailableText", 110, true));
        progGrid.Columns.Add(Ui.Col("Runway", "RunwayText", 108));
        progGrid.ItemsSource = myPrograms;
        progGrid.MouseDoubleClick += (_, _) =>
        {
            if (progGrid.SelectedItem is ProgramService.ProgramRow pr && new ExpenseRequestDialog(null, pr.ProgramID).ShowDialog() == true)
            {
                Ui.Toast($"Expense request submitted for {pr.ProgramCode}.");
                navigate("Dashboard");
            }
        };

        var progPanel = new StackPanel();
        progPanel.Children.Add(Ui.SectionTitle("Assigned Programs (Double-Click to Request)"));
        progPanel.Children.Add(progGrid);
        split.Children.Add(Ui.Card(progPanel, new Thickness(0)));

        var reqGrid = Ui.Grid();
        reqGrid.Height = 250;
        reqGrid.ToolTip = "Double-click a request to inspect details and remarks";
        reqGrid.Columns.Add(Ui.Col("Req No.", "RequestNo", 105));
        reqGrid.Columns.Add(Ui.FlexCol("Program", "ProgramName", 1));
        reqGrid.Columns.Add(Ui.Col("Amount", "AmountText", 110, true));
        reqGrid.Columns.Add(Ui.Col("Step", "ApprovalProgress", 65));
        reqGrid.Columns.Add(Ui.StatusCol("Status", "Status", 130));
        reqGrid.ItemsSource = myReqs.Take(10).ToList();
        reqGrid.MouseDoubleClick += (_, _) =>
        {
            if (reqGrid.SelectedItem is ExpenseService.RequestRow r)
                new RequestDetailsDialog(r, () => navigate("Dashboard")).ShowDialog();
        };

        var reqPanel = new StackPanel();
        reqPanel.Children.Add(Ui.SectionTitle("Recent Requests"));
        reqPanel.Children.Add(reqGrid);
        var reqCard = Ui.Card(reqPanel, new Thickness(0));
        Grid.SetColumn(reqCard, 2);
        split.Children.Add(reqCard);

        sp.Children.Add(split);
        return sp;
    }

    public static UIElement BuildSubmitRequestView(Action<string> navigate)
    {
        var org = AdminService.MyOrg();
        var balances = ProgramService.BalancesForCurrentUser();
        var cats = AdminService.Categories(activeOnly: true);

        var rootGrid = new Grid();
        rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
        rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.85, GridUnitType.Star) });

        var form = new StackPanel();
        form.Children.Add(Ui.SectionTitle("New Expense Request"));

        var savedLocalDraft = RequestDraftStore.Load(Session.UserID);
        bool hasLocalDraft = savedLocalDraft != null && (!string.IsNullOrWhiteSpace(savedLocalDraft.Purpose) || !string.IsNullOrWhiteSpace(savedLocalDraft.AmountText) || !string.IsNullOrWhiteSpace(savedLocalDraft.AttachmentPath));
        if (hasLocalDraft)
            form.Children.Add(Analytics.InsightBanner("Auto-Saved Draft Restored", "Your previous unsubmitted entries were restored from local storage.", warn: false));

        var reqNoTxt = new TextBox { Text = ExpenseService.NextRequestNo(), IsReadOnly = true, Style = (Style)Application.Current.FindResource("ModernTextBox"), Margin = new Thickness(0, 0, 0, 10) };
        form.Children.Add(new TextBlock { Text = "Request No.", Style = (Style)Application.Current.FindResource("FieldLabel") });
        form.Children.Add(reqNoTxt);

        form.Children.Add(new TextBlock { Text = "Assigned Program *", Style = (Style)Application.Current.FindResource("FieldLabel") });
        var progCb = new ComboBox { Style = (Style)Application.Current.FindResource("ModernComboBox"), Margin = new Thickness(0, 0, 0, 8) };
        progCb.ItemsSource = balances;
        progCb.DisplayMemberPath = "Program.ProgramName";
        if (hasLocalDraft && savedLocalDraft!.ProgramID > 0)
            progCb.SelectedItem = balances.FirstOrDefault(b => b.Program.ProgramID == savedLocalDraft.ProgramID) ?? (balances.Count > 0 ? balances[0] : null);
        else if (balances.Count > 0) progCb.SelectedIndex = 0;
        form.Children.Add(progCb);

        var balLbl = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Ui.Br("BrushForest"), TextWrapping = TextWrapping.Wrap };
        form.Children.Add(new Border
        {
            Background = Ui.Br("BrushMint"),
            BorderBrush = Ui.Br("BrushSage"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 0, 0, 10),
            Child = balLbl
        });

        var row = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.25, GridUnitType.Star) });

        var catWrap = new StackPanel();
        catWrap.Children.Add(new TextBlock { Text = "Expense Category *", Style = (Style)Application.Current.FindResource("FieldLabel") });
        var catCb = new ComboBox { Style = (Style)Application.Current.FindResource("ModernComboBox"), ItemsSource = cats, DisplayMemberPath = "CategoryName" };
        if (hasLocalDraft && savedLocalDraft!.CategoryID > 0)
            catCb.SelectedItem = cats.FirstOrDefault(c => c.CategoryID == savedLocalDraft.CategoryID) ?? (cats.Count > 0 ? cats[0] : null);
        else if (cats.Count > 0) catCb.SelectedIndex = 0;
        catWrap.Children.Add(catCb);

        var amtWrap = new StackPanel();
        amtWrap.Children.Add(new TextBlock { Text = "Amount Requested (PHP) *", Style = (Style)Application.Current.FindResource("FieldLabel") });
        var amtRow = new Grid();
        amtRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        amtRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        amtRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var amtTxt = new TextBox { Style = (Style)Application.Current.FindResource("ModernTextBox"), Text = hasLocalDraft ? savedLocalDraft!.AmountText : "" };
        Ui.NumericOnly(amtTxt);
        var btnFillAvail = Ui.Btn("Fill Available Balance", (_, _) =>
        {
            if (progCb.SelectedItem is ProgramBalance pb && pb.Available > 0)
                amtTxt.Text = Math.Round(pb.Available, 2).ToString("0.00", CultureInfo.InvariantCulture);
            else
                Ui.Warn("No available balance to fill for this program.");
        }, "OutlineButton");
        Grid.SetColumn(btnFillAvail, 2);
        amtRow.Children.Add(amtTxt);
        amtRow.Children.Add(btnFillAvail);
        amtWrap.Children.Add(amtRow);
        Grid.SetColumn(amtWrap, 2);

        row.Children.Add(catWrap);
        row.Children.Add(amtWrap);
        form.Children.Add(row);

        string? attachedName = hasLocalDraft ? savedLocalDraft!.AttachmentName : null;
        string? attachedPath = hasLocalDraft ? savedLocalDraft!.AttachmentPath : null;
        form.Children.Add(new TextBlock { Text = "Supporting Document (Optional — PDF, PNG, JPG up to 5 MB)", Style = (Style)Application.Current.FindResource("FieldLabel") });
        var attNameLbl = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var btnViewAtt = Ui.Btn("View", (_, _) => SafeRun(() => AttachmentStore.OpenAttachment(attachedPath)), "SmallActionButton", new Thickness(6, 0, 0, 0));
        var btnClearAtt = Ui.Btn("Clear", (_, _) => { attachedName = null; attachedPath = null; }, "SmallActionButton", new Thickness(6, 0, 0, 0));
        var btnPickAtt = Ui.Btn("Attach File", (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Select Supporting Document",
                Filter = "Supported Documents (*.pdf;*.png;*.jpg;*.jpeg)|*.pdf;*.png;*.jpg;*.jpeg"
            };
            if (dlg.ShowDialog() != true) return;
            SafeRun(() =>
            {
                var saved = AttachmentStore.SaveAttachment(dlg.FileName);
                attachedName = saved.DisplayName;
                attachedPath = saved.StoredPath;
            });
        }, "SecondaryButton", new Thickness(8, 0, 0, 0));

        var attDock = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(btnPickAtt, Dock.Right);
        DockPanel.SetDock(btnClearAtt, Dock.Right);
        DockPanel.SetDock(btnViewAtt, Dock.Right);
        attDock.Children.Add(btnPickAtt);
        attDock.Children.Add(btnClearAtt);
        attDock.Children.Add(btnViewAtt);
        attDock.Children.Add(new Border
        {
            Background = Ui.Br("BrushMint"),
            BorderBrush = Ui.Br("BrushSage"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 6, 10, 6),
            Child = attNameLbl
        });
        form.Children.Add(attDock);

        var alertHost = new StackPanel();
        form.Children.Add(alertHost);

        var assistantTxt = new TextBlock { FontSize = 12, Foreground = Ui.Br("BrushDeepest"), TextWrapping = TextWrapping.Wrap, LineHeight = 18 };
        form.Children.Add(new Border
        {
            Background = Ui.Br("BrushPageBg"),
            BorderBrush = Ui.Br("BrushBorder"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 0, 0, 10),
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = "Pre-Submission Assistant", FontSize = 12, FontWeight = FontWeights.Bold, Foreground = Ui.Br("BrushForest"), Margin = new Thickness(0, 0, 0, 3) },
                    assistantTxt
                }
            }
        });

        var btnSubmit = Ui.Btn("Submit Request", (_, _) => { }, "PrimaryButton", new Thickness(0, 0, 8, 0));

        // Right-panel controls updated dynamically by RefreshLive
        var rightProgCode = new TextBlock { FontSize = 11.5, FontWeight = FontWeights.Bold, Foreground = Ui.Br("BrushForest") };
        var rightProgTitle = new TextBlock { FontSize = 15, FontWeight = FontWeights.Bold, Foreground = Ui.Br("BrushDeepest"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 8) };
        var rightAllocVal = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.Bold, Foreground = Ui.Br("BrushDeepest"), HorizontalAlignment = HorizontalAlignment.Right };
        var rightDisbVal = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.Bold, Foreground = Ui.Br("BrushDeepest"), HorizontalAlignment = HorizontalAlignment.Right };
        var rightFundVal = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.Bold, Foreground = Ui.Br("BrushForest"), HorizontalAlignment = HorizontalAlignment.Right };
        var rightCommVal = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.Bold, Foreground = Ui.Br("BrushDeepest"), HorizontalAlignment = HorizontalAlignment.Right };
        var rightAvailVal = new TextBlock { FontSize = 13, FontWeight = FontWeights.Bold, Foreground = Ui.Br("BrushEmerald"), HorizontalAlignment = HorizontalAlignment.Right };
        var rightAfterVal = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.Bold, Foreground = Ui.Br("BrushForest"), HorizontalAlignment = HorizontalAlignment.Right };
        var utilBar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 10, Foreground = Ui.Br("BrushEmerald"), Background = Ui.Br("BrushMint"), BorderThickness = new Thickness(0), Margin = new Thickness(0, 6, 0, 4) };
        var utilLbl = new TextBlock { FontSize = 11.5, Foreground = Ui.Br("BrushMutedText"), Margin = new Thickness(0, 0, 0, 10) };
        var approvalPillTxt = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        var approvalPill = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 12), Child = approvalPillTxt };
        var recentProgGrid = Ui.Grid();
        recentProgGrid.Height = 190;
        recentProgGrid.Columns.Add(Ui.Col("Req No.", "RequestNo", 96));
        recentProgGrid.Columns.Add(Ui.FlexCol("Category", "CategoryName", 1));
        recentProgGrid.Columns.Add(Ui.Col("Amount", "AmountText", 98, true));
        recentProgGrid.Columns.Add(Ui.StatusCol("Status", "Status", 105));
        int loadedProgId = -1;

        void RefreshLive()
        {
            alertHost.Children.Clear();
            decimal.TryParse(amtTxt.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var val);

            if (progCb.SelectedItem is ProgramBalance pb)
            {
                balLbl.Text = val > 0
                    ? $"Available Balance: {Fmt.Peso(pb.Available)}  →  After Request: {Fmt.Peso(pb.Available - val)}   (Fund Balance: {Fmt.Peso(pb.FundBalance)} − Committed: {Fmt.Peso(pb.Committed)})"
                    : $"Available Balance: {Fmt.Peso(pb.Available)}   (Fund Balance: {Fmt.Peso(pb.FundBalance)} − Committed: {Fmt.Peso(pb.Committed)})";

                rightProgCode.Text = pb.Program.ProgramCode;
                rightProgTitle.Text = pb.Program.ProgramName;
                rightAllocVal.Text = Fmt.Peso(pb.Allocated);
                rightDisbVal.Text = Fmt.Peso(pb.Disbursed);
                rightFundVal.Text = Fmt.Peso(pb.FundBalance);
                rightCommVal.Text = Fmt.Peso(pb.Committed);
                rightAvailVal.Text = Fmt.Peso(pb.Available);
                decimal afterVal = pb.Available - val;
                rightAfterVal.Text = Fmt.Peso(afterVal);
                rightAfterVal.Foreground = afterVal < 0 ? Ui.Br("BrushDanger") : Ui.Br("BrushForest");

                decimal usedPlusCommitted = pb.Disbursed + pb.Committed + Math.Max(0m, val);
                double pct = pb.Allocated > 0 ? Math.Min(100.0, Math.Max(0.0, (double)(usedPlusCommitted / pb.Allocated * 100m))) : 0.0;
                utilBar.Value = pct;
                utilBar.Foreground = pct >= 90 ? Ui.Br("BrushWarning") : Ui.Br("BrushEmerald");
                utilLbl.Text = $"{pct:0.#}% of allocated budget utilized or committed{(val > 0 ? " (including this draft)" : "")}";

                if (loadedProgId != pb.Program.ProgramID)
                {
                    loadedProgId = pb.Program.ProgramID;
                    try { recentProgGrid.ItemsSource = ExpenseService.List(programId: loadedProgId).Take(5).ToList(); }
                    catch { recentProgGrid.ItemsSource = Array.Empty<ExpenseService.RequestRow>(); }
                }

                if (val > pb.Available)
                {
                    alertHost.Children.Add(Analytics.InsightBanner("Insufficient Funds",
                        $"Requested amount exceeds Available Balance ({Fmt.Peso(pb.Available)}). Reduce the amount or request additional allocation.", warn: true));
                }
            }
            else
            {
                balLbl.Text = "No assigned active programs found.";
                rightProgCode.Text = "-";
                rightProgTitle.Text = "No Program Selected";
                utilBar.Value = 0;
                utilLbl.Text = "No utilization data available.";
                recentProgGrid.ItemsSource = Array.Empty<ExpenseService.RequestRow>();
            }

            if (org.ApprovalThreshold > 0 && val > org.ApprovalThreshold)
            {
                alertHost.Children.Add(Analytics.InsightBanner("Dual Approval Required",
                    $"This request needs 2 approvals (amount exceeds {Fmt.Peso(org.ApprovalThreshold)} threshold).", warn: true));
                approvalPill.Background = Ui.Br("BrushGoldSoft");
                approvalPillTxt.Foreground = Ui.Br("BrushWarning");
                approvalPillTxt.Text = $"Approval Path: Dual Sign-Off (exceeds {Fmt.Peso(org.ApprovalThreshold)} threshold)";
            }
            else
            {
                approvalPill.Background = Ui.Br("BrushMint");
                approvalPillTxt.Foreground = Ui.Br("BrushForest");
                approvalPillTxt.Text = org.ApprovalThreshold > 0
                    ? $"Approval Path: Single Approver (within {Fmt.Peso(org.ApprovalThreshold)} limit)"
                    : "Approval Path: Single Approver";
            }

            if (progCb.SelectedItem is ProgramBalance pb2 && catCb.SelectedItem is ExpenseCategory cat2 && val > 0)
            {
                try
                {
                    foreach (var al in SmartService.DetectRequestAnomalies(pb2.Program.ProgramID, cat2.CategoryID, val))
                        alertHost.Children.Add(Analytics.InsightBanner(al.Title, al.Message, al.Severity == "Warn"));
                }
                catch { }
            }
        }
        var purposeTxt = new TextBox
        {
            Style = (Style)Application.Current.FindResource("ModernTextBox"),
            Text = hasLocalDraft ? savedLocalDraft!.Purpose : "",
            Height = 86,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalContentAlignment = VerticalAlignment.Top,
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 0, 0, 8)
        };

        void RefreshAttachmentAndDraft(bool saveDraftFile = false)
        {
            bool hasAtt = !string.IsNullOrWhiteSpace(attachedName) && !string.IsNullOrWhiteSpace(attachedPath);
            attNameLbl.Text = hasAtt ? attachedName : "No supporting document attached";
            attNameLbl.Foreground = Ui.Br(hasAtt ? "BrushForest" : "BrushMutedText");
            btnViewAtt.Visibility = hasAtt ? Visibility.Visible : Visibility.Collapsed;
            btnClearAtt.Visibility = hasAtt ? Visibility.Visible : Visibility.Collapsed;

            bool hasProg = progCb.SelectedItem is ProgramBalance;
            bool hasCat = catCb.SelectedItem is ExpenseCategory;
            decimal.TryParse(amtTxt.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsedAmt);
            bool validBal = progCb.SelectedItem is ProgramBalance pbCheck && parsedAmt > 0 && parsedAmt <= pbCheck.Available;
            bool purposeOk = purposeTxt.Text.Trim().Length >= 5;

            assistantTxt.Text =
                $"{(hasProg ? "[OK]" : "[--]")} Program assigned   •   " +
                $"{(hasCat ? "[OK]" : "[--]")} Category chosen   •   " +
                $"{(validBal ? "[OK]" : "[--]")} Within available balance   •   " +
                $"{(purposeOk ? "[OK]" : "[--]")} Purpose details\n" +
                $"Supporting document: {(hasAtt ? attachedName : "None attached (optional)")}";

            btnSubmit.IsEnabled = hasProg && hasCat && validBal;

            if (saveDraftFile)
            {
                RequestDraftStore.Save(Session.UserID, new RequestDraftStore.LocalDraft(
                    (progCb.SelectedItem as ProgramBalance)?.Program.ProgramID ?? 0,
                    (catCb.SelectedItem as ExpenseCategory)?.CategoryID ?? 0,
                    amtTxt.Text.Trim(),
                    purposeTxt.Text,
                    attachedName,
                    attachedPath,
                    DateTime.Now));
            }
        }

        btnClearAtt.Click += (_, _) => RefreshAttachmentAndDraft(saveDraftFile: true);
        btnPickAtt.Click += (_, _) => RefreshAttachmentAndDraft(saveDraftFile: true);
        progCb.SelectionChanged += (_, _) => { RefreshLive(); RefreshAttachmentAndDraft(saveDraftFile: true); };
        catCb.SelectionChanged += (_, _) => { RefreshLive(); RefreshAttachmentAndDraft(saveDraftFile: true); };
        amtTxt.TextChanged += (_, _) => { RefreshLive(); RefreshAttachmentAndDraft(saveDraftFile: true); };
        purposeTxt.TextChanged += (_, _) => RefreshAttachmentAndDraft(saveDraftFile: true);

        var tplBar = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        tplBar.Children.Add(new TextBlock { Text = "Quick Purpose Templates:", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Ui.Br("BrushMutedText"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 4) });
        void AddTemplateChip(string label, string text)
        {
            tplBar.Children.Add(Ui.Btn(label, (_, _) =>
            {
                string progLabel = (progCb.SelectedItem as ProgramBalance)?.Program.ProgramName ?? "program operations";
                purposeTxt.Text = text.Replace("{prog}", progLabel);
            }, "OutlineButton", new Thickness(0, 0, 6, 4)));
        }
        AddTemplateChip("Field Beneficiary Aid", "Direct beneficiary aid and relief distribution for {prog}.");
        AddTemplateChip("Supplies & Materials", "Procurement of program supplies and materials for {prog}.");
        AddTemplateChip("Transport & Logistics", "Field transport, fuel, and delivery logistics supporting {prog}.");
        AddTemplateChip("Community Training", "Venue, learning kits, and facilitator logistics for {prog} training session.");
        tplBar.Children.Add(Ui.Btn("Match Category", (_, _) =>
        {
            string catLabel = (catCb.SelectedItem as ExpenseCategory)?.CategoryName ?? "Program Expense";
            string progLabel = (progCb.SelectedItem as ProgramBalance)?.Program.ProgramName ?? "assigned program";
            purposeTxt.Text = $"{catLabel} disbursement for scheduled activities under {progLabel}.";
        }, "SecondaryButton", new Thickness(0, 0, 0, 4)));

        form.Children.Add(purposeTxt);
        form.Children.Add(tplBar);

        btnSubmit.Click += (_, _) =>
        {
            try
            {
                if (progCb.SelectedItem is not ProgramBalance pb) throw new BusinessException("No assigned active program is selected.");
                if (catCb.SelectedItem is not ExpenseCategory cat) throw new BusinessException("Please select an expense category.");
                if (!decimal.TryParse(amtTxt.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var amt))
                    throw new BusinessException("Please enter a valid numeric amount.");

                var created = ExpenseService.Submit(pb.Program.ProgramID, cat.CategoryID, amt, purposeTxt.Text, attachedName, attachedPath);
                RequestDraftStore.Clear(Session.UserID);
                Ui.Toast($"Request {created.RequestNo} ({Fmt.Peso(created.Amount)}) submitted.");
                navigate("My Requests");
            }
            catch (Exception ex)
            {
                Ui.Warn(Ui.FriendlyError(ex));
            }
        };

        var btns = new StackPanel { Orientation = Orientation.Horizontal };
        btns.Children.Add(btnSubmit);
        btns.Children.Add(Ui.Btn("Save as Draft", (_, _) =>
        {
            try
            {
                if (progCb.SelectedItem is not ProgramBalance pb) throw new BusinessException("No assigned active program is selected.");
                if (catCb.SelectedItem is not ExpenseCategory cat) throw new BusinessException("Please select an expense category.");
                decimal.TryParse(amtTxt.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var amt);

                var saved = ExpenseService.SaveDraft(null, pb.Program.ProgramID, cat.CategoryID, amt, purposeTxt.Text, attachedName, attachedPath);
                RequestDraftStore.Clear(Session.UserID);
                Ui.Toast($"Draft {saved.RequestNo} saved to My Requests.");
                navigate("My Requests");
            }
            catch (Exception ex)
            {
                Ui.Warn(Ui.FriendlyError(ex));
            }
        }, "SecondaryButton", new Thickness(0, 0, 8, 0)));
        btns.Children.Add(Ui.Btn("Clear", (_, _) =>
        {
            amtTxt.Text = "";
            purposeTxt.Text = "";
            attachedName = null;
            attachedPath = null;
            RequestDraftStore.Clear(Session.UserID);
            RefreshLive();
            RefreshAttachmentAndDraft(saveDraftFile: false);
        }, "OutlineButton"));
        form.Children.Add(btns);

        rootGrid.Children.Add(Ui.Card(form, new Thickness(0)));

        // Right Column: Live Program Fund Snapshot Card
        var rightCardContent = new StackPanel();
        rightCardContent.Children.Add(Ui.SectionTitle("Program Fund Snapshot"));
        var codeBadge = new Border { Background = Ui.Br("BrushMint"), CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 3, 8, 3), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 4), Child = rightProgCode };
        rightCardContent.Children.Add(codeBadge);
        rightCardContent.Children.Add(rightProgTitle);

        void AddMetricRow(string caption, TextBlock valueCtrl)
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, 5) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(new TextBlock { Text = caption, FontSize = 12, Foreground = Ui.Br("BrushMutedText") });
            Grid.SetColumn(valueCtrl, 1);
            g.Children.Add(valueCtrl);
            rightCardContent.Children.Add(g);
        }
        AddMetricRow("Allocated Budget", rightAllocVal);
        AddMetricRow("Already Disbursed", rightDisbVal);
        AddMetricRow("Fund Balance", rightFundVal);
        AddMetricRow("Committed (Approved)", rightCommVal);
        AddMetricRow("Available Balance", rightAvailVal);
        AddMetricRow("Projected After Request", rightAfterVal);

        rightCardContent.Children.Add(new TextBlock { Text = "Budget Utilization", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Ui.Br("BrushDeepest"), Margin = new Thickness(0, 6, 0, 0) });
        rightCardContent.Children.Add(utilBar);
        rightCardContent.Children.Add(utilLbl);
        rightCardContent.Children.Add(approvalPill);
        rightCardContent.Children.Add(Ui.SectionTitle("Recent Requests on Program"));
        rightCardContent.Children.Add(recentProgGrid);

        var rightCard = Ui.Card(rightCardContent, new Thickness(0));
        Grid.SetColumn(rightCard, 2);
        rootGrid.Children.Add(rightCard);

        RefreshLive();
        RefreshAttachmentAndDraft(saveDraftFile: false);
        return rootGrid;
    }

    public static UIElement BuildMyRequests(string? filterHint = null)
    {
        var sp = new StackPanel();
        var pg = new PaginatedGrid<ExpenseService.RequestRow>(375, 10);
        pg.Grid.Columns.Add(Ui.Col("Request No.", "RequestNo", 110));
        pg.Grid.Columns.Add(Ui.Col("Date", "DateText", 100));
        pg.Grid.Columns.Add(Ui.FlexCol("Program", "ProgramName", 1.1));
        pg.Grid.Columns.Add(Ui.Col("Category", "CategoryName", 105));
        pg.Grid.Columns.Add(Ui.Col("Amount", "AmountText", 110, true));
        pg.Grid.Columns.Add(Ui.Col("Step", "ApprovalProgress", 64));
        pg.Grid.Columns.Add(Ui.Col("SLA", "SlaText", 88));
        pg.Grid.Columns.Add(Ui.Col("Doc", "AttachmentName", 95));
        pg.Grid.Columns.Add(Ui.StatusCol("Status", "Status", 130));
        pg.Grid.Columns.Add(Ui.Col("Voucher No.", "VoucherNo", 100));

        var txtSearch = Ui.SearchBox("Search req no., program, purpose...", 220);
        var cbStatus = new ComboBox { Style = (Style)Application.Current.FindResource("ModernComboBox"), Width = 175 };
        string[] statuses = ["All", "Draft", "Pending", "Partially Approved", "Returned", "Approved", "Rejected", "Disbursed", "Cancelled"];
        foreach (var s in statuses) cbStatus.Items.Add(s);
        cbStatus.SelectedItem = !string.IsNullOrEmpty(filterHint) && cbStatus.Items.Contains(filterHint) ? filterHint : "All";

        var chips = new FilterChipsBar();
        bool syncing = false;

        void Load()
        {
            var all = ExpenseService.List(onlyMine: true, search: txtSearch.Text);
            var st = cbStatus.SelectedItem?.ToString() ?? "All";
            if (!syncing)
            {
                chips.SetChips([
                    ("All", "All", all.Count),
                    ("Draft", "Draft", all.Count(r => r.Status == "Draft")),
                    ("Pending", "Pending", all.Count(r => r.Status == "Pending")),
                    ("Partially Approved", "Partial", all.Count(r => r.Status == "Partially Approved")),
                    ("Returned", "Returned", all.Count(r => r.Status == "Returned")),
                    ("Approved", "Approved", all.Count(r => r.Status == "Approved")),
                    ("Rejected", "Rejected", all.Count(r => r.Status == "Rejected")),
                    ("Disbursed", "Disbursed", all.Count(r => r.Status == "Disbursed")),
                    ("Cancelled", "Cancelled", all.Count(r => r.Status == "Cancelled"))
                ], st);
            }

            var filtered = st == "All" ? all : all.Where(r => r.Status == st).ToList();
            pg.SetItems(filtered);
        }

        chips.SelectionChanged += key =>
        {
            syncing = true;
            cbStatus.SelectedItem = key;
            syncing = false;
            Load();
        };

        void Resubmit(ExpenseService.RequestRow r)
        {
            if (r.Status != "Rejected") { Ui.Warn("Resubmit as New is designed for Rejected requests (or edit a Returned/Draft request directly)."); return; }
            if (new ExpenseRequestDialog(null, r.ProgramID, r.CategoryID, r.Amount, r.Purpose).ShowDialog() == true)
            { Load(); Ui.Toast("Revised request submitted."); }
        }

        pg.SetRowHover(r => HoverPanel($"{r.RequestNo} — {r.AmountText}",
            ("Program", $"{r.ProgramCode} — {r.ProgramName}"),
            ("Category", r.CategoryName),
            ("Date & SLA", $"{r.DateText} • {r.SlaText}"),
            ("Status & Step", $"{r.Status} ({r.ApprovalProgress})"),
            ("Supporting Doc", r.HasAttachment ? r.AttachmentName! : "None"),
            ("Purpose", r.Purpose),
            ("Revision Notes", r.IsReturned && !string.IsNullOrEmpty(r.RevisionNotes) ? r.RevisionNotes : ""),
            ("Step 1 Remarks", string.IsNullOrEmpty(r.Step1Approver) ? "" : $"{r.Step1Display}: {(string.IsNullOrEmpty(r.Step1Remarks) ? "Approved" : r.Step1Remarks)}"),
            ("Step 2 Remarks", string.IsNullOrEmpty(r.Step2Approver) ? "" : $"{r.Step2Approver}: {(string.IsNullOrEmpty(r.Step2Remarks) ? "Decided" : r.Step2Remarks)}"),
            ("Voucher No.", r.VoucherNo),
            ("Storage", r.StorageText)));

        pg.SetRowContextMenu(r =>
        {
            var cm = new ContextMenu();
            cm.Items.Add(CtxItem("View Details", () => new RequestDetailsDialog(r, () => { Load(); Ui.Toast($"Updated {r.RequestNo}."); }).ShowDialog()));
            if (r.CanEditOrCancel || r.CanSubmitDraft)
            {
                cm.Items.Add(CtxItem(r.CanSubmitDraft ? "Edit / Submit Draft" : "Edit Pending", () => { if (new ExpenseRequestDialog(r).ShowDialog() == true) { Load(); Ui.Toast($"Updated {r.RequestNo}."); } }));
                cm.Items.Add(CtxItem("Cancel Request", () =>
                {
                    if (new ReasonPromptDialog($"Cancel Request {r.RequestNo}", "Cancel this expense request.", "Cancel Request",
                        reason => ExpenseService.CancelPending(r.RequestID, reason)).ShowDialog() == true)
                    { Load(); Ui.Toast($"Cancelled {r.RequestNo}."); }
                }));
            }
            if (r.Status == "Rejected") cm.Items.Add(CtxItem("Resubmit as New Request", () => Resubmit(r)));
            return cm;
        });

        pg.SetEmptyState("No Matching Requests", "Submit an expense request or adjust your status filter.", "+ Submit Request",
            () => { if (new ExpenseRequestDialog().ShowDialog() == true) { Load(); Ui.Toast("Expense request submitted."); } });

        Load();
        txtSearch.TextChanged += (_, _) => Load();
        cbStatus.SelectionChanged += (_, _) => { if (!syncing) Load(); };
        pg.Grid.MouseDoubleClick += (_, _) =>
        {
            if (pg.Grid.SelectedItem is ExpenseService.RequestRow r)
                new RequestDetailsDialog(r, () => { Load(); Ui.Toast($"Updated {r.RequestNo}."); }).ShowDialog();
        };

        var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        bar.Children.Add(Ui.Labeled("Search", txtSearch));
        bar.Children.Add(Ui.Labeled("Status", cbStatus));
        bar.Children.Add(Ui.Btn("+ Submit Request", (_, _) => { if (new ExpenseRequestDialog().ShowDialog() == true) { Load(); Ui.Toast("Expense request submitted."); } }, "PrimaryButton", new Thickness(0, 19, 8, 4)));
        bar.Children.Add(Ui.Btn("View Details", (_, _) =>
        {
            if (pg.Grid.SelectedItem is not ExpenseService.RequestRow r) { Ui.Warn("Select a request first."); return; }
            new RequestDetailsDialog(r, () => { Load(); Ui.Toast($"Updated {r.RequestNo}."); }).ShowDialog();
        }, "OutlineButton", new Thickness(0, 19, 8, 4)));
        bar.Children.Add(Ui.Btn("Edit / Revise", (_, _) =>
        {
            if (pg.Grid.SelectedItem is not ExpenseService.RequestRow r) { Ui.Warn("Select a request first."); return; }
            if (!r.CanEditOrCancel && !r.CanSubmitDraft) { Ui.Warn("Only Draft, Pending, or Returned requests can be edited."); return; }
            if (new ExpenseRequestDialog(r).ShowDialog() == true) { Load(); Ui.Toast($"Updated {r.RequestNo}."); }
        }, "SecondaryButton", new Thickness(0, 19, 8, 4)));
        bar.Children.Add(Ui.Btn("Resubmit as New", (_, _) =>
        {
            if (pg.Grid.SelectedItem is not ExpenseService.RequestRow r) { Ui.Warn("Select a Rejected request first."); return; }
            Resubmit(r);
        }, "OutlineButton", new Thickness(0, 19, 8, 4)));
        bar.Children.Add(Ui.Btn("Cancel Request", (_, _) =>
        {
            if (pg.Grid.SelectedItem is not ExpenseService.RequestRow r) { Ui.Warn("Select a request first."); return; }
            if (!r.CanEditOrCancel && !r.CanSubmitDraft) { Ui.Warn("Only Draft, Pending, or Returned requests can be cancelled."); return; }
            if (new ReasonPromptDialog($"Cancel Request {r.RequestNo}",
                "Cancel this expense request.", "Cancel Request",
                reason => ExpenseService.CancelPending(r.RequestID, reason)).ShowDialog() == true)
            { Load(); Ui.Toast($"Cancelled {r.RequestNo}."); }
        }, "DangerButton", new Thickness(0, 19, 0, 4)));

        var card = new StackPanel();
        card.Children.Add(bar);
        card.Children.Add(chips);
        card.Children.Add(pg);
        sp.Children.Add(Ui.Card(card));
        return sp;
    }

    public static UIElement BuildCoordinatorLiquidations()
    {
        var sp = new StackPanel();
        var eligiblePg = new PaginatedGrid<ExpenseService.RequestRow>(195, 8);
        eligiblePg.Grid.Columns.Add(Ui.Col("Request No.", "RequestNo", 112));
        eligiblePg.Grid.Columns.Add(Ui.Col("Date", "DateText", 98));
        eligiblePg.Grid.Columns.Add(Ui.FlexCol("Program", "ProgramName", 1.1));
        eligiblePg.Grid.Columns.Add(Ui.Col("Category", "CategoryName", 115));
        eligiblePg.Grid.Columns.Add(Ui.Col("Disbursed", "DisbursedAmountText", 115, true));
        eligiblePg.Grid.Columns.Add(Ui.StatusCol("Status", "Status", 132));
        eligiblePg.SetEmptyState("No Disbursed Requests Ready", "Once your approved expense request receives cash disbursement, submit its liquidation here.");

        var myLiqPg = new PaginatedGrid<LiquidationService.LiquidationRow>(225, 10);
        myLiqPg.Grid.Columns.Add(Ui.Col("Liq No.", "LiquidationNo", 110));
        myLiqPg.Grid.Columns.Add(Ui.Col("Date", "DateText", 98));
        myLiqPg.Grid.Columns.Add(Ui.Col("Request No.", "RequestNo", 110));
        myLiqPg.Grid.Columns.Add(Ui.FlexCol("Program", "ProgramName", 1.1));
        myLiqPg.Grid.Columns.Add(Ui.Col("Disbursed", "DisbursedText", 108, true));
        myLiqPg.Grid.Columns.Add(Ui.Col("Spent", "ActualText", 108, true));
        myLiqPg.Grid.Columns.Add(Ui.Col("Unused", "UnusedText", 105, true));
        myLiqPg.Grid.Columns.Add(Ui.StatusCol("Status", "Status", 145));
        myLiqPg.Grid.Columns.Add(Ui.FlexCol("Reviewer Remarks", "ReviewerRemarks", 1.1));
        myLiqPg.SetEmptyState("No Liquidations Submitted Yet", "Submit an expense liquidation from your disbursed requests above.");

        var ctrl = new LiquidationController();
        void Load()
        {
            SafeRun(() =>
            {
                var elig = ctrl.EligibleRequests();
                eligiblePg.SetItems(elig.Ok && elig.Data != null ? elig.Data : []);
                var mine = ctrl.List(onlyMine: true);
                myLiqPg.SetItems(mine.Ok && mine.Data != null ? mine.Data : []);
            });
        }

        void OpenSubmitForRequest(ExpenseService.RequestRow req)
        {
            if (new LiquidationDialog(req).ShowDialog() == true)
            {
                Load();
                Ui.Toast($"Liquidation updated for {req.RequestNo}.");
            }
        }

        eligiblePg.Grid.MouseDoubleClick += (_, _) => { if (eligiblePg.Grid.SelectedItem is ExpenseService.RequestRow r) OpenSubmitForRequest(r); };
        myLiqPg.Grid.MouseDoubleClick += (_, _) =>
        {
            if (myLiqPg.Grid.SelectedItem is not LiquidationService.LiquidationRow l) return;
            if (!l.CanEditOrSubmit)
            {
                Ui.Info($"Liquidation {l.LiquidationNo} ({l.Status})\nActual Spent: {l.ActualText} of {l.DisbursedText}\nUnused: {l.UnusedText} ({l.ReturnMethod})\nSummary: {l.ExpenseBreakdown}", "Liquidation Record");
                return;
            }
            var req = ExpenseService.List(onlyMine: true).FirstOrDefault(x => x.RequestID == l.RequestID);
            if (req != null && new LiquidationDialog(req, l).ShowDialog() == true)
            {
                Load();
                Ui.Toast($"Resubmitted liquidation {l.LiquidationNo}.");
            }
        };

        Load();

        var topCard = new StackPanel();
        var topBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        topBar.Children.Add(Ui.SectionTitle("Disbursed Requests Ready to Liquidate"));
        topBar.Children.Add(Ui.Btn("Submit / Draft Liquidation", (_, _) =>
        {
            if (eligiblePg.Grid.SelectedItem is not ExpenseService.RequestRow r) { Ui.Warn("Select a disbursed request first."); return; }
            OpenSubmitForRequest(r);
        }, "PrimaryButton", new Thickness(16, -4, 0, 4)));
        topCard.Children.Add(topBar);
        topCard.Children.Add(eligiblePg);
        sp.Children.Add(Ui.Card(topCard));

        var botCard = new StackPanel();
        var botBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        botBar.Children.Add(Ui.SectionTitle("My Liquidation Submissions"));
        botBar.Children.Add(Ui.Btn("Edit / Resubmit Selected", (_, _) =>
        {
            if (myLiqPg.Grid.SelectedItem is not LiquidationService.LiquidationRow l) { Ui.Warn("Select a liquidation row first."); return; }
            if (!l.CanEditOrSubmit) { Ui.Warn("Only Draft or Returned for Revision liquidations can be edited."); return; }
            var req = ExpenseService.List(onlyMine: true).FirstOrDefault(x => x.RequestID == l.RequestID);
            if (req != null && new LiquidationDialog(req, l).ShowDialog() == true) { Load(); Ui.Toast($"Updated liquidation {l.LiquidationNo}."); }
        }, "SecondaryButton", new Thickness(16, -4, 0, 4)));
        botCard.Children.Add(botBar);
        botCard.Children.Add(myLiqPg);
        sp.Children.Add(Ui.Card(botCard));
        return sp;
    }
}
