using Microsoft.EntityFrameworkCore;
using Microsoft.Win32;
using NDFMS.Controllers;
using NDFMS.Data;
using NDFMS.Models;
using NDFMS.Services;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace NDFMS.Views;

public static class AdminViews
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
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(108) });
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

    public static UIElement BuildDashboard(Action<string> navigate, Action<string, string?>? navigateFiltered = null)
    {
        var sp = new StackPanel();

        if (Session.RoleID == Roles.SuperAdmin)
        {
            var orgs = OrgService.ListSummary();
            var admins = UserService.List();
            var audits = AdminService.AuditLogs(take: 100);
            var activeOrgs = orgs.Count(o => o.Status == "Active");
            var lockedAdmins = admins.Count(u => u.IsLocked);
            int pendingSync = SyncService.PendingCount();

            var pal = Ui.ChartPalette();
            sp.Children.Add(Ui.KpiRow(
                Ui.KpiCard("Organizations", orgs.Count.ToString(), $"{activeOrgs} Active • {orgs.Count - activeOrgs} Inactive",
                    darkAccent: true, formulaTip: "Total partner NGO organizations registered across the platform.",
                    onClick: () => navigate("Organizations")),
                Ui.KpiCard("Administrators", admins.Count.ToString(), $"{admins.Count(u => u.IsActive)} Active • {lockedAdmins} Locked",
                    formulaTip: "Organization Administrators managing staff and thresholds.",
                    onClick: () => { if (navigateFiltered != null) navigateFiltered("Administrators", lockedAdmins > 0 ? "Locked" : null); else navigate("Administrators"); },
                    accentStripe: lockedAdmins > 0 ? Ui.Br("BrushCoral") : pal[1]),
                Ui.KpiCard("Open Requests", orgs.Sum(o => o.OpenRequests).ToString(), "Pending / awaiting disbursement",
                    formulaTip: "Combined Pending, Partially Approved, and Approved requests across all NGOs.",
                    accentStripe: pal[2]),
                Ui.KpiCard("Sync Queue", pendingSync.ToString(), pendingSync == 0 ? "All records synchronized" : "Update(s) ready to sync",
                    formulaTip: "Records modified locally waiting to synchronize with the central database.",
                    onClick: () => navigate("Sync"),
                    accentStripe: pal[3])
            ));

            sp.Children.Add(Analytics.InsightBanner("Platform Digest", SmartService.GetExecutiveDigest()));

            var healthRes = new AdminController().GetPlatformHealth();
            if (healthRes.Ok && healthRes.Data != null)
            {
                var ph = healthRes.Data;
                sp.Children.Add(Analytics.InsightBanner(
                    $"Platform Health — Schema v{ph.SchemaVersion} (App {ph.AppVersion})",
                    $"Cloud Server: {(ph.CloudConnected ? "Connected" : "Offline")}  •  Pending Queue Ops: {ph.PendingSyncCount}  •  Failed Sync Orgs: {ph.FailedSyncOrgs}  •  Conflicts: {ph.UnresolvedConflicts}  •  Last Backup: {ph.LastBackupText}",
                    warn: ph.FailedSyncOrgs > 0 || ph.FailedBackups > 0 || ph.UnresolvedConflicts > 0,
                    onClick: () => navigate("Sync")));
            }

            var sec = AdminService.SuspiciousSecuritySummary(7);
            if (lockedAdmins > 0 || sec.FailedLogins7d > 0)
            {
                sp.Children.Add(Analytics.InsightBanner("Security Attention Needed — Click to Review",
                    $"{lockedAdmins} locked administrator account(s) • {sec.FailedLogins7d} failed login attempt(s) in the last 7 days. Click to inspect Failed Login audit logs.",
                    warn: true, onClick: () =>
                    {
                        if (lockedAdmins > 0 && navigateFiltered != null) navigateFiltered("Administrators", "Locked");
                        else if (navigateFiltered != null) navigateFiltered("Audit Logs", "FailedLogins");
                        else navigate("Audit Logs");
                    }));
            }

            var quick = new WrapPanel { Margin = new Thickness(0, 0, 0, 14) };
            quick.Children.Add(Ui.Btn("+ Add Organization", (_, _) => { if (new OrganizationDialog().ShowDialog() == true) navigate("Dashboard"); }, "PrimaryButton", new Thickness(0, 0, 8, 6)));
            quick.Children.Add(Ui.Btn("Manage Administrators", (_, _) => navigate("Administrators"), "SecondaryButton", new Thickness(0, 0, 8, 6)));
            quick.Children.Add(Ui.Btn("Team Permissions", (_, _) => new RolePermissionsDialog().ShowDialog(), "OutlineButton", new Thickness(0, 0, 8, 6)));
            quick.Children.Add(Ui.Btn("Verify Document Seal", (_, _) => new VerifyDocumentDialog().ShowDialog(), "OutlineButton", new Thickness(0, 0, 8, 6)));
            quick.Children.Add(Ui.Btn("Sync Now", async (_, _) =>
            {
                try
                {
                    SyncService.SyncOutcome? res = null;
                    await Ui.RunBusyAsync("Synchronizing...", () => Task.Run(() => res = SyncService.SyncNow()));
                    if (res != null) Ui.Toast(res.Success ? "Synchronization completed." : res.Message, !res.Success);
                    navigate("Dashboard");
                }
                catch (Exception ex) { Ui.Warn(Ui.FriendlyError(ex)); }
            }, "OutlineButton", new Thickness(0, 0, 8, 6)));
            sp.Children.Add(quick);

            var charts = new Grid { Margin = new Thickness(0, 0, 0, 14) };
            charts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.25, GridUnitType.Star) });
            charts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            charts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var daySeries = Enumerable.Range(0, 7)
                .Select(offset => DateTime.Today.AddDays(offset - 6))
                .Select((d, i) =>
                {
                    int cnt = audits.Count(a => a.LogDate.Date == d);
                    return new Analytics.ChartItem(d.ToString("MMM dd"), cnt, $"{cnt}", pal[i % pal.Length]);
                }).ToList();
            charts.Children.Add(Analytics.ColumnChartCard("7-Day Platform Activity", "Daily recorded events across all partner NGOs", daySeries));

            string activePct = orgs.Count > 0 ? $"{Math.Round(activeOrgs * 100m / orgs.Count):0}%" : "0%";
            var orgStatusChart = Analytics.DonutChartCard("Partner NGO Status", "Active vs inactive organizations",
            [
                new Analytics.ChartItem("Active NGOs", activeOrgs, activeOrgs.ToString(), pal[0]),
                new Analytics.ChartItem("Inactive NGOs", orgs.Count - activeOrgs, (orgs.Count - activeOrgs).ToString(), pal[4])
            ], activePct, "Active Rate");
            Grid.SetColumn(orgStatusChart, 2);
            charts.Children.Add(orgStatusChart);
            sp.Children.Add(charts);

            var pg = new PaginatedGrid<AdminService.AuditRow>(250, 10);
            pg.Grid.Columns.Add(Ui.Col("Date", "DateText", 160));
            pg.Grid.Columns.Add(Ui.Col("Organization", "Org", 160));
            pg.Grid.Columns.Add(Ui.Col("User", "User", 140));
            pg.Grid.Columns.Add(Ui.StatusCol("Action", "Action", 110));
            pg.Grid.Columns.Add(Ui.FlexCol("Details", "Details", 1));
            pg.SetRowHover(a => HoverPanel($"{a.Action} — {a.TableName}",
                ("Timestamp", a.DateText),
                ("Organization", a.Org),
                ("User", a.User),
                ("Details", a.Details)));
            pg.SetEmptyState("No Activity Recorded", "System actions and updates will appear here once recorded.");
            pg.SetItems(audits);

            var card = new StackPanel();
            card.Children.Add(Ui.SectionTitle("Recent System Activity"));
            card.Children.Add(pg);
            sp.Children.Add(Ui.Card(card));
            return sp;
        }
        else
        {
            var users = UserService.List();
            var org = AdminService.MyOrg();
            var audits = AdminService.AuditLogs(take: 100);
            var bottleneck = SmartService.GetBottleneckStats();
            var lockedCount = users.Count(u => u.IsLocked);
            var pendingStaff = UserService.PendingStaffApprovalCount();

            var pal = Ui.ChartPalette();
            sp.Children.Add(Ui.KpiRow(
                Ui.KpiCard("Active Staff", users.Count(u => u.IsActive).ToString(), $"{users.Count} total staff accounts",
                    darkAccent: true, formulaTip: "Staff accounts with Active login status in your organization.",
                    onClick: () => navigate("Users")),
                Ui.KpiCard("Locked / Pending Staff", $"{lockedCount + pendingStaff}",
                    lockedCount > 0 || pendingStaff > 0 ? $"{lockedCount} Locked • {pendingStaff} Pending activation" : "No accounts need attention",
                    formulaTip: "Accounts locked after failed login attempts or awaiting Administrator activation after self-registration.",
                    accentStripe: lockedCount > 0 ? Ui.Br("BrushCoral") : pal[2],
                    onClick: () =>
                    {
                        if (navigateFiltered != null)
                            navigateFiltered("Users", lockedCount > 0 ? "Locked" : pendingStaff > 0 ? "Inactive" : null);
                        else
                            navigate("Users");
                    }),
                Ui.KpiCard("Approval Threshold", Fmt.Peso(org.ApprovalThreshold),
                    org.ApprovalThreshold > 0 ? "Requires 2 approvals above limit" : "Single approval active",
                    formulaTip: "Expense requests above this amount require approval from two separate Approving Officers.",
                    accentStripe: pal[1],
                    onClick: () => navigate("Approval Threshold")),
                Ui.KpiCard("Approval Turnaround", bottleneck.AvgApprovalDays > 0 ? $"{bottleneck.AvgApprovalDays:0.#} day(s)" : "No completed data",
                    bottleneck.OverdueCount > 0 ? $"{bottleneck.OverdueCount} overdue request(s) (>3d)" : $"{bottleneck.TotalWaiting} request(s) currently waiting",
                    formulaTip: "Average days between request submission and decision for completed requests.",
                    accentStripe: bottleneck.OverdueCount > 0 ? Ui.Br("BrushGold") : pal[3])
            ));

            sp.Children.Add(Analytics.InsightBanner("Organization Digest", SmartService.GetExecutiveDigest()));

            var sec = AdminService.SuspiciousSecuritySummary(7);
            if (lockedCount > 0)
            {
                sp.Children.Add(Analytics.InsightBanner("Account Lockout Alert — Click to Review",
                    $"{lockedCount} user account(s) are locked. Click here to jump directly to Locked accounts.",
                    warn: true, onClick: () => navigateFiltered?.Invoke("Users", "Locked")));
            }

            if (sec.FailedLogins7d > 0)
            {
                sp.Children.Add(Analytics.InsightBanner("Failed Login Activity (Last 7 Days)",
                    $"{sec.FailedLogins7d} failed login attempt(s) logged in your organization. Click to review failed login audit entries.",
                    warn: sec.FailedLogins7d >= 3, onClick: () =>
                    {
                        if (navigateFiltered != null) navigateFiltered("Audit Logs", "FailedLogins");
                        else navigate("Audit Logs");
                    }));
            }

            if (pendingStaff > 0)
            {
                sp.Children.Add(Analytics.InsightBanner("Pending Staff Sign-Ups — Click to Activate",
                    $"{pendingStaff} self-registered staff account(s) are Inactive and awaiting Administrator review. Click to view.",
                    warn: true, onClick: () => navigateFiltered?.Invoke("Users", "Inactive")));
            }

            var quick = new WrapPanel { Margin = new Thickness(0, 0, 0, 14) };
            quick.Children.Add(Ui.Btn("+ Add Staff", (_, _) => { if (new UserDialog().ShowDialog() == true) navigate("Dashboard"); }, "PrimaryButton", new Thickness(0, 0, 8, 6)));
            quick.Children.Add(Ui.Btn("Organization Profile", (_, _) => { if (new OrgProfileDialog().ShowDialog() == true) { Ui.Toast("Organization profile updated."); navigate("Dashboard"); } }, "SecondaryButton", new Thickness(0, 0, 8, 6)));
            quick.Children.Add(Ui.Btn("Assign Coordinator", (_, _) => navigate("Assign Coordinators"), "OutlineButton", new Thickness(0, 0, 8, 6)));
            quick.Children.Add(Ui.Btn("Approval Threshold", (_, _) => navigate("Approval Threshold"), "OutlineButton", new Thickness(0, 0, 8, 6)));
            quick.Children.Add(Ui.Btn("Team Permissions", (_, _) => new RolePermissionsDialog().ShowDialog(), "OutlineButton", new Thickness(0, 0, 8, 6)));
            quick.Children.Add(Ui.Btn("Verify Document Seal", (_, _) => new VerifyDocumentDialog().ShowDialog(), "OutlineButton", new Thickness(0, 0, 8, 6)));
            quick.Children.Add(Ui.Btn("Sync Now", async (_, _) =>
            {
                try
                {
                    SyncService.SyncOutcome? res = null;
                    await Ui.RunBusyAsync("Synchronizing...", () => Task.Run(() => res = SyncService.SyncNow()));
                    if (res != null) Ui.Toast(res.Success ? "Synchronization completed." : res.Message, !res.Success);
                    navigate("Dashboard");
                }
                catch (Exception ex) { Ui.Warn(Ui.FriendlyError(ex)); }
            }, "OutlineButton", new Thickness(0, 0, 8, 6)));
            sp.Children.Add(quick);

            var charts = new Grid { Margin = new Thickness(0, 0, 0, 14) };
            charts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            charts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            charts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });

            var byRole = users.GroupBy(u => u.RoleName)
                .Select((g, i) => new Analytics.ChartItem(g.Key, g.Count(), $"{g.Count()}", pal[i % pal.Length]))
                .ToList();
            charts.Children.Add(Analytics.DonutChartCard("Staff by Role", "Current team composition", byRole, $"{users.Count}", "Staff Accounts"));

            var byAction = audits.GroupBy(a => a.Action)
                .OrderByDescending(g => g.Count())
                .Take(5)
                .Select((g, i) => new Analytics.ChartItem(g.Key, g.Count(), g.Count().ToString(), pal[i % pal.Length]))
                .ToList();
            var actCard = Analytics.ColumnChartCard("Recent Audit Actions", "Frequency of latest organization events", byAction);
            Grid.SetColumn(actCard, 2);
            charts.Children.Add(actCard);
            sp.Children.Add(charts);

            var pg = new PaginatedGrid<AdminService.AuditRow>(250, 10);
            pg.Grid.Columns.Add(Ui.Col("Date", "DateText", 160));
            pg.Grid.Columns.Add(Ui.Col("User", "User", 150));
            pg.Grid.Columns.Add(Ui.StatusCol("Action", "Action", 110));
            pg.Grid.Columns.Add(Ui.Col("Module", "TableName", 130));
            pg.Grid.Columns.Add(Ui.FlexCol("Details", "Details", 1));
            pg.SetRowHover(a => HoverPanel($"{a.Action} — {a.TableName}",
                ("Timestamp", a.DateText),
                ("User", a.User),
                ("Details", a.Details)));
            pg.SetEmptyState("No Organization Activity", "User actions and financial activity will appear here.");
            pg.SetItems(audits);

            var card = new StackPanel();
            card.Children.Add(Ui.SectionTitle($"Recent Activity — {org.OrgName}"));
            card.Children.Add(pg);
            sp.Children.Add(Ui.Card(card));
            return sp;
        }
    }

    static Organization ToEntity(OrgService.OrgSummaryRow o) => new()
    {
        OrgID = o.OrgID,
        OrgName = o.OrgName,
        Address = o.Address == "-" ? null : o.Address,
        ContactNo = o.ContactNo == "-" ? null : o.ContactNo,
        ApprovalThreshold = o.ApprovalThreshold,
        Status = o.Status
    };

    public static UIElement BuildOrganizations()
    {
        var sp = new StackPanel();
        var pg = new PaginatedGrid<OrgService.OrgSummaryRow>(380, 10);
        pg.Grid.Columns.Add(Ui.Col("ID", "OrgID", 50));
        pg.Grid.Columns.Add(Ui.FlexCol("Organization Name", "OrgName", 1.3));
        pg.Grid.Columns.Add(Ui.Col("Admins", "AdminCount", 66, true));
        pg.Grid.Columns.Add(Ui.Col("Users", "ActiveUsers", 64, true));
        pg.Grid.Columns.Add(Ui.Col("Records", "RecordCount", 70, true));
        pg.Grid.Columns.Add(Ui.Col("Open Reqs", "OpenRequests", 78, true));
        pg.Grid.Columns.Add(Ui.Col("Threshold", "ThresholdText", 110, true));
        pg.Grid.Columns.Add(Ui.Col("Last Activity", "LastActivityText", 140));
        pg.Grid.Columns.Add(Ui.StatusCol("Status", "Status", 115));

        var txtSearch = Ui.SearchBox("Search organization or address...", 230);
        var cbStatus = new ComboBox { Style = (Style)Application.Current.FindResource("ModernComboBox"), Width = 135 };
        foreach (var s in new[] { "All", "Active", "Suspended", "Inactive", "Archived" }) cbStatus.Items.Add(s);
        cbStatus.SelectedIndex = 0;

        var chips = new FilterChipsBar();
        bool syncing = false;

        void Load()
        {
            var all = OrgService.ListSummary();
            var st = cbStatus.SelectedItem?.ToString() ?? "All";
            if (!syncing)
            {
                chips.SetChips([
                    ("All", "All", all.Count),
                    ("Active", "Active", all.Count(o => o.Status == "Active")),
                    ("Suspended", "Suspended", all.Count(o => o.Status == "Suspended")),
                    ("Inactive", "Inactive", all.Count(o => o.Status == "Inactive")),
                    ("Archived", "Archived", all.Count(o => o.Status == "Archived"))
                ], st);
            }

            var list = all.AsEnumerable();
            if (st != "All") list = list.Where(o => o.Status == st);
            if (!string.IsNullOrWhiteSpace(txtSearch.Text))
            {
                var q = txtSearch.Text.Trim().ToLower();
                list = list.Where(o => o.OrgName.ToLower().Contains(q) || o.Address.ToLower().Contains(q));
            }
            pg.SetItems(list);
        }

        chips.SelectionChanged += key =>
        {
            syncing = true;
            cbStatus.SelectedItem = key;
            syncing = false;
            Load();
        };

        void OpenEdit(OrgService.OrgSummaryRow o)
        {
            if (new OrganizationDialog(ToEntity(o)).ShowDialog() == true)
            { Load(); Ui.Toast($"Updated '{o.OrgName}'."); }
        }

        void AddAdminFor(OrgService.OrgSummaryRow o)
        {
            if (o.Status != "Active") { Ui.Warn("Activate this organization before adding an Administrator."); return; }
            if (new UserDialog(null, o.OrgID).ShowDialog() == true)
            { Load(); Ui.Toast($"Administrator added to '{o.OrgName}'."); }
        }

        void ChangeOrgStatus(OrgService.OrgSummaryRow o, string targetStatus)
        {
            if (targetStatus == "Active")
            {
                if (!Ui.Confirm($"Activate organization '{o.OrgName}'?")) return;
                var actRes = new AdminController().SetOrganizationStatus(o.OrgID, "Active", "Reactivated by Super Admin");
                if (!actRes.Ok) Ui.Warn(actRes.Message);
                else { Load(); Ui.Toast($"'{o.OrgName}' is now Active."); }
                return;
            }

            if (new OrgSuspensionDialog(o.OrgID, targetStatus).ShowDialog() == true)
            {
                Load();
                Ui.Toast($"'{o.OrgName}' set to {targetStatus}.");
            }
        }

        void ExportOrgData(OrgService.OrgSummaryRow o)
        {
            var dlg = new SaveFileDialog { Filter = "JSON Archive (*.json)|*.json", FileName = $"NDFMS_{o.OrgName.Replace(" ", "_")}_{DateTime.Now:yyyyMMdd}.json" };
            if (dlg.ShowDialog() != true) return;
            var res = new AdminController().ExportOrgDataPackage(o.OrgID, dlg.FileName);
            if (!res.Ok) Ui.Warn(res.Message);
            else Ui.Toast($"Exported organization package for '{o.OrgName}'.");
        }

        pg.SetRowHover(o => HoverPanel(o.OrgName,
            ("Address", o.Address),
            ("Contact No.", o.ContactNo),
            ("Active Admins / Users", $"{o.AdminCount} Admin(s) / {o.ActiveUsers} Active User(s)"),
            ("Financial & Audit Records", o.RecordCount.ToString()),
            ("Open Requests", o.OpenRequests.ToString()),
            ("Threshold", o.ThresholdText),
            ("Last Activity", o.LastActivityText)));

        pg.SetRowContextMenu(o =>
        {
            var cm = new ContextMenu();
            cm.Items.Add(CtxItem("Edit Organization", () => OpenEdit(o)));
            cm.Items.Add(CtxItem("+ Add Admin for This NGO", () => AddAdminFor(o)));
            if (o.Status != "Active")
                cm.Items.Add(CtxItem("Activate Organization", () => ChangeOrgStatus(o, "Active")));
            if (o.Status != "Suspended")
                cm.Items.Add(CtxItem("Suspend Organization", () => ChangeOrgStatus(o, "Suspended")));
            if (o.Status != "Inactive")
                cm.Items.Add(CtxItem("Deactivate Organization", () => ChangeOrgStatus(o, "Inactive")));
            if (o.Status != "Archived")
                cm.Items.Add(CtxItem("Archive Organization", () => ChangeOrgStatus(o, "Archived")));
            cm.Items.Add(CtxItem("Export Archival Data Package (.json)", () => ExportOrgData(o)));
            return cm;
        });

        pg.SetEmptyState("No Organizations Found", "Add a partner NGO organization to get started.", "+ Add Organization",
            () => { if (new OrganizationDialog().ShowDialog() == true) { Load(); Ui.Toast("Organization added."); } });

        Load();
        txtSearch.TextChanged += (_, _) => Load();
        cbStatus.SelectionChanged += (_, _) => { if (!syncing) Load(); };
        pg.Grid.MouseDoubleClick += (_, _) => { if (pg.Grid.SelectedItem is OrgService.OrgSummaryRow o) OpenEdit(o); };

        var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        bar.Children.Add(Ui.Labeled("Search", txtSearch));
        bar.Children.Add(Ui.Labeled("Status", cbStatus));
        bar.Children.Add(Ui.Btn("+ Add Organization", (_, _) => { if (new OrganizationDialog().ShowDialog() == true) { Load(); Ui.Toast("Organization added."); } }, "PrimaryButton", new Thickness(0, 19, 8, 4)));
        bar.Children.Add(Ui.Btn("+ Add Admin", (_, _) =>
        {
            if (pg.Grid.SelectedItem is not OrgService.OrgSummaryRow o) { Ui.Warn("Select an organization first."); return; }
            AddAdminFor(o);
        }, "SecondaryButton", new Thickness(0, 19, 8, 4)));
        bar.Children.Add(Ui.Btn("Edit", (_, _) =>
        {
            if (pg.Grid.SelectedItem is not OrgService.OrgSummaryRow o) { Ui.Warn("Select an organization first."); return; }
            OpenEdit(o);
        }, "OutlineButton", new Thickness(0, 19, 8, 4)));
        bar.Children.Add(Ui.Btn("Activate / Suspend", (_, _) =>
        {
            if (pg.Grid.SelectedItem is not OrgService.OrgSummaryRow o) { Ui.Warn("Select an organization first."); return; }
            ChangeOrgStatus(o, o.Status == "Active" ? "Suspended" : "Active");
        }, "OutlineButton", new Thickness(0, 19, 8, 4)));
        bar.Children.Add(Ui.Btn("Archive", (_, _) =>
        {
            if (pg.Grid.SelectedItem is not OrgService.OrgSummaryRow o) { Ui.Warn("Select an organization first."); return; }
            ChangeOrgStatus(o, "Archived");
        }, "DangerButton", new Thickness(0, 19, 8, 4)));
        bar.Children.Add(Ui.Btn("Export Org Data", (_, _) =>
        {
            if (pg.Grid.SelectedItem is not OrgService.OrgSummaryRow o) { Ui.Warn("Select an organization first."); return; }
            ExportOrgData(o);
        }, "OutlineButton", new Thickness(0, 19, 8, 4)));
        bar.Children.Add(Ui.Btn("Org Health Matrix", (_, _) =>
        {
            var hRes = new AdminController().ListOrgHealth();
            if (!hRes.Ok || hRes.Data == null) { Ui.Warn(hRes.Message); return; }
            var dlg = new Window
            {
                Title = "Partner NGO Health Matrix",
                Width = 860,
                Height = 460,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = Application.Current.MainWindow,
                Background = Ui.Br("BrushPageBg")
            };
            var hg = Ui.Grid();
            hg.Columns.Add(Ui.FlexCol("Organization", "OrgName", 1.3));
            hg.Columns.Add(Ui.StatusCol("Status", "Status", 95));
            hg.Columns.Add(Ui.StatusCol("Sync", "SyncHealth", 95));
            hg.Columns.Add(Ui.StatusCol("Backup", "BackupHealth", 95));
            hg.Columns.Add(Ui.StatusCol("Security", "SecurityHealth", 95));
            hg.Columns.Add(Ui.Col("Pending", "PendingOps", 72, true));
            hg.Columns.Add(Ui.Col("Locked", "LockedUsers", 70, true));
            hg.Columns.Add(Ui.Col("Open Reqs", "OpenRequests", 82, true));
            hg.ItemsSource = hRes.Data;
            var wrap = new StackPanel { Margin = new Thickness(16) };
            wrap.Children.Add(Ui.SectionTitle("Live Organization Sync, Backup & Security Health"));
            wrap.Children.Add(hg);
            dlg.Content = wrap;
            dlg.ShowDialog();
        }, "OutlineButton", new Thickness(0, 19, 0, 4)));

        var card = new StackPanel();
        card.Children.Add(bar);
        card.Children.Add(chips);
        card.Children.Add(pg);
        sp.Children.Add(Ui.Card(card));
        return sp;
    }

    public static UIElement BuildUsers(string? filterHint = null)
    {
        var sp = new StackPanel();
        var pg = new PaginatedGrid<UserService.UserRow>(375, 10);
        pg.Grid.Columns.Add(Ui.FlexCol("Full Name", "FullName", 1.2));
        pg.Grid.Columns.Add(Ui.Col("Username", "UserName", 130));
        pg.Grid.Columns.Add(Ui.Col("Role", "RoleName", 155));
        if (Session.RoleID == Roles.SuperAdmin) pg.Grid.Columns.Add(Ui.Col("Organization", "OrgName", 160));
        pg.Grid.Columns.Add(Ui.StatusCol("Status", "Status", 120));
        pg.Grid.Columns.Add(Ui.Col("Last Login", "LastLoginText", 160));

        var txtSearch = Ui.SearchBox("Search name or username...", 220);
        var cbRole = new ComboBox { Style = (Style)Application.Current.FindResource("ModernComboBox"), Width = 170 };
        cbRole.Items.Add("All Roles");
        if (Session.RoleID == Roles.SuperAdmin) cbRole.Items.Add("Administrator");
        else
        {
            cbRole.Items.Add("Finance Officer");
            cbRole.Items.Add("Approving Officer");
            cbRole.Items.Add("Program Coordinator");
        }
        cbRole.SelectedIndex = 0;

        var cbStatus = new ComboBox { Style = (Style)Application.Current.FindResource("ModernComboBox"), Width = 125 };
        foreach (var s in new[] { "All", "Active", "Inactive", "Locked" }) cbStatus.Items.Add(s);
        cbStatus.SelectedItem = !string.IsNullOrEmpty(filterHint) && cbStatus.Items.Contains(filterHint) ? filterHint : "All";

        var chips = new FilterChipsBar();
        bool syncing = false;

        void Load()
        {
            var all = UserService.List();
            var st = cbStatus.SelectedItem?.ToString() ?? "All";
            if (!syncing)
            {
                chips.SetChips([
                    ("All", "All", all.Count),
                    ("Active", "Active", all.Count(u => u.Status == "Active")),
                    ("Inactive", "Pending / Inactive", all.Count(u => u.Status == "Inactive")),
                    ("Locked", "Locked", all.Count(u => u.Status == "Locked"))
                ], st);
            }

            var list = all.AsEnumerable();
            var role = cbRole.SelectedItem?.ToString();
            if (!string.IsNullOrEmpty(role) && role != "All Roles") list = list.Where(u => u.RoleName == role);
            if (st != "All") list = list.Where(u => u.Status == st);
            if (!string.IsNullOrWhiteSpace(txtSearch.Text))
            {
                var q = txtSearch.Text.Trim().ToLower();
                list = list.Where(u => u.FullName.ToLower().Contains(q) || u.UserName.ToLower().Contains(q) || u.OrgName.ToLower().Contains(q));
            }
            pg.SetItems(list);
        }

        chips.SelectionChanged += key =>
        {
            syncing = true;
            cbStatus.SelectedItem = key;
            syncing = false;
            Load();
        };

        void EditUser(UserService.UserRow u)
        {
            if (new UserDialog(u).ShowDialog() == true) { Load(); Ui.Toast($"Updated '{u.UserName}'."); }
        }

        void UnlockUser(UserService.UserRow u)
        {
            try { UserService.Unlock(u.UserID); Load(); Ui.Toast($"{u.UserName} unlocked."); }
            catch (Exception ex) { Ui.Warn(Ui.FriendlyError(ex)); }
        }

        void ToggleStatus(UserService.UserRow u)
        {
            var next = u.Status == "Active" ? "Inactive" : "Active";
            if (!Ui.Confirm($"Set '{u.UserName}' status to {next}?")) return;
            try { UserService.SetStatus(u.UserID, next); Load(); Ui.Toast($"'{u.UserName}' is now {next}."); }
            catch (Exception ex) { Ui.Warn(Ui.FriendlyError(ex)); }
        }

        pg.SetRowHover(u => HoverPanel($"{u.FullName} (@{u.UserName})",
            ("Role", u.RoleName),
            ("Organization", u.OrgName),
            ("Status", u.Status == "Inactive" && u.LastLogin == null ? "Inactive (Awaiting initial activation)" : u.Status),
            ("Last Login", u.LastLoginText)));

        pg.SetRowContextMenu(u =>
        {
            var cm = new ContextMenu();
            cm.Items.Add(CtxItem("Edit User", () => EditUser(u)));
            cm.Items.Add(CtxItem("View Activity & Issue Token", () => new UserActivityDialog(u.UserID).ShowDialog()));
            if (u.IsLocked) cm.Items.Add(CtxItem("Unlock Account", () => UnlockUser(u)));
            cm.Items.Add(CtxItem("Reset Password", () => { if (new ResetPasswordDialog(u).ShowDialog() == true) { Load(); Ui.Toast("Password reset successfully."); } }));
            cm.Items.Add(CtxItem(u.Status == "Active" ? "Deactivate Account" : "Activate Account", () => ToggleStatus(u)));
            return cm;
        });

        pg.SetEmptyState("No Matching User Accounts", "No user accounts matched your filter or search query.");

        Load();
        txtSearch.TextChanged += (_, _) => Load();
        cbRole.SelectionChanged += (_, _) => Load();
        cbStatus.SelectionChanged += (_, _) => { if (!syncing) Load(); };
        pg.Grid.MouseDoubleClick += (_, _) => { if (pg.Grid.SelectedItem is UserService.UserRow u) EditUser(u); };

        var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        bar.Children.Add(Ui.Labeled("Search", txtSearch));
        bar.Children.Add(Ui.Labeled("Role", cbRole));
        bar.Children.Add(Ui.Labeled("Status", cbStatus));
        bar.Children.Add(Ui.Btn(Session.RoleID == Roles.SuperAdmin ? "+ Add Administrator" : "+ Add User",
            (_, _) => { if (new UserDialog().ShowDialog() == true) { Load(); Ui.Toast("User account created."); } }, "PrimaryButton", new Thickness(0, 19, 8, 4)));
        bar.Children.Add(Ui.Btn("Edit", (_, _) =>
        {
            if (pg.Grid.SelectedItem is not UserService.UserRow u) { Ui.Warn("Select a user first."); return; }
            EditUser(u);
        }, "SecondaryButton", new Thickness(0, 19, 8, 4)));
        bar.Children.Add(Ui.Btn("Unlock", (_, _) =>
        {
            if (pg.Grid.SelectedItem is not UserService.UserRow u) { Ui.Warn("Select a user first."); return; }
            UnlockUser(u);
        }, "OutlineButton", new Thickness(0, 19, 8, 4)));
        bar.Children.Add(Ui.Btn("Reset Password", (_, _) =>
        {
            if (pg.Grid.SelectedItem is not UserService.UserRow u) { Ui.Warn("Select a user first."); return; }
            if (new ResetPasswordDialog(u).ShowDialog() == true) { Load(); Ui.Toast("Password reset successfully."); }
        }, "OutlineButton", new Thickness(0, 19, 8, 4)));
        bar.Children.Add(Ui.Btn("Activate / Deactivate", (_, _) =>
        {
            if (pg.Grid.SelectedItem is not UserService.UserRow u) { Ui.Warn("Select a user first."); return; }
            ToggleStatus(u);
        }, "DangerButton", new Thickness(0, 19, 8, 4)));
        bar.Children.Add(Ui.Btn("Activity & Recovery Token", (_, _) =>
        {
            if (pg.Grid.SelectedItem is not UserService.UserRow u) { Ui.Warn("Select a user first."); return; }
            new UserActivityDialog(u.UserID).ShowDialog();
        }, "SecondaryButton", new Thickness(0, 19, 8, 4)));
        bar.Children.Add(Ui.Btn("Team Permissions", (_, _) => new RolePermissionsDialog().ShowDialog(), "OutlineButton", new Thickness(0, 19, 0, 4)));

        var card = new StackPanel();
        card.Children.Add(bar);
        card.Children.Add(chips);
        card.Children.Add(pg);
        sp.Children.Add(Ui.Card(card));
        return sp;
    }

    public static UIElement BuildAssignCoordinators()
    {
        var sp = new StackPanel();
        var pg = new PaginatedGrid<AdminService.AssignmentRow>(375, 10);
        pg.Grid.Columns.Add(Ui.Col("Code", "ProgramCode", 100));
        pg.Grid.Columns.Add(Ui.FlexCol("Program", "ProgramName", 1.2));
        pg.Grid.Columns.Add(Ui.FlexCol("Coordinator", "Coordinator", 1.1));
        pg.Grid.Columns.Add(Ui.Col("Username", "UserName", 120));
        pg.Grid.Columns.Add(Ui.Col("Assigned By", "AssignedBy", 130));
        pg.Grid.Columns.Add(Ui.Col("Date Assigned", "DateText", 120));
        pg.Grid.Columns.Add(Ui.StatusCol("Status", "Status", 110));

        var txtSearch = Ui.SearchBox("Search program or coordinator...", 230);
        var cbStatus = new ComboBox { Style = (Style)Application.Current.FindResource("ModernComboBox"), Width = 125 };
        foreach (var s in new[] { "All", "Active", "Removed" }) cbStatus.Items.Add(s);
        cbStatus.SelectedIndex = 0;

        var chips = new FilterChipsBar();
        bool syncing = false;

        void Load()
        {
            var all = AdminService.Assignments();
            var st = cbStatus.SelectedItem?.ToString() ?? "All";
            if (!syncing)
            {
                chips.SetChips([
                    ("All", "All", all.Count),
                    ("Active", "Active", all.Count(a => a.Status == "Active")),
                    ("Removed", "Removed", all.Count(a => a.Status == "Removed"))
                ], st);
            }

            var list = all.AsEnumerable();
            if (st != "All") list = list.Where(a => a.Status == st);
            if (!string.IsNullOrWhiteSpace(txtSearch.Text))
            {
                var q = txtSearch.Text.Trim().ToLower();
                list = list.Where(a => a.ProgramName.ToLower().Contains(q) || a.ProgramCode.ToLower().Contains(q) || a.Coordinator.ToLower().Contains(q));
            }
            pg.SetItems(list);
        }

        chips.SelectionChanged += key =>
        {
            syncing = true;
            cbStatus.SelectedItem = key;
            syncing = false;
            Load();
        };

        void RemoveSelected(AdminService.AssignmentRow row)
        {
            if (!row.IsActive) { Ui.Warn("This assignment is already removed."); return; }
            var ctrl = new AdminController();
            var impRes = ctrl.GetAssignmentRemovalImpact(row.AssignmentID);
            if (!impRes.Ok || impRes.Data == null) { Ui.Warn(impRes.Message); return; }
            var imp = impRes.Data;
            int totalOpen = imp.PendingRequests + imp.DraftOrReturnedRequests;
            if (totalOpen > 0)
            {
                new ReasonPromptDialog(
                    $"Remove Assignment — {imp.CoordinatorName}",
                    $"Coordinator still has {imp.PendingRequests} Pending/Partially Approved and {imp.DraftOrReturnedRequests} Draft/Returned request(s) under '{imp.ProgramName}'. Enter a handover decision note:",
                    "Remove Assignment",
                    note =>
                    {
                        var rr = ctrl.RemoveAssignment(row.AssignmentID, note);
                        if (!rr.Ok) throw new BusinessException(rr.Message);
                        Load();
                        Ui.Toast($"Removed {row.Coordinator} from {row.ProgramName}.");
                    }).ShowDialog();
                return;
            }

            if (!Ui.Confirm($"Remove {row.Coordinator} from {row.ProgramName}?")) return;
            var res = ctrl.RemoveAssignment(row.AssignmentID, "No open assignments affected");
            if (!res.Ok) Ui.Warn(res.Message);
            else { Load(); Ui.Toast($"Removed {row.Coordinator} from {row.ProgramName}."); }
        }

        pg.SetRowHover(a => HoverPanel($"{a.ProgramCode} — {a.ProgramName}",
            ("Coordinator", $"{a.Coordinator} (@{a.UserName})"),
            ("Assigned By", a.AssignedBy),
            ("Date Assigned", a.DateText),
            ("Status", a.Status)));

        pg.SetRowContextMenu(a =>
        {
            var cm = new ContextMenu();
            cm.Items.Add(CtxItem("+ Assign Coordinator (Batch)", () => { if (new AssignCoordinatorDialog().ShowDialog() == true) { Load(); Ui.Toast("Coordinator assigned."); } }));
            if (a.IsActive) cm.Items.Add(CtxItem("Remove Assignment", () => RemoveSelected(a)));
            return cm;
        });

        pg.SetEmptyState("No Coordinator Assignments", "Assign a Program Coordinator to one or more active programs.", "+ Assign Coordinator",
            () => { if (new AssignCoordinatorDialog().ShowDialog() == true) { Load(); Ui.Toast("Coordinator assigned."); } });

        Load();
        txtSearch.TextChanged += (_, _) => Load();
        cbStatus.SelectionChanged += (_, _) => { if (!syncing) Load(); };

        var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        bar.Children.Add(Ui.Labeled("Search", txtSearch));
        bar.Children.Add(Ui.Labeled("Status", cbStatus));
        bar.Children.Add(Ui.Btn("+ Assign Coordinator", (_, _) => { if (new AssignCoordinatorDialog().ShowDialog() == true) { Load(); Ui.Toast("Coordinator assigned."); } }, "PrimaryButton", new Thickness(0, 19, 8, 4)));
        bar.Children.Add(Ui.Btn("Remove Selected", (_, _) =>
        {
            if (pg.Grid.SelectedItem is not AdminService.AssignmentRow row) { Ui.Warn("Select an assignment first."); return; }
            RemoveSelected(row);
        }, "DangerButton", new Thickness(0, 19, 0, 4)));

        var card = new StackPanel();
        card.Children.Add(bar);
        card.Children.Add(chips);
        card.Children.Add(pg);
        sp.Children.Add(Ui.Card(card));
        return sp;
    }

    public static UIElement BuildThreshold()
    {
        var org = AdminService.MyOrg();
        var officers = AdminService.ApprovingOfficers();
        var openReqs = ExpenseService.List().Where(r => r.Status is "Pending" or "Partially Approved").ToList();
        var pal = Ui.ChartPalette();

        var sp = new StackPanel();
        var kpiHost = new ContentControl();

        void RenderKpis(decimal threshold)
        {
            int twoStep = threshold > 0 ? openReqs.Count(r => r.Amount > threshold) : 0;
            kpiHost.Content = Ui.KpiRow(
                Ui.KpiCard("Current Approval Threshold", Fmt.Peso(threshold), threshold > 0 ? "2 approvals above this amount" : "1 approval for all requests",
                    darkAccent: true, formulaTip: "Requests strictly above this Peso limit enter Step 1 + Step 2 sequential approval."),
                Ui.KpiCard("Active Approving Officers", officers.Count.ToString(), officers.Count >= 2 ? "Two-signature threshold ready" : "Requires 2+ active officers above ₱0",
                    formulaTip: "At least two distinct active Approving Officers are needed when threshold > ₱0.00.", accentStripe: pal[1]),
                Ui.KpiCard("Open Requests Affected", openReqs.Count.ToString(), $"{twoStep} require dual approval • {openReqs.Count - twoStep} single-step",
                    formulaTip: "Shows how open requests behave at the current threshold.", accentStripe: pal[2])
            );
        }
        RenderKpis(org.ApprovalThreshold);
        sp.Children.Add(kpiHost);

        var split = new Grid();
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var form = new StackPanel();
        form.Children.Add(Ui.SectionTitle("Approval Threshold Settings"));
        form.Children.Add(new TextBlock
        {
            Text = "Expense requests strictly above this Peso limit require sequential approval from two separate Approving Officers. Set to ₱0.00 to always use single approval.",
            Foreground = Ui.Br("BrushMutedText"),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13,
            Margin = new Thickness(0, 0, 0, 14)
        });

        form.Children.Add(new TextBlock { Text = "Quick Preset Amounts", Style = (Style)Application.Current.FindResource("FieldLabel") });
        var tb = new TextBox { Text = org.ApprovalThreshold.ToString("0.00", CultureInfo.InvariantCulture), Style = (Style)Application.Current.FindResource("ModernTextBox"), Width = 280, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 12) };
        Ui.NumericOnly(tb);

        var presets = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        foreach (var (lbl, val) in new[] { ("₱0 (Single)", 0m), ("₱10,000", 10_000m), ("₱25,000", 25_000m), ("₱50,000", 50_000m), ("₱100,000", 100_000m) })
        {
            presets.Children.Add(Ui.Btn(lbl, (_, _) => tb.Text = val.ToString("0.00", CultureInfo.InvariantCulture),
                "SmallActionButton", new Thickness(0, 0, 6, 4)));
        }
        form.Children.Add(presets);

        form.Children.Add(new TextBlock { Text = "Threshold Amount (PHP)", Style = (Style)Application.Current.FindResource("FieldLabel") });
        form.Children.Add(tb);

        form.Children.Add(new TextBlock { Text = "Policy Change Reason *", Style = (Style)Application.Current.FindResource("FieldLabel"), Margin = new Thickness(0, 6, 0, 0) });
        var tbReason = new TextBox { Text = "Updated organizational approval policy", Style = (Style)Application.Current.FindResource("ModernTextBox"), Margin = new Thickness(0, 0, 0, 10) };
        form.Children.Add(tbReason);

        var previewHost = new ContentControl();
        form.Children.Add(previewHost);

        var histPg = new PaginatedGrid<AdminService.ThresholdHistoryRow>(165, 5);
        histPg.Grid.Columns.Add(Ui.Col("Date", "DateText", 130));
        histPg.Grid.Columns.Add(Ui.Col("Old", "OldText", 95, true));
        histPg.Grid.Columns.Add(Ui.Col("New", "NewText", 95, true));
        histPg.Grid.Columns.Add(Ui.FlexCol("Reason", "Reason", 1));
        histPg.SetEmptyState("No Threshold Changes", "Audit trail of threshold changes will appear here.");
        void LoadThresholdHistory() => histPg.SetItems(AdminService.ThresholdHistoryList());
        LoadThresholdHistory();

        void UpdatePreview()
        {
            if (decimal.TryParse(tb.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var val) && val >= 0)
            {
                int twoStep = val > 0 ? openReqs.Count(r => r.Amount > val) : 0;
                int singleStep = openReqs.Count - twoStep;
                string policyMsg = val == 0
                    ? $"All requests will require 1 Approving Officer signature ({openReqs.Count} open)."
                    : $"Requests over {Fmt.Peso(val)} require 2 separate signatures ({twoStep} current open request(s) exceed this; {singleStep} require 1 approval).";
                previewHost.Content = Analytics.InsightBanner("Live Policy Impact Preview", policyMsg, warn: val > 0 && officers.Count < 2);
            }
            else
            {
                previewHost.Content = null;
            }
        }
        tb.TextChanged += (_, _) => UpdatePreview();
        UpdatePreview();

        form.Children.Add(Ui.Btn("Save Threshold", (_, _) =>
        {
            if (!decimal.TryParse(tb.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var val))
            { Ui.Warn("Enter a valid numeric amount."); return; }
            var res = new AdminController().SetThreshold(val, tbReason.Text);
            if (!res.Ok) Ui.Warn(res.Message);
            else
            {
                RenderKpis(decimal.Round(val, 2));
                LoadThresholdHistory();
                Ui.Toast($"Approval threshold updated to {Fmt.Peso(val)}.");
            }
        }, "PrimaryButton"));
        split.Children.Add(Ui.Card(form, new Thickness(0)));

        var rightStack = new StackPanel();
        rightStack.Children.Add(Ui.SectionTitle($"Eligible Approving Officers ({officers.Count})"));
        var officerPg = new PaginatedGrid<UserService.UserRow>(165, 6);
        officerPg.Grid.Columns.Add(Ui.FlexCol("Full Name", "FullName", 1.2));
        officerPg.Grid.Columns.Add(Ui.Col("Username", "UserName", 120));
        officerPg.Grid.Columns.Add(Ui.Col("Last Login", "LastLoginText", 150));
        officerPg.SetEmptyState("No Active Approving Officers", "Create or activate Approving Officer accounts in Users.");
        officerPg.SetItems(officers);
        rightStack.Children.Add(officerPg);

        var tHistTitle = Ui.SectionTitle("Threshold Change History");
        tHistTitle.Margin = new Thickness(0, 12, 0, 6);
        rightStack.Children.Add(tHistTitle);
        rightStack.Children.Add(histPg);

        var rightCard = Ui.Card(rightStack, new Thickness(0));
        Grid.SetColumn(rightCard, 2);
        split.Children.Add(rightCard);

        sp.Children.Add(split);

        // Organization Operational Settings Card
        var setStack = new StackPanel();
        setStack.Children.Add(Ui.SectionTitle("Organization Operational Settings"));
        var setRow = new WrapPanel { Margin = new Thickness(0, 4, 0, 8) };
        var txtCur = new TextBox { Text = org.Currency, Style = (Style)Application.Current.FindResource("ModernTextBox"), Width = 90 };
        var txtTz = new TextBox { Text = org.TimeZoneLabel, Style = (Style)Application.Current.FindResource("ModernTextBox"), Width = 160 };
        var txtFis = new TextBox { Text = org.FiscalYearStartMonth.ToString(), Style = (Style)Application.Current.FindResource("ModernTextBox"), Width = 90 };
        var txtLow = new TextBox { Text = org.LowBalanceWarnPct.ToString("0.##", CultureInfo.InvariantCulture), Style = (Style)Application.Current.FindResource("ModernTextBox"), Width = 100 };
        var txtSla = new TextBox { Text = org.NormalSlaDays.ToString(), Style = (Style)Application.Current.FindResource("ModernTextBox"), Width = 90 };
        Ui.NumericOnly(txtFis); Ui.NumericOnly(txtLow); Ui.NumericOnly(txtSla);
        var chkAtt = new CheckBox { Content = "Require Supporting Attachment on Expense Submit", IsChecked = org.RequireExpenseAttachment, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 18, 12, 4), FontWeight = FontWeights.SemiBold, Foreground = Ui.Br("BrushDeepest") };

        setRow.Children.Add(Ui.Labeled("Currency", txtCur));
        setRow.Children.Add(Ui.Labeled("Time Zone", txtTz));
        setRow.Children.Add(Ui.Labeled("Fiscal Start Month (1-12)", txtFis));
        setRow.Children.Add(Ui.Labeled("Low Balance Warn (%)", txtLow));
        setRow.Children.Add(Ui.Labeled("Normal SLA (Days)", txtSla));
        setRow.Children.Add(chkAtt);
        setRow.Children.Add(Ui.Btn("Save Org Settings", (_, _) =>
        {
            if (!int.TryParse(txtFis.Text, out int fm) || !decimal.TryParse(txtLow.Text, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal lp) || !int.TryParse(txtSla.Text, out int sla))
            { Ui.Warn("Check Fiscal Month, Low Warn %, and SLA Days numeric values."); return; }
            var sr = new AdminController().UpdateOrgSettings(txtCur.Text, txtTz.Text, fm, lp, chkAtt.IsChecked == true, sla);
            if (!sr.Ok) Ui.Warn(sr.Message);
            else Ui.Toast("Organization operational settings updated.");
        }, "SecondaryButton", new Thickness(0, 19, 0, 4)));
        setStack.Children.Add(setRow);
        sp.Children.Add(Ui.Card(setStack, new Thickness(0, 14, 0, 0)));
        return sp;
    }

    public static UIElement BuildCategories()
    {
        var sp = new StackPanel();
        var pg = new PaginatedGrid<ExpenseCategory>(375, 10);
        pg.Grid.Columns.Add(Ui.Col("ID", "CategoryID", 70));
        pg.Grid.Columns.Add(Ui.FlexCol("Category Name", "CategoryName", 1));
        pg.Grid.Columns.Add(Ui.FlexCol("Description", "Description", 1.5));
        pg.Grid.Columns.Add(Ui.StatusCol("Status", "Status", 115));

        var txtSearch = Ui.SearchBox("Search category...", 220);
        var cbStatus = new ComboBox { Style = (Style)Application.Current.FindResource("ModernComboBox"), Width = 125 };
        foreach (var s in new[] { "All", "Active", "Inactive" }) cbStatus.Items.Add(s);
        cbStatus.SelectedIndex = 0;

        var chips = new FilterChipsBar();
        bool syncing = false;

        void Load()
        {
            var all = AdminService.Categories();
            var st = cbStatus.SelectedItem?.ToString() ?? "All";
            if (!syncing)
            {
                chips.SetChips([
                    ("All", "All", all.Count),
                    ("Active", "Active", all.Count(c => c.Status == "Active")),
                    ("Inactive", "Inactive", all.Count(c => c.Status == "Inactive"))
                ], st);
            }

            var list = all.AsEnumerable();
            if (st != "All") list = list.Where(c => c.Status == st);
            if (!string.IsNullOrWhiteSpace(txtSearch.Text))
            {
                var q = txtSearch.Text.Trim().ToLower();
                list = list.Where(c => c.CategoryName.ToLower().Contains(q) || (c.Description ?? "").ToLower().Contains(q));
            }
            pg.SetItems(list);
        }

        chips.SelectionChanged += key =>
        {
            syncing = true;
            cbStatus.SelectedItem = key;
            syncing = false;
            Load();
        };

        void EditCat(ExpenseCategory c)
        {
            if (new CategoryDialog(c).ShowDialog() == true) { Load(); Ui.Toast("Category updated."); }
        }

        void ToggleCat(ExpenseCategory c)
        {
            var next = c.Status == "Active" ? "Inactive" : "Active";
            try { AdminService.SetCategoryStatus(c.CategoryID, next); Load(); Ui.Toast($"'{c.CategoryName}' is now {next}."); }
            catch (Exception ex) { Ui.Warn(Ui.FriendlyError(ex)); }
        }

        pg.SetRowHover(c => HoverPanel(c.CategoryName,
            ("Status", c.Status),
            ("Description", string.IsNullOrWhiteSpace(c.Description) ? "-" : c.Description)));

        pg.SetRowContextMenu(c =>
        {
            var cm = new ContextMenu();
            cm.Items.Add(CtxItem("Edit Category", () => EditCat(c)));
            cm.Items.Add(CtxItem(c.Status == "Active" ? "Deactivate" : "Activate", () => ToggleCat(c)));
            return cm;
        });
        pg.SetEmptyState("No Expense Categories", "Add your first expense category for expense requests.", "+ Add Category",
            () => { if (new CategoryDialog().ShowDialog() == true) Load(); });

        Load();
        txtSearch.TextChanged += (_, _) => Load();
        cbStatus.SelectionChanged += (_, _) => { if (!syncing) Load(); };
        pg.Grid.MouseDoubleClick += (_, _) => { if (pg.Grid.SelectedItem is ExpenseCategory c) EditCat(c); };

        var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        bar.Children.Add(Ui.Labeled("Search", txtSearch));
        bar.Children.Add(Ui.Labeled("Status", cbStatus));
        bar.Children.Add(Ui.Btn("+ Add Category", (_, _) => { if (new CategoryDialog().ShowDialog() == true) { Load(); Ui.Toast("Category added."); } }, "PrimaryButton", new Thickness(0, 19, 8, 4)));
        bar.Children.Add(Ui.Btn("Edit", (_, _) =>
        {
            if (pg.Grid.SelectedItem is not ExpenseCategory c) { Ui.Warn("Select a category first."); return; }
            EditCat(c);
        }, "SecondaryButton", new Thickness(0, 19, 8, 4)));
        bar.Children.Add(Ui.Btn("Activate / Deactivate", (_, _) =>
        {
            if (pg.Grid.SelectedItem is not ExpenseCategory c) { Ui.Warn("Select a category first."); return; }
            ToggleCat(c);
        }, "OutlineButton", new Thickness(0, 19, 0, 4)));

        var card = new StackPanel();
        card.Children.Add(bar);
        card.Children.Add(chips);
        card.Children.Add(pg);
        sp.Children.Add(Ui.Card(card));
        return sp;
    }

    public static UIElement BuildAuditLogs(string? filterHint = null)
    {
        var sp = new StackPanel();
        var integrityHost = new ContentControl();
        sp.Children.Add(integrityHost);

        var pg = new PaginatedGrid<AdminService.AuditRow>(395, 10);
        pg.Grid.Columns.Add(Ui.Col("Date", "DateText", 160));
        if (Session.RoleID == Roles.SuperAdmin) pg.Grid.Columns.Add(Ui.Col("Organization", "Org", 145));
        pg.Grid.Columns.Add(Ui.Col("User", "User", 145));
        pg.Grid.Columns.Add(Ui.StatusCol("Action", "Action", 110));
        pg.Grid.Columns.Add(Ui.Col("Module", "TableName", 130));
        pg.Grid.Columns.Add(Ui.Col("ID", "RecordID", 65));
        pg.Grid.Columns.Add(Ui.FlexCol("Details", "Details", 1));

        pg.SetRowHover(a => HoverPanel($"{a.Action} — {a.TableName}",
            ("Date / Time", a.DateText),
            ("Organization", a.Org),
            ("User", a.User),
            ("Record ID", a.RecordID?.ToString() ?? "-"),
            ("Details", a.Details)));
        pg.SetEmptyState("No Matching Audit Entries", "Adjust filters or date range to inspect audit history.");

        var dpFrom = new DatePicker { Style = (Style)Application.Current.FindResource("ModernDatePicker"), Width = 135 };
        var dpTo = new DatePicker { Style = (Style)Application.Current.FindResource("ModernDatePicker"), Width = 135 };
        var cbAct = new ComboBox { Style = (Style)Application.Current.FindResource("ModernComboBox"), Width = 130 };
        foreach (var a in new[] { "All actions", "Login", "Create", "Update", "Void", "Reverse", "Approve", "Reject", "Return", "Disburse", "Export", "Backup", "Restore", "Sync" })
            cbAct.Items.Add(a);
        cbAct.SelectedIndex = 0;

        ComboBox? cbOrg = null;
        if (Session.RoleID == Roles.SuperAdmin)
        {
            cbOrg = new ComboBox { Style = (Style)Application.Current.FindResource("ModernComboBox"), Width = 175 };
            cbOrg.Items.Add(new ComboBoxItem { Content = "All Organizations", Tag = (int?)null });
            foreach (var o in OrgService.List())
                cbOrg.Items.Add(new ComboBoxItem { Content = o.OrgName, Tag = (int?)o.OrgID });
            cbOrg.SelectedIndex = 0;
        }

        var chkFailedOnly = new CheckBox
        {
            Content = "Failed Logins Only",
            IsChecked = filterHint == "FailedLogins",
            FontWeight = FontWeights.SemiBold,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 24, 10, 4)
        };
        var txtSearch = Ui.SearchBox("Search user or details...", 200);

        void Load()
        {
            int? orgId = (cbOrg?.SelectedItem as ComboBoxItem)?.Tag as int?;
            bool failedOnly = chkFailedOnly.IsChecked == true;
            pg.SetItems(AdminService.AuditLogs(dpFrom.SelectedDate, dpTo.SelectedDate,
                cbAct.SelectedItem?.ToString(), txtSearch.Text, orgFilterId: orgId, failedLoginsOnly: failedOnly));
        }
        Load();
        txtSearch.TextChanged += (_, _) => Load();
        cbAct.SelectionChanged += (_, _) => Load();
        if (cbOrg != null) cbOrg.SelectionChanged += (_, _) => Load();
        chkFailedOnly.Checked += (_, _) => Load();
        chkFailedOnly.Unchecked += (_, _) => Load();

        var filters = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        filters.Children.Add(Ui.Labeled("Search", txtSearch));
        if (cbOrg != null) filters.Children.Add(Ui.Labeled("Organization", cbOrg));
        filters.Children.Add(Ui.Labeled("From Date", dpFrom));
        filters.Children.Add(Ui.Labeled("To Date", dpTo));
        filters.Children.Add(Ui.Labeled("Action", cbAct));
        filters.Children.Add(chkFailedOnly);
        filters.Children.Add(Ui.Btn("Apply", (_, _) => Load(), "PrimaryButton", new Thickness(0, 19, 8, 4)));
        filters.Children.Add(Ui.Btn("Reset", (_, _) =>
        {
            txtSearch.Text = ""; dpFrom.SelectedDate = null; dpTo.SelectedDate = null; cbAct.SelectedIndex = 0;
            if (cbOrg != null) cbOrg.SelectedIndex = 0;
            chkFailedOnly.IsChecked = false;
            Load();
        }, "OutlineButton", new Thickness(0, 19, 8, 4)));
        filters.Children.Add(Ui.Btn("Verify Integrity", (_, _) => SafeRun(() =>
        {
            var res = SmartService.VerifyAuditIntegrity();
            integrityHost.Content = Analytics.InsightBanner(
                res.Valid ? $"Audit Chain Verified — Seal {res.Checksum}" : $"Audit Integrity Alert — Seal {res.Checksum}",
                res.Summary, warn: !res.Valid);
            Ui.Toast(res.Valid ? "Audit trail verified intact." : "Audit trail check reported warnings.", !res.Valid);
        }), "OutlineButton", new Thickness(0, 19, 8, 4)));
        filters.Children.Add(Ui.Btn("Export PDF", async (_, _) =>
        {
            var path = Ui.PromptSavePdf("NDFMS_AuditLogs.pdf");
            if (path == null) return;
            try
            {
                var actionText = chkFailedOnly.IsChecked == true ? "Failed Logins Only" : cbAct.SelectedItem?.ToString() ?? "All actions";
                var rows = pg.AllItems.Select(r => new[] { r.DateText, r.Org, r.User, r.Action, r.TableName, r.Details }).ToList();
                var orgHeader = Session.OrgID == null ? "System-Wide" : Session.OrgName;
                await Ui.RunBusyAsync("Exporting PDF...", () => Task.Run(() =>
                    PdfExporter.ExportTable(path, "Audit Activity Report", orgHeader,
                        $"Filter: {actionText}", ["Date", "Organization", "User", "Action", "Module", "Details"],
                        [1.3, 1.1, 1.1, 0.7, 1.0, 2.5], rows, $"Total Entries: {rows.Count}")));
                Audit.LogExport("Audit Activity Report", "PDF", $"Filter={actionText}; Entries={rows.Count}");
                Load();
                Ui.OfferOpenPdf(path, "Audit logs exported to PDF.");
            }
            catch (Exception ex) { Ui.Warn(Ui.FriendlyError(ex)); }
        }, "SecondaryButton", new Thickness(0, 19, 0, 4)));

        var card = new StackPanel();
        card.Children.Add(filters);
        card.Children.Add(pg);
        sp.Children.Add(Ui.Card(card));
        return sp;
    }

    public static UIElement BuildSync()
    {
        var sp = new StackPanel();
        var pg = new PaginatedGrid<AdminService.SyncRow>(360, 10);
        pg.Grid.Columns.Add(Ui.Col("Sync Date", "DateText", 165));
        pg.Grid.Columns.Add(Ui.Col("Organization", "Org", 150));
        pg.Grid.Columns.Add(Ui.Col("Started By", "StartedBy", 150));
        pg.Grid.Columns.Add(Ui.Col("Pushed", "RecordsPushed", 80, true));
        pg.Grid.Columns.Add(Ui.Col("Pulled", "RecordsPulled", 80, true));
        pg.Grid.Columns.Add(Ui.StatusCol("Status", "Result", 110));
        pg.Grid.Columns.Add(Ui.FlexCol("Summary", "Message", 1));

        pg.SetRowHover(s => HoverPanel($"Sync — {s.Result}",
            ("Date", s.DateText),
            ("Organization", s.Org),
            ("Started By", s.StartedBy),
            ("Pushed / Pulled", $"{s.RecordsPushed} / {s.RecordsPulled}"),
            ("Summary", s.Message)));
        pg.SetEmptyState("No Sync History Yet", "Click Sync Now to synchronize offline records with the central server.");

        var cloudBanner = new ContentControl();
        sp.Children.Add(cloudBanner);

        var kpiHost = new ContentControl();
        void Load()
        {
            SafeRun(() =>
            {
                var logs = AdminService.SyncLogs();
                var last = logs.FirstOrDefault();
                int pending = SyncService.PendingCount();
                var cs = ConnectivityService.Current;
                var pal = Ui.ChartPalette();

                cloudBanner.Content = Analytics.InsightBanner(
                    cs.IsOnline ? $"Cloud Connected — {ConnectivityService.SafeHostName()}" : "Offline — Changes Saved Locally",
                    cs.DetailText, warn: !cs.IsOnline);

                kpiHost.Content = Ui.KpiRow(
                    Ui.KpiCard("Synchronization Status", pending == 0 ? "Up to Date" : "Ready to Sync",
                        pending == 0 ? "All records synchronized" : $"{pending} update(s) queued", darkAccent: true,
                        formulaTip: "Counts local changes marked Pending synchronization across all modules."),
                    Ui.KpiCard("Last Synchronization", last == null ? "Not Run" : last.Result,
                        last == null ? "Click Sync Now to synchronize" : last.DateText,
                        formulaTip: "Latest synchronization attempt status and timestamp.", accentStripe: pal[1]),
                    Ui.KpiCard("Cloud Server State", cs.IsOnline ? "Online" : "Offline",
                        cs.IsOnline ? "MonsterASP.NET reachable" : "Local persistence active",
                        formulaTip: "Live reachability of the configured cloud SQL database.", accentStripe: cs.IsOnline ? pal[0] : pal[2])
                );
                pg.SetItems(logs);
            });
        }
        Load();

        sp.Children.Add(kpiHost);

        var parityHost = new ContentControl();
        sp.Children.Add(parityHost);

        var card = new StackPanel();
        var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        bar.Children.Add(Ui.Btn("Sync Now", async (_, _) =>
        {
            try
            {
                SyncService.SyncOutcome? res = null;
                await Ui.RunBusyAsync("Synchronizing...", () => Task.Run(() => res = SyncService.SyncNow()));
                Load();
                if (res != null)
                    Ui.Toast(res.Success ? $"Synchronization complete. Pushed {res.Pushed}, pulled {res.Pulled}." : res.Message, !res.Success);
            }
            catch (Exception ex) { Ui.Warn(Ui.FriendlyError(ex)); }
        }, "PrimaryButton", new Thickness(0, 0, 8, 4)));
        bar.Children.Add(Ui.Btn("Test Cloud Connection", async (_, _) =>
        {
            try
            {
                var cs = await ConnectivityService.ProbeAsync(autoSyncPending: false);
                Load();
                Ui.Toast(cs.IsOnline ? "Cloud server reachable." : "Cloud server unreachable — working offline safely.", !cs.IsOnline);
            }
            catch (Exception ex) { Ui.Warn(Ui.FriendlyError(ex)); }
        }, "SecondaryButton", new Thickness(0, 0, 8, 4)));
        bar.Children.Add(Ui.Btn("Verify Deep Cloud Parity", async (_, _) =>
        {
            try
            {
                ControllerResult<List<SyncService.DeepParityRow>>? parityRes = null;
                await Ui.RunBusyAsync("Comparing Counts, GUIDs, Financials & Foreign Keys...", () => Task.Run(() => parityRes = new SyncBackupController().CompareDeepParity()));
                if (parityRes == null || !parityRes.Ok || parityRes.Data == null)
                {
                    Ui.Warn(parityRes?.Message ?? "Parity check failed.");
                    return;
                }
                var rows = parityRes.Data;
                int mismatches = rows.Count(r => r.Status != "Verified Matched");
                var pGrid = Ui.Grid();
                pGrid.MaxHeight = 290;
                pGrid.Columns.Add(Ui.FlexCol("Area / Financial Metric", "Area", 1.3));
                pGrid.Columns.Add(Ui.Col("Local", "LocalCount", 66, true));
                pGrid.Columns.Add(Ui.Col("Cloud", "CloudCount", 66, true));
                pGrid.Columns.Add(Ui.Col("Missing", "MissingOnCloud", 68, true));
                pGrid.Columns.Add(Ui.Col("Extra", "ExtraOnCloud", 64, true));
                pGrid.Columns.Add(Ui.Col("Local Total", "LocalTotal", 105, true));
                pGrid.Columns.Add(Ui.Col("Cloud Total", "CloudTotal", 105, true));
                pGrid.Columns.Add(Ui.Col("Orphans", "OrphanCount", 68, true));
                pGrid.Columns.Add(Ui.StatusCol("Parity", "Status", 130));
                pGrid.ItemsSource = rows;

                var pStack = new StackPanel();
                pStack.Children.Add(Analytics.InsightBanner(
                    mismatches == 0 ? "100% Deep Cloud Parity Verified (Zero Drift)" : $"Deep Parity Check: {mismatches} area(s) differ",
                    mismatches == 0
                        ? "All 13 tables match live MonsterASP.NET counts, GlobalIDs, financial totals, and zero orphaned foreign keys."
                        : "Run Sync Now to push pending changes or pull missing cloud records.",
                    warn: mismatches > 0));
                pStack.Children.Add(pGrid);
                parityHost.Content = Ui.Card(pStack, new Thickness(0, 0, 0, 12));
                Ui.Toast(mismatches == 0 ? "100% Deep Parity Matched." : $"{mismatches} area(s) differ — see breakdown.", mismatches > 0);
            }
            catch (Exception ex) { Ui.Warn(Ui.FriendlyError(ex)); }
        }, "OutlineButton", new Thickness(0, 0, 8, 4)));
        bar.Children.Add(Ui.Btn("View Last Conflicts", (_, _) => new SyncConflictDialog().ShowDialog(), "OutlineButton", new Thickness(0, 0, 0, 4)));
        card.Children.Add(bar);
        card.Children.Add(pg);
        sp.Children.Add(Ui.Card(card));
        return sp;
    }

    public static UIElement BuildBackup()
    {
        bool isSuper = Session.RoleID == Roles.SuperAdmin;
        var sp = new StackPanel();
        var pal = Ui.ChartPalette();

        string dbSize = "Unknown";
        try
        {
            if (File.Exists(AppConfig.LocalDbPath))
            {
                long kb = new FileInfo(AppConfig.LocalDbPath).Length / 1024;
                dbSize = kb >= 1024 ? $"{kb / 1024.0:0.##} MB" : $"{kb} KB";
            }
        }
        catch { }

        List<FileInfo> snapshots = [];
        try
        {
            snapshots = new DirectoryInfo(AppConfig.SnapshotFolder).GetFiles("auto_before_*.db")
                .OrderByDescending(f => f.LastWriteTime).ToList();
        }
        catch { }

        int pending = SyncService.PendingCount();
        var cs = ConnectivityService.Current;

        sp.Children.Add(Ui.KpiRow(
            Ui.KpiCard("Local Data Store", dbSize, "Encrypted offline database copy", darkAccent: true),
            Ui.KpiCard("Cloud Backup Status", cs.IsOnline ? "Connected" : "Offline", ConnectivityService.SafeHostName(), accentStripe: pal[1]),
            Ui.KpiCard("Auto Safety Snapshots", snapshots.Count.ToString(),
                snapshots.Count > 0 ? $"Latest: {snapshots[0].LastWriteTime:MMM dd, h:mm tt}" : "Created before every sync/restore", accentStripe: pal[3]),
            Ui.KpiCard("Pending Sync Items", pending.ToString(),
                pending == 0 ? "All records backed up in cloud" : "Click Sync Now before restoring", accentStripe: pal[2])
        ));

        var split = new Grid();
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });

        var leftCard = new StackPanel();
        leftCard.Children.Add(Ui.SectionTitle("Backup & Recovery Controls"));
        leftCard.Children.Add(new TextBlock
        {
            Text = isSuper
                ? "Create a portable backup file of the local database, restore from a previous backup (saves an automatic safety snapshot first), or roll back to the latest safety snapshot."
                : "Create a portable safety backup file of your local database. Full system restore and snapshot rollback are restricted to the Super Admin.",
            Foreground = Ui.Br("BrushMutedText"),
            Margin = new Thickness(0, 0, 0, 14),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13
        });

        var verifyHost = new ContentControl();
        var histPg = new PaginatedGrid<SyncService.BackupHistoryRow>(255, 8);
        histPg.Grid.Columns.Add(Ui.Col("Created", "CreatedAt", 135));
        histPg.Grid.Columns.Add(Ui.FlexCol("Backup File", "FileName", 1.1));
        histPg.Grid.Columns.Add(Ui.Col("Size", "SizeText", 72, true));
        histPg.Grid.Columns.Add(Ui.Col("SHA-256", "ChecksumShort", 110));
        histPg.Grid.Columns.Add(Ui.Col("Created By", "CreatedByName", 110));
        histPg.SetEmptyState("No Backup History", "Create a verified backup to record its SHA-256 checksum.");

        void LoadBackupHistory()
        {
            var res = new SyncBackupController().ListBackupHistory();
            if (res.Ok && res.Data != null) histPg.SetItems(res.Data);
        }
        LoadBackupHistory();

        var btns = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        btns.Children.Add(Ui.Btn("Create Backup File", (_, _) =>
        {
            var dlg = new SaveFileDialog { Filter = "Backup File (*.db)|*.db", FileName = $"NDFMS_Backup_{DateTime.Now:yyyyMMdd_HHmm}.db", InitialDirectory = SyncService.BackupFolder };
            if (dlg.ShowDialog() != true) return;
            var res = new SyncBackupController().BackupTo(dlg.FileName);
            if (!res.Ok) Ui.Warn(res.Message);
            else { LoadBackupHistory(); Ui.Toast("Backup saved, checksummed, and verified."); }
        }, "PrimaryButton", new Thickness(0, 0, 8, 6)));

        btns.Children.Add(Ui.Btn("Verify Backup", (_, _) =>
        {
            var dlg = new OpenFileDialog { Filter = "Backup File (*.db)|*.db" };
            if (dlg.ShowDialog() != true) return;
            var res = new SyncBackupController().VerifyBackup(dlg.FileName);
            if (!res.Ok) { Ui.Warn(res.Message); return; }
            verifyHost.Content = Analytics.InsightBanner(
                res.Data.Valid ? "Backup File Verified Intact (Integrity, FK & SHA-256)" : "Backup Verification Failed",
                res.Data.Summary, warn: !res.Data.Valid);
            Ui.Toast(res.Data.Valid ? "Backup file verified intact." : "Backup file check failed.", !res.Data.Valid);
        }, "SecondaryButton", new Thickness(0, 0, 8, 6)));

        if (isSuper)
        {
            btns.Children.Add(Ui.Btn("Test Restore (Sandbox)", (_, _) =>
            {
                var dlg = new OpenFileDialog { Filter = "Backup File (*.db)|*.db" };
                if (dlg.ShowDialog() != true) return;
                var res = new SyncBackupController().TestRestore(dlg.FileName);
                if (!res.Ok) { Ui.Warn(res.Message); return; }
                verifyHost.Content = Analytics.InsightBanner(
                    res.Data.Passed ? "Isolated Test Restore Passed" : "Isolated Test Restore Failed",
                    res.Data.Report, warn: !res.Data.Passed);
                Ui.Toast(res.Data.Passed ? "Test restore passed in temporary sandbox." : "Test restore failed.", !res.Data.Passed);
            }, "OutlineButton", new Thickness(0, 0, 8, 6)));

            btns.Children.Add(Ui.Btn("Restore Backup (Preview)", (_, _) =>
            {
                var dlg = new OpenFileDialog { Filter = "Backup File (*.db)|*.db" };
                if (dlg.ShowDialog() != true) return;
                var prev = new SyncBackupController().GetRestorePreview(dlg.FileName);
                if (!prev.Ok || prev.Data == null) { Ui.Warn(prev.Message); return; }
                if (new RestorePreviewDialog(prev.Data).ShowDialog() != true) return;

                var res = new SyncBackupController().RestoreFrom(dlg.FileName);
                if (!res.Ok) Ui.Warn(res.Message);
                else (Application.Current.MainWindow as MainWindow)?.ForceLogout("Database restored & verified intact. Please log in again.");
            }, "DangerButton", new Thickness(0, 0, 8, 6)));

            if (SyncService.HasSafetySnapshot())
            {
                btns.Children.Add(Ui.Btn("Rollback Safety Snapshot", (_, _) =>
                {
                    if (!Ui.Confirm("Revert local data back to the latest automatic pre-sync / pre-restore snapshot and return to Login?")) return;
                    var res = new SyncBackupController().RollbackLastSnapshot();
                    if (!res.Ok) Ui.Warn(res.Message);
                    else (Application.Current.MainWindow as MainWindow)?.ForceLogout("Local database rolled back to the last safety snapshot. Please log in again.");
                }, "OutlineButton", new Thickness(0, 0, 0, 6)));
            }
        }
        leftCard.Children.Add(btns);
        leftCard.Children.Add(verifyHost);

        leftCard.Children.Add(Ui.SectionTitle("Automatic Safety Snapshots"));
        if (snapshots.Count == 0)
        {
            leftCard.Children.Add(new TextBlock { Text = "No automatic snapshots yet. One is saved automatically before each cloud sync or restore.", FontSize = 12, Foreground = Ui.Br("BrushMutedText"), TextWrapping = TextWrapping.Wrap });
        }
        else
        {
            foreach (var fi in snapshots)
            {
                leftCard.Children.Add(new Border
                {
                    Background = Ui.Br("BrushMint"),
                    BorderBrush = Ui.Br("BrushBorder"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(10, 7, 10, 7),
                    Margin = new Thickness(0, 0, 0, 6),
                    Child = new TextBlock
                    {
                        Text = $"{fi.Name}   •   {fi.Length / 1024} KB   •   {fi.LastWriteTime:MMM dd, yyyy h:mm tt}",
                        FontSize = 12,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = Ui.Br("BrushDeepest")
                    }
                });
            }
        }
        split.Children.Add(Ui.Card(leftCard, new Thickness(0)));

        var rightCard = new StackPanel();
        rightCard.Children.Add(Ui.SectionTitle("Recent Sync & Backup Activity"));
        rightCard.Children.Add(histPg);

        var rightBorder = Ui.Card(rightCard, new Thickness(0));
        Grid.SetColumn(rightBorder, 2);
        split.Children.Add(rightBorder);

        sp.Children.Add(split);
        return sp;
    }
}
