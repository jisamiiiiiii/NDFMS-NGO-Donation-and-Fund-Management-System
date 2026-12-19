using NDFMS.Controllers;
using NDFMS.Models;
using NDFMS.Services;
using System.Windows;
using System.Windows.Controls;

namespace NDFMS.Views;

public static class FinanceViews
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
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(116) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.Children.Add(new TextBlock { Text = lbl, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Ui.Br("BrushMutedText") });
            var tv = new TextBlock { Text = val, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Ui.Br("BrushDeepest"), TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(tv, 1);
            g.Children.Add(tv);
            sp.Children.Add(g);
        }
        return sp;
    }

    static DataGridTextColumn MoneyCol(string header, string path, double width) => new()
    {
        Header = header,
        Binding = new System.Windows.Data.Binding(path) { StringFormat = "₱#,##0.00", Mode = System.Windows.Data.BindingMode.OneWay },
        Width = width
    };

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

    static void PrintDonationReceipt(DonationService.DonationRow d)
    {
        try
        {
            var path = Ui.PromptSavePdf($"Receipt_{d.ReferenceNo}.pdf");
            if (path == null) return;
            PdfExporter.ExportDocument(path, "OFFICIAL CASH DONATION RECEIPT", d.ReferenceNo, Session.OrgName,
            [
                ("Donor Name", d.DonorName),
                ("Date Received", d.DateText),
                ("Fund Classification", d.Classification),
                ("Designated Program", d.DesignatedProgramName),
                ("Status", d.Status),
                ("Remarks", string.IsNullOrEmpty(d.Remarks) ? "-" : d.Remarks)
            ], "Cash Amount Received", d.AmountText, "Recorded By", d.RecordedByName, "Authorized Representative", Session.OrgName, d.SealCode);
            Audit.LogExport("Donation Receipt", "PDF", $"Reference={d.ReferenceNo}; Amount={d.AmountText}");
            Ui.OfferOpenPdf(path, "Donation receipt PDF saved.");
        }
        catch (Exception ex) { Ui.Warn(Ui.FriendlyError(ex)); }
    }

    static void PrintDisbursementVoucher(ExpenseService.DisbursementRow d)
    {
        try
        {
            var path = Ui.PromptSavePdf($"Voucher_{d.VoucherNo}.pdf");
            if (path == null) return;
            PdfExporter.ExportDocument(path, "OFFICIAL CASH DISBURSEMENT VOUCHER", d.VoucherNo, Session.OrgName,
            [
                ("Expense Request No.", d.RequestNo),
                ("Release Date", d.DateText),
                ("Program", d.ProgramName),
                ("Category", d.CategoryName),
                ("Requested By", d.RequestedByName),
                ("Remarks", string.IsNullOrEmpty(d.Remarks) ? "-" : d.Remarks)
            ], "Cash Amount Disbursed", d.AmountText, "Released By (Finance Officer)", d.ReleasedByName, "Received By", d.RequestedByName, d.SealCode);
            Audit.LogExport("Disbursement Voucher", "PDF", $"Voucher={d.VoucherNo}; Request={d.RequestNo}; Amount={d.AmountText}");
            Ui.OfferOpenPdf(path, "Disbursement voucher PDF saved.");
        }
        catch (Exception ex) { Ui.Warn(Ui.FriendlyError(ex)); }
    }

    public static UIElement BuildDashboard(Action<string> navigate)
    {
        var sp = new StackPanel();
        var donations = DonationService.List();
        var recorded = donations.Where(d => d.Status == "Recorded").ToList();
        var recordedTotal = recorded.Sum(d => d.Amount);
        var unallocTotal = AllocationService.TotalUnallocatedGeneral();
        var balances = ProgramService.ListWithBalances();
        var totalFundBal = balances.Sum(b => b.FundBalance);
        var totalAvail = balances.Sum(b => b.AvailableBalance);
        var approvedWaiting = ExpenseService.List(status: "Approved");

        var pal = Ui.ChartPalette();
        sp.Children.Add(Ui.KpiRow(
            Ui.KpiCard("Total Cash Donations", Fmt.Peso(recordedTotal), $"{recorded.Count} Recorded • {donations.Count(d => d.IsVoided)} Voided",
                darkAccent: true, formulaTip: "Sum of all Recorded (non-voided) cash donations received.", onClick: () => navigate("Donations")),
            Ui.KpiCard("Unallocated General Funds", Fmt.Peso(unallocTotal), unallocTotal > 0 ? "Ready for allocation" : "Fully allocated",
                formulaTip: "General donations received minus active manual allocations.", onClick: () => navigate("Allocations"), accentStripe: pal[1]),
            Ui.KpiCard("Total Fund Balance", Fmt.Peso(totalFundBal), $"Available: {Fmt.Peso(totalAvail)}",
                formulaTip: "Fund Balance = Active Allocations − Disbursed. Available = Fund Balance − Committed.", onClick: () => navigate("Programs"), accentStripe: pal[2]),
            Ui.KpiCard("Ready for Disbursement", approvedWaiting.Count.ToString(), $"{Fmt.Peso(approvedWaiting.Sum(r => r.Amount))} approved",
                formulaTip: "Fully approved requests awaiting cash release.", onClick: () => navigate("Disbursements"), accentStripe: pal[4])
        ));

        decimal restrictedTotal = recorded.Where(d => d.Classification == "Restricted").Sum(d => d.Amount);
        decimal generalTotal = recorded.Where(d => d.Classification == "General").Sum(d => d.Amount);
        decimal totalDisbursed = balances.Sum(b => b.Disbursed);
        int lowCount = balances.Count(b => b.IsLowBalance);

        sp.Children.Add(Ui.KpiRow(
            Ui.KpiCard("Restricted Donations", Fmt.Peso(restrictedTotal), $"{recorded.Count(d => d.Classification == "Restricted")} designated donation(s)",
                formulaTip: "Donations directly designated to specific programs.", onClick: () => navigate("Donations"), accentStripe: pal[0]),
            Ui.KpiCard("General Pool Donations", Fmt.Peso(generalTotal), $"{recorded.Count(d => d.Classification == "General")} flexible donation(s)",
                formulaTip: "Unrestricted general cash gifts distributed across programs.", onClick: () => navigate("Allocations"), accentStripe: pal[1]),
            Ui.KpiCard("Total Cash Disbursed", Fmt.Peso(totalDisbursed), $"{balances.Count(b => b.Disbursed > 0)} active spending program(s)",
                formulaTip: "Cumulative cash released across all disbursements.", onClick: () => navigate("Transaction Ledger"), accentStripe: pal[2]),
            Ui.KpiCard("Low-Balance Programs", lowCount.ToString(), lowCount > 0 ? "Below 15% balance remaining" : "All active programs healthy",
                formulaTip: "Active programs whose available balance fell below 15% of allocated funds.", onClick: () => navigate("Programs"), accentStripe: lowCount > 0 ? Ui.Br("BrushGold") : pal[3])
        ));

        sp.Children.Add(Analytics.InsightBanner("Finance Weekly Digest", SmartService.GetExecutiveDigest()));

        var lowPrograms = balances.Where(b => b.IsLowBalance).ToList();
        if (lowPrograms.Count > 0)
        {
            sp.Children.Add(Analytics.InsightBanner("Low Program Balance Alert (Under 15% of Budget Left) — Click to View Programs",
                string.Join(", ", lowPrograms.Select(p => $"{p.ProgramCode} ({p.AvailableText})")),
                warn: true, onClick: () => navigate("Programs")));
        }

        var quick = new WrapPanel { Margin = new Thickness(0, 0, 0, 14) };
        quick.Children.Add(Ui.Btn("+ Record Donation", (_, _) =>
        {
            var dlg = new RecordDonationDialog();
            if (dlg.ShowDialog() == true)
            {
                if (dlg.OpenAllocateAfterSave)
                    new AllocateGeneralDialog().ShowDialog();
                navigate("Dashboard");
            }
        }, "PrimaryButton", new Thickness(0, 0, 8, 6)));
        quick.Children.Add(Ui.Btn("Allocate General Funds", (_, _) => { if (new AllocateGeneralDialog().ShowDialog() == true) navigate("Dashboard"); }, "SecondaryButton", new Thickness(0, 0, 8, 6)));
        quick.Children.Add(Ui.Btn("Smart Suggest Split", (_, _) => { if (new SmartSuggestAllocationDialog().ShowDialog() == true) navigate("Dashboard"); }, "OutlineButton", new Thickness(0, 0, 8, 6)));
        quick.Children.Add(Ui.Btn("Disbursements", (_, _) => navigate("Disbursements"), "OutlineButton", new Thickness(0, 0, 8, 6)));
        quick.Children.Add(Ui.Btn("Reports & Board Pack", (_, _) => navigate("Reports"), "OutlineButton", new Thickness(0, 0, 8, 6)));
        sp.Children.Add(quick);

        var charts = new Grid { Margin = new Thickness(0, 0, 0, 14) };
        charts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.25, GridUnitType.Star) });
        charts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        charts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var compItems = balances.OrderByDescending(b => b.Allocated).Take(5)
            .Select(b => ($"{b.ProgramCode} — {b.ProgramName}", b.Allocated, b.AllocatedText, b.Disbursed + b.Committed, Fmt.Peso(b.Disbursed + b.Committed)))
            .ToList();
        charts.Children.Add(Analytics.ComparisonBarChartCard(
            "Program Budgets: Allocated vs Utilization",
            "Allocated funds compared with Disbursed + Committed spend",
            "Allocated", pal[0], "Spent + Committed", pal[2], compItems));

        var restrictedSum = recorded.Where(d => d.Classification == "Restricted").Sum(d => d.Amount);
        var generalSum = recorded.Where(d => d.Classification == "General").Sum(d => d.Amount);
        var classChart = Analytics.DonutChartCard("Donation Classification", "Restricted vs General cash inflow",
        [
            new Analytics.ChartItem("Restricted Funds", restrictedSum, Fmt.Peso(restrictedSum), pal[0]),
            new Analytics.ChartItem("General Funds", generalSum, Fmt.Peso(generalSum), pal[1])
        ], Fmt.Peso(recordedTotal), "Recorded Cash");
        Grid.SetColumn(classChart, 2);
        charts.Children.Add(classChart);
        sp.Children.Add(charts);

        var monthlyCols = recorded
            .GroupBy(d => new DateTime(d.DonationDate.Year, d.DonationDate.Month, 1))
            .OrderBy(g => g.Key)
            .TakeLast(6)
            .Select((g, i) => new Analytics.ChartItem(g.Key.ToString("MMM yy"), g.Sum(x => x.Amount), Fmt.Peso(g.Sum(x => x.Amount)), pal[i % pal.Length]))
            .ToList();
        if (monthlyCols.Count > 0)
        {
            var monthlyCard = Analytics.ColumnChartCard("Monthly Cash Inflow Timeline", "Recorded donations grouped by month", monthlyCols);
            monthlyCard.Margin = new Thickness(0, 0, 0, 14);
            sp.Children.Add(monthlyCard);
        }

        var split = new Grid();
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var donGrid = Ui.Grid();
        donGrid.Height = 250;
        donGrid.ToolTip = "Double-click any row to inspect details & authenticity seal";
        donGrid.Columns.Add(Ui.Col("Ref No.", "ReferenceNo", 115));
        donGrid.Columns.Add(Ui.Col("Date", "DateText", 105));
        donGrid.Columns.Add(Ui.FlexCol("Donor", "DonorName", 1));
        donGrid.Columns.Add(Ui.Col("Amount", "AmountText", 115, true));
        donGrid.Columns.Add(Ui.StatusCol("Status", "Status", 105));
        donGrid.ItemsSource = donations.Take(8).ToList();
        donGrid.MouseDoubleClick += (_, _) =>
        {
            if (donGrid.SelectedItem is DonationService.DonationRow d)
                new DonationDetailsDialog(d).ShowDialog();
        };

        var donPanel = new StackPanel();
        donPanel.Children.Add(Ui.SectionTitle("Recent Donations"));
        donPanel.Children.Add(donGrid);
        split.Children.Add(Ui.Card(donPanel, new Thickness(0)));

        var disbGrid = Ui.Grid();
        disbGrid.Height = 250;
        disbGrid.ToolTip = "Double-click any Approved row to release cash immediately";
        disbGrid.Columns.Add(Ui.Col("Req No.", "RequestNo", 110));
        disbGrid.Columns.Add(Ui.FlexCol("Program", "ProgramName", 1));
        disbGrid.Columns.Add(Ui.Col("Amount", "AmountText", 115, true));
        disbGrid.Columns.Add(Ui.StatusCol("Status", "Status", 105));
        disbGrid.ItemsSource = approvedWaiting;
        disbGrid.MouseDoubleClick += (_, _) =>
        {
            if (disbGrid.SelectedItem is ExpenseService.RequestRow req && new DisburseDialog(req).ShowDialog() == true)
            {
                Ui.Toast($"Cash disbursed for {req.RequestNo}.");
                navigate("Dashboard");
            }
        };

        var disbPanel = new StackPanel();
        disbPanel.Children.Add(Ui.SectionTitle("Awaiting Cash Release (Double-Click to Disburse)"));
        disbPanel.Children.Add(disbGrid);
        var disbCard = Ui.Card(disbPanel, new Thickness(0));
        Grid.SetColumn(disbCard, 2);
        split.Children.Add(disbCard);

        sp.Children.Add(split);
        return sp;
    }

    public static UIElement BuildDonors(bool readOnly)
    {
        var sp = new StackPanel();
        var pg = new PaginatedGrid<DonorService.DonorRow>(380, 10);
        pg.Grid.Columns.Add(Ui.Col("Type", "DonorType", 100));
        pg.Grid.Columns.Add(Ui.FlexCol("Donor Name", "DonorName", 1.2));
        pg.Grid.Columns.Add(Ui.Col("Loyalty Tag", "LoyaltyTag", 122));
        pg.Grid.Columns.Add(Ui.Col("Total Given", "TotalDonatedText", 120, true));
        pg.Grid.Columns.Add(Ui.Col("Contact No.", "ContactNo", 120));
        pg.Grid.Columns.Add(Ui.StatusCol("Status", "Status", 105));

        var txtSearch = Ui.SearchBox("Search donor name or email...", 220);
        var cbType = new ComboBox { Style = (Style)Application.Current.FindResource("ModernComboBox"), Width = 140 };
        foreach (var t in new[] { "All Types", "Individual", "Organization", "Anonymous" }) cbType.Items.Add(t);
        cbType.SelectedIndex = 0;

        var cbStatus = new ComboBox { Style = (Style)Application.Current.FindResource("ModernComboBox"), Width = 120 };
        foreach (var s in new[] { "All", "Active", "Inactive" }) cbStatus.Items.Add(s);
        cbStatus.SelectedIndex = 0;

        var chips = new FilterChipsBar();
        string chipKey = "All";

        static bool IsFollowUp(DonorService.DonorRow d) => d.LoyaltyTag.Contains("Follow", StringComparison.OrdinalIgnoreCase) || d.LoyaltyTag.Contains("60", StringComparison.OrdinalIgnoreCase);
        static bool IsMajor(DonorService.DonorRow d) => d.LoyaltyTag.Contains("Major", StringComparison.OrdinalIgnoreCase);

        void Load()
        {
            var all = DonorService.List(includeInactive: true, search: txtSearch.Text);
            chips.SetChips([
                ("All", "All", all.Count),
                ("Organization", "Organization", all.Count(d => d.DonorType == "Organization")),
                ("Individual", "Individual", all.Count(d => d.DonorType == "Individual")),
                ("Major", "Major Contributor", all.Count(IsMajor)),
                ("FollowUp", "Needs Follow-Up", all.Count(IsFollowUp))
            ], chipKey, new Dictionary<string, string>
            {
                ["FollowUp"] = "Donors who have not contributed in the past 60 or more days."
            });

            var list = all.AsEnumerable();
            var t = cbType.SelectedItem?.ToString();
            if (!string.IsNullOrEmpty(t) && t != "All Types") list = list.Where(d => d.DonorType == t);
            var st = cbStatus.SelectedItem?.ToString();
            if (!string.IsNullOrEmpty(st) && st != "All") list = list.Where(d => d.Status == st);

            if (chipKey == "Organization") list = list.Where(d => d.DonorType == "Organization");
            else if (chipKey == "Individual") list = list.Where(d => d.DonorType == "Individual");
            else if (chipKey == "Major") list = list.Where(IsMajor);
            else if (chipKey == "FollowUp") list = list.Where(IsFollowUp);

            pg.SetItems(list);
        }

        chips.SelectionChanged += key => { chipKey = key; Load(); };

        void EditDonor(DonorService.DonorRow r)
        {
            if (!r.CanEdit) { Ui.Warn("The seeded Anonymous Donor cannot be modified."); return; }
            SafeRun(() =>
            {
                if (new DonorDialog(DonorService.GetById(r.DonorID)).ShowDialog() == true) { Load(); Ui.Toast($"Updated '{r.DonorName}'."); }
            });
        }

        void ToggleDonor(DonorService.DonorRow r)
        {
            if (!r.CanEdit) { Ui.Warn("The seeded Anonymous Donor cannot be deactivated."); return; }
            var next = r.IsActive ? "Inactive" : "Active";
            if (!Ui.Confirm($"Set '{r.DonorName}' status to {next}?")) return;
            try { DonorService.SetStatus(r.DonorID, next); Load(); Ui.Toast($"'{r.DonorName}' is now {next}."); }
            catch (Exception ex) { Ui.Warn(Ui.FriendlyError(ex)); }
        }

        pg.SetRowHover(d => HoverPanel(d.DonorName,
            ("Type", d.DonorType),
            ("Loyalty Tag", d.LoyaltyTag),
            ("Contributions", $"{d.DonationCount} donation(s) • {d.TotalDonatedText}"),
            ("Contact No.", d.ContactNo),
            ("Email", d.Email),
            ("Address", d.Address),
            ("Storage", d.StorageText)));

        if (!readOnly)
        {
            pg.SetRowContextMenu(d =>
            {
                var cm = new ContextMenu();
                cm.Items.Add(CtxItem("View Profile & Gift Timeline", () => new DonorProfileDialog(d.DonorID, Load).ShowDialog()));
                cm.Items.Add(CtxItem("Edit Donor", () => EditDonor(d)));
                cm.Items.Add(CtxItem(d.IsActive ? "Deactivate Donor" : "Activate Donor", () => ToggleDonor(d)));
                return cm;
            });
            pg.Grid.MouseDoubleClick += (_, _) => { if (pg.Grid.SelectedItem is DonorService.DonorRow r) new DonorProfileDialog(r.DonorID, Load).ShowDialog(); };
        }
        else
        {
            pg.Grid.MouseDoubleClick += (_, _) => { if (pg.Grid.SelectedItem is DonorService.DonorRow r) new DonorProfileDialog(r.DonorID).ShowDialog(); };
        }

        pg.SetEmptyState("No Matching Donors", "Add an individual or organization donor or adjust filters.",
            readOnly ? null : "+ Add Donor", readOnly ? null : () => { if (new DonorDialog().ShowDialog() == true) Load(); });

        Load();
        txtSearch.TextChanged += (_, _) => Load();
        cbType.SelectionChanged += (_, _) => Load();
        cbStatus.SelectionChanged += (_, _) => Load();

        var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        bar.Children.Add(Ui.Labeled("Search", txtSearch));
        bar.Children.Add(Ui.Labeled("Donor Type", cbType));
        bar.Children.Add(Ui.Labeled("Status", cbStatus));
        if (!readOnly)
        {
            bar.Children.Add(Ui.Btn("+ Add Donor", (_, _) => { if (new DonorDialog().ShowDialog() == true) Load(); }, "PrimaryButton", new Thickness(0, 19, 8, 4)));
            bar.Children.Add(Ui.Btn("View Profile & Duplicates", (_, _) =>
            {
                if (pg.Grid.SelectedItem is not DonorService.DonorRow r) { Ui.Warn("Select a donor first."); return; }
                new DonorProfileDialog(r.DonorID, Load).ShowDialog();
            }, "SecondaryButton", new Thickness(0, 19, 8, 4)));
            bar.Children.Add(Ui.Btn("Edit", (_, _) =>
            {
                if (pg.Grid.SelectedItem is not DonorService.DonorRow r) { Ui.Warn("Select a donor first."); return; }
                EditDonor(r);
            }, "OutlineButton", new Thickness(0, 19, 8, 4)));
            bar.Children.Add(Ui.Btn("Activate / Deactivate", (_, _) =>
            {
                if (pg.Grid.SelectedItem is not DonorService.DonorRow r) { Ui.Warn("Select a donor first."); return; }
                ToggleDonor(r);
            }, "OutlineButton", new Thickness(0, 19, 0, 4)));
        }
        else
        {
            bar.Children.Add(Ui.Btn("View Profile", (_, _) =>
            {
                if (pg.Grid.SelectedItem is not DonorService.DonorRow r) { Ui.Warn("Select a donor first."); return; }
                new DonorProfileDialog(r.DonorID).ShowDialog();
            }, "SecondaryButton", new Thickness(0, 19, 8, 4)));
            bar.Children.Add(new TextBlock
            {
                Text = "Read-only directory view",
                Foreground = Ui.Br("BrushMutedText"),
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(8, 0, 0, 10)
            });
        }

        var card = new StackPanel();
        card.Children.Add(bar);
        card.Children.Add(chips);
        card.Children.Add(pg);
        sp.Children.Add(Ui.Card(card));
        return sp;
    }

    public static UIElement BuildDonations()
    {
        var sp = new StackPanel();
        var pg = new PaginatedGrid<DonationService.DonationRow>(360, 10);
        pg.Grid.Columns.Add(Ui.Col("Reference No.", "ReferenceNo", 120));
        pg.Grid.Columns.Add(Ui.Col("Date", "DateText", 110));
        pg.Grid.Columns.Add(Ui.FlexCol("Donor", "DonorName", 1.2));
        pg.Grid.Columns.Add(Ui.Col("Amount", "AmountText", 120, true));
        pg.Grid.Columns.Add(Ui.Col("Classification", "Classification", 100));
        pg.Grid.Columns.Add(Ui.FlexCol("Designated Program", "DesignatedProgramName", 1));
        pg.Grid.Columns.Add(Ui.Col("Unallocated", "UnallocatedText", 115, true));
        pg.Grid.Columns.Add(Ui.StatusCol("Status", "Status", 110));

        var txtSearch = Ui.SearchBox("Search ref no. or donor...", 195);
        var dpFrom = new DatePicker { Style = (Style)Application.Current.FindResource("ModernDatePicker"), Width = 135 };
        var dpTo = new DatePicker { Style = (Style)Application.Current.FindResource("ModernDatePicker"), Width = 135 };
        var cbClass = new ComboBox { Style = (Style)Application.Current.FindResource("ModernComboBox"), Width = 115 };
        foreach (var c in new[] { "All", "Restricted", "General" }) cbClass.Items.Add(c);
        cbClass.SelectedIndex = 0;

        var cbProg = new ComboBox { Style = (Style)Application.Current.FindResource("ModernComboBox"), Width = 160, DisplayMemberPath = "ProgramName" };
        var allPrograms = new List<Models.Program> { new() { ProgramID = 0, ProgramName = "All Programs" } };
        allPrograms.AddRange(ProgramService.List());
        cbProg.ItemsSource = allPrograms;
        cbProg.SelectedIndex = 0;

        var cbStatus = new ComboBox { Style = (Style)Application.Current.FindResource("ModernComboBox"), Width = 110 };
        foreach (var s in new[] { "All", "Recorded", "Voided" }) cbStatus.Items.Add(s);
        cbStatus.SelectedIndex = 0;

        var chips = new FilterChipsBar();
        string chipKey = "All";

        void RecordNew()
        {
            var dlg = new RecordDonationDialog();
            if (dlg.ShowDialog() == true)
            {
                Load();
                Ui.Toast("Cash donation recorded.");
                if (dlg.OpenAllocateAfterSave && new AllocateGeneralDialog().ShowDialog() == true)
                {
                    Load();
                    Ui.Toast("General funds allocated.");
                }
            }
        }

        void VoidDonation(DonationService.DonationRow d)
        {
            if (!d.CanVoid) { Ui.Warn("This donation is already Voided."); return; }
            SafeRun(() =>
            {
                var impacts = DonationService.VoidImpactPreview(d.DonationID);
                string? impactText = impacts.Count == 0 ? null : string.Join("\n", impacts.Select(x => $"{x.ProgramName}: Available {Fmt.Peso(x.BeforeAvail)} → {Fmt.Peso(x.AfterAvail)}"));
                if (new ReasonPromptDialog($"Void Donation {d.ReferenceNo}",
                    "Voiding reverses linked allocations and is blocked if any program's Available Balance drops below ₱0.00.",
                    "Void Donation", reason => DonationService.Void(d.DonationID, reason), impactText).ShowDialog() == true)
                { Load(); Ui.Toast($"Donation {d.ReferenceNo} voided."); }
            });
        }

        void Load()
        {
            int? pid = (cbProg.SelectedItem as Models.Program)?.ProgramID;
            var all = DonationService.List(dpFrom.SelectedDate, dpTo.SelectedDate,
                cbClass.SelectedItem?.ToString(), pid, cbStatus.SelectedItem?.ToString(), txtSearch.Text);
            chips.SetChips([
                ("All", "All", all.Count),
                ("Recorded", "Recorded", all.Count(d => d.Status == "Recorded")),
                ("Restricted", "Restricted", all.Count(d => d.Classification == "Restricted")),
                ("General", "General", all.Count(d => d.Classification == "General")),
                ("Voided", "Voided", all.Count(d => d.IsVoided))
            ], chipKey);

            var filtered = chipKey switch
            {
                "Recorded" => all.Where(d => d.Status == "Recorded"),
                "Restricted" => all.Where(d => d.Classification == "Restricted"),
                "General" => all.Where(d => d.Classification == "General"),
                "Voided" => all.Where(d => d.IsVoided),
                _ => all
            };
            pg.SetItems(filtered);
        }

        chips.SelectionChanged += key => { chipKey = key; Load(); };

        pg.SetRowHover(d => HoverPanel($"{d.ReferenceNo} — {d.AmountText}",
            ("Authenticity Seal", d.SealCode),
            ("Donor", d.DonorName),
            ("Date", d.DateText),
            ("Type / Program", $"{d.Classification} • {d.DesignatedProgramName}"),
            ("Recorded By", d.RecordedByName),
            ("Remarks", string.IsNullOrEmpty(d.Remarks) ? "-" : d.Remarks),
            ("Void Reason", d.IsVoided ? d.VoidReason : ""),
            ("Storage", d.StorageText)));

        pg.SetRowContextMenu(d =>
        {
            var cm = new ContextMenu();
            cm.Items.Add(CtxItem("View Details & Timeline", () => new DonationDetailsDialog(d).ShowDialog()));
            cm.Items.Add(CtxItem("Print Receipt PDF", () => PrintDonationReceipt(d)));
            if (d.CanVoid) cm.Items.Add(CtxItem("Correct (Void & Re-record)", () => { if (new CorrectDonationDialog(d).ShowDialog() == true) { Load(); Ui.Toast("Corrected donation entry recorded."); } }));
            if (d.CanVoid) cm.Items.Add(CtxItem("Void Donation", () => VoidDonation(d)));
            return cm;
        });

        pg.SetEmptyState("No Cash Donations Recorded", "Record your first cash donation or clear active filters.", "+ Record Donation", RecordNew);

        Load();
        txtSearch.TextChanged += (_, _) => Load();
        cbClass.SelectionChanged += (_, _) => Load();
        cbProg.SelectionChanged += (_, _) => Load();
        cbStatus.SelectionChanged += (_, _) => Load();
        pg.Grid.MouseDoubleClick += (_, _) => { if (pg.Grid.SelectedItem is DonationService.DonationRow d) new DonationDetailsDialog(d).ShowDialog(); };

        var filters = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        filters.Children.Add(Ui.Labeled("Search", txtSearch));
        filters.Children.Add(Ui.Labeled("From Date", dpFrom));
        filters.Children.Add(Ui.Labeled("To Date", dpTo));
        filters.Children.Add(Ui.Labeled("Classification", cbClass));
        filters.Children.Add(Ui.Labeled("Program", cbProg));
        filters.Children.Add(Ui.Labeled("Status", cbStatus));
        filters.Children.Add(Ui.Btn("Apply", (_, _) => Load(), "SecondaryButton", new Thickness(0, 19, 6, 4)));
        filters.Children.Add(Ui.Btn("Reset", (_, _) =>
        {
            txtSearch.Text = ""; dpFrom.SelectedDate = null; dpTo.SelectedDate = null;
            cbClass.SelectedIndex = 0; cbProg.SelectedIndex = 0; cbStatus.SelectedIndex = 0; chipKey = "All";
            Load();
        }, "OutlineButton", new Thickness(0, 19, 0, 4)));

        var actions = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        actions.Children.Add(Ui.Btn("+ Record Donation", (_, _) => RecordNew(), "PrimaryButton", new Thickness(0, 0, 8, 4)));
        actions.Children.Add(Ui.Btn("View Details", (_, _) =>
        {
            if (pg.Grid.SelectedItem is not DonationService.DonationRow d) { Ui.Warn("Select a donation first."); return; }
            new DonationDetailsDialog(d).ShowDialog();
        }, "OutlineButton", new Thickness(0, 0, 8, 4)));
        actions.Children.Add(Ui.Btn("Print Receipt PDF", (_, _) =>
        {
            if (pg.Grid.SelectedItem is not DonationService.DonationRow d) { Ui.Warn("Select a donation first."); return; }
            PrintDonationReceipt(d);
        }, "SecondaryButton", new Thickness(0, 0, 8, 4)));
        actions.Children.Add(Ui.Btn("Correct Entry", (_, _) =>
        {
            if (pg.Grid.SelectedItem is not DonationService.DonationRow d) { Ui.Warn("Select a donation first."); return; }
            if (!d.CanVoid) { Ui.Warn("Only active Recorded donations can be corrected via void and re-record."); return; }
            if (new CorrectDonationDialog(d).ShowDialog() == true) { Load(); Ui.Toast("Corrected donation entry recorded."); }
        }, "OutlineButton", new Thickness(0, 0, 8, 4)));
        actions.Children.Add(Ui.Btn("Void Donation", (_, _) =>
        {
            if (pg.Grid.SelectedItem is not DonationService.DonationRow d) { Ui.Warn("Select a donation first."); return; }
            VoidDonation(d);
        }, "DangerButton", new Thickness(0, 0, 8, 4)));
        actions.Children.Add(Ui.Btn("Export PDF", async (_, _) =>
        {
            var path = Ui.PromptSavePdf("NDFMS_Donations.pdf");
            if (path == null) return;
            try
            {
                var list = pg.AllItems.ToList();
                var cls = cbClass.SelectedItem?.ToString() ?? "All";
                var st = cbStatus.SelectedItem?.ToString() ?? "All";
                await Ui.RunBusyAsync("Exporting PDF...", () => Task.Run(() =>
                {
                    var rows = list.Select(d => new[] { d.ReferenceNo, d.DateText, d.DonorName, d.AmountText, d.Classification, d.DesignatedProgramName, d.Status });
                    PdfExporter.ExportTable(path, "Cash Donations Ledger", Session.OrgName,
                        $"Classification: {cls} | Status: {st}",
                        ["Reference No.", "Date", "Donor", "Amount", "Type", "Program", "Status"],
                        [1.1, 1.0, 1.6, 1.1, 0.9, 1.4, 0.8], rows,
                        $"Total Recorded Donations: {Fmt.Peso(list.Where(x => x.Status == "Recorded").Sum(x => x.Amount))}  ({list.Count} records)");
                }));
                Ui.OfferOpenPdf(path, "Donation records exported to PDF.");
            }
            catch (Exception ex) { Ui.Warn(Ui.FriendlyError(ex)); }
        }, "OutlineButton", new Thickness(0, 0, 0, 4)));

        var card = new StackPanel();
        card.Children.Add(filters);
        card.Children.Add(actions);
        card.Children.Add(chips);
        card.Children.Add(pg);
        sp.Children.Add(Ui.Card(card));
        return sp;
    }

    public static UIElement BuildPrograms(bool canManage)
    {
        var sp = new StackPanel();
        var pg = new PaginatedGrid<ProgramService.ProgramRow>(380, 10);
        pg.Grid.Columns.Add(Ui.Col("Code", "ProgramCode", 95));
        pg.Grid.Columns.Add(Ui.FlexCol("Program Name", "ProgramName", 1.2));
        pg.Grid.Columns.Add(Ui.Col("Allocated", "AllocatedText", 112, true));
        pg.Grid.Columns.Add(Ui.Col("Disbursed", "DisbursedText", 112, true));
        pg.Grid.Columns.Add(Ui.Col("Fund Balance", "FundBalanceText", 115, true));
        pg.Grid.Columns.Add(Ui.Col("Available", "AvailableText", 115, true));
        pg.Grid.Columns.Add(Ui.UtilizationCol(140));
        pg.Grid.Columns.Add(Ui.Col("Runway", "RunwayText", 122));
        pg.Grid.Columns.Add(Ui.StatusCol("Status", "Status", 100));

        var txtSearch = Ui.SearchBox("Search code or program...", 220);
        var cbStatus = new ComboBox { Style = (Style)Application.Current.FindResource("ModernComboBox"), Width = 120 };
        foreach (var s in new[] { "All", "Active", "Closed" }) cbStatus.Items.Add(s);
        cbStatus.SelectedIndex = 0;

        var chips = new FilterChipsBar();
        string chipKey = "All";
        var lowHint = Analytics.InsightBanner("Low Balance Filter",
            "Showing active programs with less than 15% of their allocated budget remaining. Consider allocating General funds to replenish them.",
            warn: true);
        lowHint.Visibility = Visibility.Collapsed;

        void Load()
        {
            var all = ProgramService.ListWithBalances();
            chips.SetChips([
                ("All", "All", all.Count),
                ("Active", "Active", all.Count(p => p.IsActive)),
                ("Low", "Low Balance", all.Count(p => p.IsLowBalance)),
                ("Closed", "Closed", all.Count(p => !p.IsActive))
            ], chipKey, new Dictionary<string, string>
            {
                ["All"] = "Show all programs (Active and Closed).",
                ["Active"] = "Show currently active programs.",
                ["Low"] = "Active programs with less than 15% of their allocated budget remaining.",
                ["Closed"] = "Show closed programs with ₱0.00 remaining balance."
            });
            lowHint.Visibility = chipKey == "Low" ? Visibility.Visible : Visibility.Collapsed;

            var list = all.AsEnumerable();
            var st = cbStatus.SelectedItem?.ToString();
            if (!string.IsNullOrEmpty(st) && st != "All") list = list.Where(p => p.Status == st);
            if (chipKey == "Active") list = list.Where(p => p.IsActive);
            else if (chipKey == "Low") list = list.Where(p => p.IsLowBalance);
            else if (chipKey == "Closed") list = list.Where(p => !p.IsActive);

            if (!string.IsNullOrWhiteSpace(txtSearch.Text))
            {
                var q = txtSearch.Text.Trim().ToLower();
                list = list.Where(p => p.ProgramName.ToLower().Contains(q) || p.ProgramCode.ToLower().Contains(q));
            }
            pg.SetItems(list);
        }

        chips.SelectionChanged += key => { chipKey = key; Load(); };

        void OpenDetails(ProgramService.ProgramRow p)
            => SafeRun(() => new ProgramDetailsDialog(p, canManage, () => { Load(); Ui.Toast($"Updated '{p.ProgramName}'."); }).ShowDialog());

        void EditProg(ProgramService.ProgramRow p)
        {
            SafeRun(() =>
            {
                if (new ProgramDialog(ProgramService.GetById(p.ProgramID)).ShowDialog() == true) { Load(); Ui.Toast($"Updated '{p.ProgramName}'."); }
            });
        }

        void ToggleProg(ProgramService.ProgramRow p)
        {
            var next = p.IsActive ? "Closed" : "Active";
            if (next == "Closed")
            {
                try
                {
                    var blockers = ProgramService.GetClosureBlockers(p.ProgramID);
                    if (blockers.Count > 0)
                    {
                        Ui.Warn($"Cannot close '{p.ProgramName}' yet:\n\n• " + string.Join("\n• ", blockers));
                        return;
                    }
                }
                catch (Exception ex) { Ui.Warn(Ui.FriendlyError(ex)); return; }
            }
            if (!Ui.Confirm($"Change '{p.ProgramName}' status to {next}?")) return;
            try { ProgramService.SetStatus(p.ProgramID, next); Load(); Ui.Toast($"'{p.ProgramName}' is now {next}."); }
            catch (Exception ex) { Ui.Warn(Ui.FriendlyError(ex)); }
        }

        pg.SetRowHover(p => HoverPanel($"{p.ProgramCode} — {p.ProgramName}",
            ("Timeline", $"{p.StartDateText} to {p.EndDateText}"),
            ("Allocated / Disbursed", $"{p.AllocatedText} / {p.DisbursedText}"),
            ("Fund Balance", p.FundBalanceText),
            ("Committed (Approved)", p.CommittedText),
            ("Available Balance", p.AvailableText),
            ("Health & Runway", $"{p.HealthText} • {p.RunwayText}"),
            ("Storage", p.StorageText)));

        pg.SetRowContextMenu(p =>
        {
            var cm = new ContextMenu();
            cm.Items.Add(CtxItem("View Details & Allocations", () => OpenDetails(p)));
            if (canManage)
            {
                cm.Items.Add(CtxItem("Edit Program", () => EditProg(p)));
                cm.Items.Add(CtxItem(p.IsActive ? "Close Program" : "Reopen Program", () => ToggleProg(p)));
            }
            return cm;
        });

        pg.SetEmptyState("No Programs Found",
            canManage ? "Create your first program to begin allocating funds." : "No matching programs found.",
            canManage ? "+ Add Program" : null,
            canManage ? () => { if (new ProgramDialog().ShowDialog() == true) Load(); } : null);

        Load();
        txtSearch.TextChanged += (_, _) => Load();
        cbStatus.SelectionChanged += (_, _) => Load();
        pg.Grid.MouseDoubleClick += (_, _) => { if (pg.Grid.SelectedItem is ProgramService.ProgramRow p) OpenDetails(p); };

        var card = new StackPanel();
        var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        bar.Children.Add(Ui.Labeled("Search", txtSearch));
        bar.Children.Add(Ui.Labeled("Status", cbStatus));
        if (canManage)
        {
            bar.Children.Add(Ui.Btn("+ Add Program", (_, _) => { if (new ProgramDialog().ShowDialog() == true) Load(); }, "PrimaryButton", new Thickness(0, 19, 8, 4)));
            bar.Children.Add(Ui.Btn("Edit", (_, _) =>
            {
                if (pg.Grid.SelectedItem is not ProgramService.ProgramRow p) { Ui.Warn("Select a program first."); return; }
                EditProg(p);
            }, "SecondaryButton", new Thickness(0, 19, 8, 4)));
            bar.Children.Add(Ui.Btn("Close / Reopen", (_, _) =>
            {
                if (pg.Grid.SelectedItem is not ProgramService.ProgramRow p) { Ui.Warn("Select a program first."); return; }
                ToggleProg(p);
            }, "DangerButton", new Thickness(0, 19, 0, 4)));
        }
        card.Children.Add(bar);
        card.Children.Add(chips);
        card.Children.Add(lowHint);
        card.Children.Add(pg);
        sp.Children.Add(Ui.Card(card));
        return sp;
    }

    public static UIElement BuildAllocations()
    {
        var sp = new StackPanel();
        var pg = new PaginatedGrid<AllocationService.AllocationRow>(345, 10);
        pg.Grid.Columns.Add(Ui.Col("Date", "DateText", 110));
        pg.Grid.Columns.Add(Ui.Col("Donation Ref", "ReferenceNo", 120));
        pg.Grid.Columns.Add(Ui.FlexCol("Donor", "DonorName", 1));
        pg.Grid.Columns.Add(Ui.FlexCol("Program", "ProgramName", 1.1));
        pg.Grid.Columns.Add(Ui.Col("Amount", "AmountText", 120, true));
        pg.Grid.Columns.Add(Ui.Col("Type", "AllocationType", 85));
        pg.Grid.Columns.Add(Ui.StatusCol("Status", "Status", 105));
        pg.Grid.Columns.Add(Ui.FlexCol("Reverse Reason", "ReverseReason", 1));

        var txtSearch = Ui.SearchBox("Search donation or program...", 210);
        var cbType = new ComboBox { Style = (Style)Application.Current.FindResource("ModernComboBox"), Width = 115 };
        foreach (var t in new[] { "All", "Auto", "Manual" }) cbType.Items.Add(t);
        cbType.SelectedIndex = 0;
        var cbStatus = new ComboBox { Style = (Style)Application.Current.FindResource("ModernComboBox"), Width = 115 };
        foreach (var s in new[] { "All", "Active", "Reversed" }) cbStatus.Items.Add(s);
        cbStatus.SelectedIndex = 0;

        var chips = new FilterChipsBar();
        string chipKey = "All";
        var kpiHost = new ContentControl();

        void ReverseAlloc(AllocationService.AllocationRow row)
        {
            if (row.AllocationType == "Auto") { Ui.Warn("Restricted (Auto) allocations can only be reversed by voiding the donation."); return; }
            if (!row.CanReverse) { Ui.Warn("This allocation is already Reversed."); return; }
            SafeRun(() =>
            {
                var imp = AllocationService.ReverseImpactPreview(row.AllocationID);
                string impactText = $"{imp.ProgramName}: Available {Fmt.Peso(imp.BeforeAvail)} → {Fmt.Peso(imp.AfterAvail)}";
                if (new ReasonPromptDialog($"Reverse Allocation ({row.AmountText})",
                    $"Return {row.AmountText} from '{row.ProgramName}' back to General unallocated funds ({row.ReferenceNo}).",
                    "Reverse Allocation", reason => AllocationService.Reverse(row.AllocationID, reason, row.UpdatedAt), impactText).ShowDialog() == true)
                { Load(); Ui.Toast("Allocation reversed."); }
            });
        }

        void Load()
        {
            var all = AllocationService.List(type: cbType.SelectedItem?.ToString(), status: cbStatus.SelectedItem?.ToString());
            chips.SetChips([
                ("All", "All", all.Count),
                ("Active", "Active", all.Count(a => a.Status == "Active")),
                ("Auto", "Auto · Restricted", all.Count(a => a.AllocationType == "Auto")),
                ("Manual", "Manual · General", all.Count(a => a.AllocationType == "Manual")),
                ("Reversed", "Reversed", all.Count(a => a.Status == "Reversed"))
            ], chipKey, new Dictionary<string, string>
            {
                ["Auto"] = "Automatic 100% allocations created from Restricted cash donations.",
                ["Manual"] = "Manual allocations distributed from the General funds pool."
            });

            var list = chipKey switch
            {
                "Active" => all.Where(a => a.Status == "Active"),
                "Auto" => all.Where(a => a.AllocationType == "Auto"),
                "Manual" => all.Where(a => a.AllocationType == "Manual"),
                "Reversed" => all.Where(a => a.Status == "Reversed"),
                _ => all.AsEnumerable()
            };

            if (!string.IsNullOrWhiteSpace(txtSearch.Text))
            {
                var q = txtSearch.Text.Trim().ToLower();
                list = list.Where(a => a.ReferenceNo.ToLower().Contains(q) || a.ProgramName.ToLower().Contains(q) || a.DonorName.ToLower().Contains(q));
            }
            pg.SetItems(list);
            var unalloc = AllocationService.TotalUnallocatedGeneral();
            kpiHost.Content = Ui.KpiRow(
                Ui.KpiCard("Unallocated General Funds", Fmt.Peso(unalloc), unalloc > 0 ? "Available to distribute to active programs" : "All general funds allocated",
                    darkAccent: true, formulaTip: "Sum of General cash donations not yet allocated to any program."),
                Ui.KpiCard("Active Allocations Total", Fmt.Peso(AllocationService.List(status: "Active").Sum(a => a.AllocatedAmount)), "Restricted and general allocations",
                    formulaTip: "Combined active allocations currently backing program fund balances.")
            );
        }

        chips.SelectionChanged += key => { chipKey = key; Load(); };

        pg.SetRowHover(a => HoverPanel($"{a.ReferenceNo} → {a.ProgramName}",
            ("Date", a.DateText),
            ("Donor", a.DonorName),
            ("Amount", a.AmountText),
            ("Type / Status", $"{a.AllocationType} • {a.Status}"),
            ("Reverse Reason", a.ReverseReason),
            ("Storage", a.StorageText)));

        pg.SetRowContextMenu(a =>
        {
            var cm = new ContextMenu();
            cm.Items.Add(CtxItem("+ Allocate General Funds", () => { if (new AllocateGeneralDialog().ShowDialog() == true) { Load(); Ui.Toast("Funds allocated."); } }));
            cm.Items.Add(CtxItem("Smart Suggest Split", () => { if (new SmartSuggestAllocationDialog().ShowDialog() == true) { Load(); Ui.Toast("Smart allocations applied."); } }));
            if (a.CanReverse && a.AllocationType != "Auto") cm.Items.Add(CtxItem("Reverse Allocation", () => ReverseAlloc(a)));
            return cm;
        });

        pg.SetEmptyState("No Fund Allocations Found", "Allocate General donations to active programs or record Restricted donations.",
            "+ Allocate General Funds", () => { if (new AllocateGeneralDialog().ShowDialog() == true) Load(); });

        Load();
        txtSearch.TextChanged += (_, _) => Load();
        cbType.SelectionChanged += (_, _) => Load();
        cbStatus.SelectionChanged += (_, _) => Load();

        sp.Children.Add(kpiHost);

        var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        bar.Children.Add(Ui.Labeled("Search", txtSearch));
        bar.Children.Add(Ui.Labeled("Type", cbType));
        bar.Children.Add(Ui.Labeled("Status", cbStatus));
        bar.Children.Add(Ui.Btn("+ Allocate General Funds", (_, _) => { if (new AllocateGeneralDialog().ShowDialog() == true) { Load(); Ui.Toast("Funds allocated."); } }, "PrimaryButton", new Thickness(0, 19, 8, 4)));
        bar.Children.Add(Ui.Btn("Smart Suggest Split", (_, _) => { if (new SmartSuggestAllocationDialog().ShowDialog() == true) { Load(); Ui.Toast("Smart allocations applied."); } }, "SecondaryButton", new Thickness(0, 19, 8, 4)));
        bar.Children.Add(Ui.Btn("Reverse Allocation", (_, _) =>
        {
            if (pg.Grid.SelectedItem is not AllocationService.AllocationRow row) { Ui.Warn("Select an allocation first."); return; }
            ReverseAlloc(row);
        }, "DangerButton", new Thickness(0, 19, 0, 4)));

        var card = new StackPanel();
        card.Children.Add(bar);
        card.Children.Add(chips);
        card.Children.Add(pg);
        sp.Children.Add(Ui.Card(card));
        return sp;
    }

    public static UIElement BuildDisbursements()
    {
        var sp = new StackPanel();

        var approvedPg = new PaginatedGrid<ExpenseService.RequestRow>(195, 10);
        approvedPg.Grid.Columns.Add(Ui.Col("Request No.", "RequestNo", 112));
        approvedPg.Grid.Columns.Add(Ui.Col("Date", "DateText", 98));
        approvedPg.Grid.Columns.Add(Ui.FlexCol("Program", "ProgramName", 1.1));
        approvedPg.Grid.Columns.Add(Ui.Col("Category", "CategoryName", 110));
        approvedPg.Grid.Columns.Add(Ui.Col("Approved", "AmountText", 112, true));
        approvedPg.Grid.Columns.Add(Ui.Col("Released", "DisbursedAmountText", 112, true));
        approvedPg.Grid.Columns.Add(Ui.Col("Remaining", "RemainingToDisburseText", 112, true));
        approvedPg.Grid.Columns.Add(Ui.StatusCol("Status", "Status", 132));

        var historyPg = new PaginatedGrid<ExpenseService.DisbursementRow>(210, 10);
        historyPg.Grid.Columns.Add(Ui.Col("Voucher No.", "VoucherNo", 115));
        historyPg.Grid.Columns.Add(Ui.Col("Date", "DateText", 98));
        historyPg.Grid.Columns.Add(Ui.Col("Request No.", "RequestNo", 108));
        historyPg.Grid.Columns.Add(Ui.FlexCol("Program", "ProgramName", 1.0));
        historyPg.Grid.Columns.Add(Ui.Col("Method", "MethodSummary", 135));
        historyPg.Grid.Columns.Add(Ui.Col("Payee", "PayeeName", 125));
        historyPg.Grid.Columns.Add(Ui.Col("Amount", "AmountText", 115, true));
        historyPg.Grid.Columns.Add(Ui.FlexCol("Remarks", "Remarks", 1));

        var txtSearch = Ui.SearchBox("Search voucher, request no., payee, or program...", 260);
        void Load()
        {
            approvedPg.SetItems(ExpenseService.List().Where(r => r.Status is "Approved" or "Partially Disbursed"));
            var disbs = ExpenseService.ListDisbursements().AsEnumerable();
            if (!string.IsNullOrWhiteSpace(txtSearch.Text))
            {
                var q = txtSearch.Text.Trim().ToLower();
                disbs = disbs.Where(d => d.VoucherNo.ToLower().Contains(q) || d.RequestNo.ToLower().Contains(q) ||
                    d.ProgramName.ToLower().Contains(q) || d.PayeeName.ToLower().Contains(q));
            }
            historyPg.SetItems(disbs);
        }

        approvedPg.SetRowHover(r => HoverPanel($"{r.RequestNo} — {r.AmountText}",
            ("Program", r.ProgramName),
            ("Category", r.CategoryName),
            ("Requested By", $"{r.RequestedByName} on {r.DateText}"),
            ("Purpose", r.Purpose),
            ("Storage", r.StorageText)));
        approvedPg.SetRowContextMenu(r =>
        {
            var cm = new ContextMenu();
            cm.Items.Add(CtxItem("Release Cash", () => { if (new DisburseDialog(r).ShowDialog() == true) { Load(); Ui.Toast($"Cash disbursed for {r.RequestNo}."); } }));
            cm.Items.Add(CtxItem("View Request Details", () => new RequestDetailsDialog(r).ShowDialog()));
            return cm;
        });
        approvedPg.SetEmptyState("All Approved Requests Released", "No Approved expense requests are waiting for cash disbursement.");

        historyPg.SetRowHover(d => HoverPanel($"Voucher {d.VoucherNo} — {d.AmountText}",
            ("Authenticity Seal", d.SealCode),
            ("Request No.", d.RequestNo),
            ("Program", d.ProgramName),
            ("Category", d.CategoryName),
            ("Released By", $"{d.ReleasedByName} on {d.DateText}"),
            ("Remarks", string.IsNullOrEmpty(d.Remarks) ? "-" : d.Remarks),
            ("Storage", d.StorageText)));
        historyPg.SetRowContextMenu(d =>
        {
            var cm = new ContextMenu();
            cm.Items.Add(CtxItem("Print Voucher PDF", () => PrintDisbursementVoucher(d)));
            return cm;
        });
        historyPg.SetEmptyState("No Disbursements Recorded", "Released cash vouchers will appear here once disbursed.");

        Load();
        txtSearch.TextChanged += (_, _) => Load();

        approvedPg.Grid.MouseDoubleClick += (_, _) =>
        {
            if (approvedPg.Grid.SelectedItem is ExpenseService.RequestRow req && new DisburseDialog(req).ShowDialog() == true)
            { Load(); Ui.Toast($"Cash disbursed for {req.RequestNo}."); }
        };
        historyPg.Grid.MouseDoubleClick += (_, _) =>
        {
            if (historyPg.Grid.SelectedItem is ExpenseService.DisbursementRow d) PrintDisbursementVoucher(d);
        };

        var card1 = new StackPanel();
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        bar.Children.Add(Ui.SectionTitle("Approved Requests Awaiting Release"));
        bar.Children.Add(Ui.Btn("Release Cash", (_, _) =>
        {
            if (approvedPg.Grid.SelectedItem is not ExpenseService.RequestRow req) { Ui.Warn("Select an Approved request first."); return; }
            if (new DisburseDialog(req).ShowDialog() == true) { Load(); Ui.Toast($"Cash disbursed for {req.RequestNo}."); }
        }, "PrimaryButton", new Thickness(16, -4, 0, 4)));
        card1.Children.Add(bar);
        card1.Children.Add(approvedPg);
        sp.Children.Add(Ui.Card(card1));

        var card2 = new StackPanel();
        var histBar = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        histBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        histBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        histBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        histBar.Children.Add(Ui.SectionTitle("Disbursement History"));
        Grid.SetColumn(txtSearch, 1);
        histBar.Children.Add(txtSearch);
        var btnPrintVoucher = Ui.Btn("Print Voucher PDF", (_, _) =>
        {
            if (historyPg.Grid.SelectedItem is not ExpenseService.DisbursementRow d) { Ui.Warn("Select a disbursement first."); return; }
            PrintDisbursementVoucher(d);
        }, "SecondaryButton", new Thickness(8, 0, 0, 0));
        Grid.SetColumn(btnPrintVoucher, 2);
        histBar.Children.Add(btnPrintVoucher);
        card2.Children.Add(histBar);
        card2.Children.Add(historyPg);
        sp.Children.Add(Ui.Card(card2));
        return sp;
    }

    public static UIElement BuildReports()
    {
        var sp = new StackPanel();
        var cbType = new ComboBox { Style = (Style)Application.Current.FindResource("ModernComboBox"), Width = 260 };
        cbType.Items.Add("Donation Summary Report");
        cbType.Items.Add("Fund Allocation Report");
        cbType.Items.Add("Approved Expenses Report");
        cbType.Items.Add("Remaining Program Balances Report");
        cbType.SelectedIndex = 0;

        var dpFrom = new DatePicker { Style = (Style)Application.Current.FindResource("ModernDatePicker"), Width = 140 };
        var dpTo = new DatePicker { Style = (Style)Application.Current.FindResource("ModernDatePicker"), Width = 140 };

        var analyticsHost = new ContentControl { Margin = new Thickness(0, 0, 0, 14) };
        var pg = new PaginatedGrid<object>(320, 10);
        pg.SetEmptyState("No Report Rows", "No records matched this report and date range.");
        var summaryLbl = new TextBlock { FontSize = 13.5, FontWeight = FontWeights.Bold, Foreground = Ui.Br("BrushForest"), Margin = new Thickness(0, 10, 0, 0) };

        void Load()
        {
            SafeRun(() =>
            {
                if (dpFrom.SelectedDate.HasValue && dpTo.SelectedDate.HasValue && dpFrom.SelectedDate.Value.Date > dpTo.SelectedDate.Value.Date)
                {
                    Ui.Warn("From Date cannot be later than To Date.");
                    return;
                }
                var pal = Ui.ChartPalette();
                pg.Grid.Columns.Clear();
                switch (cbType.SelectedIndex)
                {
                    case 0:
                    {
                        pg.Grid.Columns.Add(Ui.Col("Reference No.", "ReferenceNo", 125));
                        pg.Grid.Columns.Add(Ui.Col("Date", "Date", 110));
                        pg.Grid.Columns.Add(Ui.FlexCol("Donor", "Donor", 1.2));
                        pg.Grid.Columns.Add(Ui.Col("Classification", "Classification", 110));
                        pg.Grid.Columns.Add(Ui.FlexCol("Designated Program", "Program", 1));
                        pg.Grid.Columns.Add(MoneyCol("Amount", "Amount", 125));
                        pg.Grid.Columns.Add(MoneyCol("Unallocated", "Unallocated", 125));
                        pg.Grid.Columns.Add(Ui.StatusCol("Status", "Status", 105));
                        var r0 = ReportService.DonationSummary(dpFrom.SelectedDate, dpTo.SelectedDate);
                        var rec0 = r0.Where(x => x.Status == "Recorded").ToList();
                        var rest = rec0.Where(x => x.Classification == "Restricted").Sum(x => x.Amount);
                        var gen = rec0.Where(x => x.Classification == "General").Sum(x => x.Amount);

                        var g = new Grid();
                        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
                        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        g.Children.Add(Analytics.DonutChartCard("Donation Mix", "Restricted vs General recorded cash",
                        [
                            new Analytics.ChartItem("Restricted", rest, Fmt.Peso(rest), pal[0]),
                            new Analytics.ChartItem("General", gen, Fmt.Peso(gen), pal[1])
                        ], Fmt.Peso(rest + gen), "Recorded"));
                        var topDonors = rec0.GroupBy(x => x.Donor).OrderByDescending(x => x.Sum(y => y.Amount)).Take(5)
                            .Select((grp, i) => new Analytics.ChartItem(grp.Key, grp.Sum(y => y.Amount), Fmt.Peso(grp.Sum(y => y.Amount)), pal[i % pal.Length])).ToList();
                        var right = Analytics.ColumnChartCard("Top Contributors", "Highest recorded contributions", topDonors);
                        Grid.SetColumn(right, 2);
                        g.Children.Add(right);
                        analyticsHost.Content = g;

                        pg.SetItems(r0);
                        summaryLbl.Text = $"Total Recorded Donations: {Fmt.Peso(rec0.Sum(x => x.Amount))}   |   Records: {r0.Count}";
                        break;
                    }
                    case 1:
                    {
                        pg.Grid.Columns.Add(Ui.Col("Date", "Date", 110));
                        pg.Grid.Columns.Add(Ui.Col("Donation Ref", "ReferenceNo", 120));
                        pg.Grid.Columns.Add(Ui.FlexCol("Program", "Program", 1.2));
                        pg.Grid.Columns.Add(Ui.Col("Type", "Type", 90));
                        pg.Grid.Columns.Add(MoneyCol("Allocated", "AllocatedAmount", 130));
                        pg.Grid.Columns.Add(Ui.StatusCol("Status", "Status", 105));
                        pg.Grid.Columns.Add(Ui.FlexCol("Allocated By", "AllocatedBy", 1));
                        var r1 = ReportService.FundAllocation(dpFrom.SelectedDate, dpTo.SelectedDate);
                        var act1 = r1.Where(x => x.Status == "Active").ToList();
                        var autoSum = act1.Where(x => x.Type == "Auto").Sum(x => x.AllocatedAmount);
                        var manSum = act1.Where(x => x.Type == "Manual").Sum(x => x.AllocatedAmount);

                        var g = new Grid();
                        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
                        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        g.Children.Add(Analytics.DonutChartCard("Allocation Source", "Auto (Restricted) vs Manual (General)",
                        [
                            new Analytics.ChartItem("Auto (Restricted)", autoSum, Fmt.Peso(autoSum), pal[0]),
                            new Analytics.ChartItem("Manual (General)", manSum, Fmt.Peso(manSum), pal[1])
                        ], Fmt.Peso(autoSum + manSum), "Active"));
                        var byProg = act1.GroupBy(x => x.Program).OrderByDescending(x => x.Sum(y => y.AllocatedAmount)).Take(5)
                            .Select((grp, i) => new Analytics.ChartItem(grp.Key, grp.Sum(y => y.AllocatedAmount), Fmt.Peso(grp.Sum(y => y.AllocatedAmount)), pal[i % pal.Length])).ToList();
                        var right = Analytics.ColumnChartCard("Allocation by Program", "Active allocations per program", byProg);
                        Grid.SetColumn(right, 2);
                        g.Children.Add(right);
                        analyticsHost.Content = g;

                        pg.SetItems(r1);
                        summaryLbl.Text = $"Total Active Allocations: {Fmt.Peso(act1.Sum(x => x.AllocatedAmount))}   |   Records: {r1.Count}";
                        break;
                    }
                    case 2:
                    {
                        pg.Grid.Columns.Add(Ui.Col("Request No.", "RequestNo", 120));
                        pg.Grid.Columns.Add(Ui.Col("Date", "Date", 110));
                        pg.Grid.Columns.Add(Ui.FlexCol("Program", "Program", 1.2));
                        pg.Grid.Columns.Add(Ui.Col("Category", "Category", 125));
                        pg.Grid.Columns.Add(Ui.FlexCol("Requested By", "RequestedBy", 1));
                        pg.Grid.Columns.Add(MoneyCol("Amount", "Amount", 125));
                        pg.Grid.Columns.Add(Ui.StatusCol("Status", "Status", 110));
                        pg.Grid.Columns.Add(Ui.Col("Voucher", "VoucherNo", 115));
                        var r2 = ReportService.ApprovedExpenses(dpFrom.SelectedDate, dpTo.SelectedDate);

                        var g = new Grid();
                        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
                        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        var byCat = r2.GroupBy(x => x.Category).OrderByDescending(x => x.Sum(y => y.Amount)).Take(5)
                            .Select((grp, i) => new Analytics.ChartItem(grp.Key, grp.Sum(y => y.Amount), Fmt.Peso(grp.Sum(y => y.Amount)), pal[i % pal.Length])).ToList();
                        g.Children.Add(Analytics.ColumnChartCard("Spend by Expense Category", "Approved and disbursed totals", byCat));
                        var disbSum = r2.Where(x => x.Status == "Disbursed").Sum(x => x.Amount);
                        var commSum = r2.Where(x => x.Status == "Approved").Sum(x => x.Amount);
                        var right = Analytics.DonutChartCard("Disbursement Progress", "Released cash vs committed approvals",
                        [
                            new Analytics.ChartItem("Disbursed", disbSum, Fmt.Peso(disbSum), pal[0]),
                            new Analytics.ChartItem("Approved (Pending)", commSum, Fmt.Peso(commSum), pal[2])
                        ], Fmt.Peso(disbSum + commSum), "Total Spend");
                        Grid.SetColumn(right, 2);
                        g.Children.Add(right);
                        analyticsHost.Content = g;

                        pg.SetItems(r2);
                        summaryLbl.Text = $"Total Approved + Disbursed: {Fmt.Peso(r2.Sum(x => x.Amount))}   |   Records: {r2.Count}";
                        break;
                    }
                    case 3:
                    {
                        pg.Grid.Columns.Add(Ui.Col("Code", "ProgramCode", 100));
                        pg.Grid.Columns.Add(Ui.FlexCol("Program", "ProgramName", 1.2));
                        pg.Grid.Columns.Add(Ui.StatusCol("Status", "Status", 105));
                        pg.Grid.Columns.Add(MoneyCol("Allocated", "Allocated", 120));
                        pg.Grid.Columns.Add(MoneyCol("Disbursed", "Disbursed", 120));
                        pg.Grid.Columns.Add(MoneyCol("Fund Balance", "FundBalance", 125));
                        pg.Grid.Columns.Add(MoneyCol("Committed", "Committed", 120));
                        pg.Grid.Columns.Add(MoneyCol("Available", "AvailableBalance", 125));
                        var r3 = ReportService.RemainingBalances();

                        var items = r3.Take(6).Select(p => (
                            $"{p.ProgramCode} — {p.ProgramName}",
                            p.Allocated, Fmt.Peso(p.Allocated),
                            p.Disbursed + p.Committed, Fmt.Peso(p.Disbursed + p.Committed))).ToList();
                        analyticsHost.Content = Analytics.ComparisonBarChartCard(
                            "Program Allocation vs Utilization",
                            "Allocated funding compared against Disbursed + Committed spend",
                            "Allocated", pal[0], "Disbursed + Committed", pal[2], items);

                        pg.SetItems(r3);
                        summaryLbl.Text = $"Total Fund Balance: {Fmt.Peso(r3.Sum(x => x.FundBalance))}   |   Total Available: {Fmt.Peso(r3.Sum(x => x.AvailableBalance))}";
                        break;
                    }
                }
            });
        }
        Load();
        cbType.SelectionChanged += (_, _) => Load();

        string DateDesc() => dpFrom.SelectedDate != null || dpTo.SelectedDate != null
            ? $"Period: {dpFrom.SelectedDate?.ToString("MMM dd, yyyy") ?? "Start"} to {dpTo.SelectedDate?.ToString("MMM dd, yyyy") ?? "Today"}"
            : "All Dates";

        var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        bar.Children.Add(Ui.Labeled("Report Type", cbType));
        bar.Children.Add(Ui.Labeled("From Date", dpFrom));
        bar.Children.Add(Ui.Labeled("To Date", dpTo));
        bar.Children.Add(Ui.Btn("Generate", (_, _) => Load(), "PrimaryButton", new Thickness(0, 19, 8, 4)));
        bar.Children.Add(Ui.Btn("Export PDF", async (_, _) =>
        {
            if (dpFrom.SelectedDate.HasValue && dpTo.SelectedDate.HasValue && dpFrom.SelectedDate.Value.Date > dpTo.SelectedDate.Value.Date)
            {
                Ui.Warn("From Date cannot be later than To Date.");
                return;
            }
            var path = Ui.PromptSavePdf($"NDFMS_Report_{cbType.SelectedIndex + 1}.pdf");
            if (path == null) return;
            try
            {
                int idx = cbType.SelectedIndex;
                var from = dpFrom.SelectedDate;
                var to = dpTo.SelectedDate;
                string dateDesc = DateDesc();
                string orgName = Session.OrgName;

                await Ui.RunBusyAsync("Exporting PDF...", () => Task.Run(() =>
                {
                    if (idx == 0)
                    {
                        var d0 = ReportService.DonationSummary(from, to);
                        PdfExporter.ExportTable(path, "Donation Summary Report", orgName, dateDesc,
                            ["Ref No.", "Date", "Donor", "Classification", "Program", "Amount", "Unallocated", "Status"],
                            [1.0, 0.9, 1.4, 0.9, 1.3, 1.0, 1.0, 0.8],
                            d0.Select(x => new[] { x.ReferenceNo, x.Date, x.Donor, x.Classification, x.Program, Fmt.Peso(x.Amount), Fmt.Peso(x.Unallocated), x.Status }),
                            $"Total Recorded Donations: {Fmt.Peso(d0.Where(x => x.Status == "Recorded").Sum(x => x.Amount))}");
                    }
                    else if (idx == 1)
                    {
                        var d1 = ReportService.FundAllocation(from, to);
                        PdfExporter.ExportTable(path, "Fund Allocation Report", orgName, dateDesc,
                            ["Date", "Donation Ref", "Program", "Type", "Allocated", "Status", "Allocated By"],
                            [0.9, 1.0, 1.4, 0.8, 1.1, 0.8, 1.2],
                            d1.Select(x => new[] { x.Date, x.ReferenceNo, x.Program, x.Type, Fmt.Peso(x.AllocatedAmount), x.Status, x.AllocatedBy }),
                            $"Total Active Allocations: {Fmt.Peso(d1.Where(x => x.Status == "Active").Sum(x => x.AllocatedAmount))}");
                    }
                    else if (idx == 2)
                    {
                        var d2 = ReportService.ApprovedExpenses(from, to);
                        PdfExporter.ExportTable(path, "Approved Expenses Report", orgName, dateDesc,
                            ["Request No.", "Date", "Program", "Category", "Requested By", "Amount", "Status", "Voucher"],
                            [1.0, 0.9, 1.3, 1.0, 1.2, 1.0, 0.9, 0.9],
                            d2.Select(x => new[] { x.RequestNo, x.Date, x.Program, x.Category, x.RequestedBy, Fmt.Peso(x.Amount), x.Status, x.VoucherNo }),
                            $"Total Approved & Disbursed: {Fmt.Peso(d2.Sum(x => x.Amount))}");
                    }
                    else
                    {
                        var d3 = ReportService.RemainingBalances();
                        PdfExporter.ExportTable(path, "Remaining Program Balances Report", orgName, dateDesc,
                            ["Code", "Program", "Status", "Allocated", "Disbursed", "Fund Balance", "Committed", "Available"],
                            [0.8, 1.5, 0.7, 1.0, 1.0, 1.0, 1.0, 1.0],
                            d3.Select(x => new[] { x.ProgramCode, x.ProgramName, x.Status, Fmt.Peso(x.Allocated), Fmt.Peso(x.Disbursed), Fmt.Peso(x.FundBalance), Fmt.Peso(x.Committed), Fmt.Peso(x.AvailableBalance) }),
                            $"Total Fund Balance: {Fmt.Peso(d3.Sum(x => x.FundBalance))}  |  Total Available: {Fmt.Peso(d3.Sum(x => x.AvailableBalance))}");
                    }
                }));
                Audit.LogExport(cbType.SelectedItem?.ToString() ?? "Financial Report", "PDF", $"DateRange={dateDesc}");
                Ui.OfferOpenPdf(path, "Report exported to PDF.");
            }
            catch (Exception ex) { Ui.Warn(Ui.FriendlyError(ex)); }
        }, "SecondaryButton", new Thickness(0, 19, 8, 4)));

        bar.Children.Add(Ui.Btn("Export Full Board Pack (PDF)", async (_, _) =>
        {
            var path = Ui.PromptSavePdf($"NDFMS_BoardPack_{DateTime.Now:yyyyMMdd}.pdf");
            if (path == null) return;
            try
            {
                var from = dpFrom.SelectedDate;
                var to = dpTo.SelectedDate;
                string dateDesc = DateDesc();
                string orgName = Session.OrgName;

                await Ui.RunBusyAsync("Building Board Pack PDF...", () => Task.Run(() =>
                {
                    var d0 = ReportService.DonationSummary(from, to);
                    var d1 = ReportService.FundAllocation(from, to);
                    var d2 = ReportService.ApprovedExpenses(from, to);
                    var d3 = ReportService.RemainingBalances();

                    List<PdfExporter.BoardSection> sections =
                    [
                        new("1. Donation Summary Report", dateDesc,
                            ["Ref No.", "Date", "Donor", "Type", "Program", "Amount", "Unallocated", "Status"],
                            [1.0, 0.9, 1.4, 0.9, 1.3, 1.0, 1.0, 0.8],
                            d0.Select(x => new[] { x.ReferenceNo, x.Date, x.Donor, x.Classification, x.Program, Fmt.Peso(x.Amount), Fmt.Peso(x.Unallocated), x.Status }).ToList(),
                            $"Recorded Cash Donations: {Fmt.Peso(d0.Where(x => x.Status == "Recorded").Sum(x => x.Amount))} across {d0.Count} record(s)"),
                        new("2. Fund Allocation Report", dateDesc,
                            ["Date", "Donation Ref", "Program", "Type", "Allocated", "Status", "Allocated By"],
                            [0.9, 1.0, 1.4, 0.8, 1.1, 0.8, 1.2],
                            d1.Select(x => new[] { x.Date, x.ReferenceNo, x.Program, x.Type, Fmt.Peso(x.AllocatedAmount), x.Status, x.AllocatedBy }).ToList(),
                            $"Total Active Allocations: {Fmt.Peso(d1.Where(x => x.Status == "Active").Sum(x => x.AllocatedAmount))}"),
                        new("3. Approved & Disbursed Expenses", dateDesc,
                            ["Request No.", "Date", "Program", "Category", "Requested By", "Amount", "Status", "Voucher"],
                            [1.0, 0.9, 1.3, 1.0, 1.2, 1.0, 0.9, 0.9],
                            d2.Select(x => new[] { x.RequestNo, x.Date, x.Program, x.Category, x.RequestedBy, Fmt.Peso(x.Amount), x.Status, x.VoucherNo }).ToList(),
                            $"Approved + Disbursed Spend: {Fmt.Peso(d2.Sum(x => x.Amount))} across {d2.Count} request(s)"),
                        new("4. Remaining Program Balances", "Live snapshot",
                            ["Code", "Program", "Status", "Allocated", "Disbursed", "Fund Balance", "Committed", "Available"],
                            [0.8, 1.5, 0.7, 1.0, 1.0, 1.0, 1.0, 1.0],
                            d3.Select(x => new[] { x.ProgramCode, x.ProgramName, x.Status, Fmt.Peso(x.Allocated), Fmt.Peso(x.Disbursed), Fmt.Peso(x.FundBalance), Fmt.Peso(x.Committed), Fmt.Peso(x.AvailableBalance) }).ToList(),
                            $"Fund Balance: {Fmt.Peso(d3.Sum(x => x.FundBalance))}  |  Available Balance: {Fmt.Peso(d3.Sum(x => x.AvailableBalance))}")
                    ];

                    PdfExporter.ExportBoardPack(path, orgName, dateDesc, sections);
                }));
                Audit.LogExport("Full Board Pack", "PDF", $"DateRange={dateDesc}");
                Ui.OfferOpenPdf(path, "Full Board Pack PDF exported.");
            }
            catch (Exception ex) { Ui.Warn(Ui.FriendlyError(ex)); }
        }, "OutlineButton", new Thickness(0, 19, 0, 4)));

        sp.Children.Add(analyticsHost);

        var card = new StackPanel();
        card.Children.Add(bar);
        card.Children.Add(pg);
        card.Children.Add(summaryLbl);
        sp.Children.Add(Ui.Card(card));
        return sp;
    }

    public static UIElement BuildTransactionLedger()
    {
        var sp = new StackPanel();
        var kpiHost = new ContentControl();
        sp.Children.Add(kpiHost);

        var pg = new PaginatedGrid<FinancialLedgerService.LedgerEntry>(390, 12);
        pg.Grid.Columns.Add(Ui.Col("Date", "DateText", 105));
        pg.Grid.Columns.Add(Ui.Col("Entry Type", "EntryType", 105));
        pg.Grid.Columns.Add(Ui.Col("Ref / Voucher", "ReferenceNo", 125));
        pg.Grid.Columns.Add(Ui.FlexCol("Program", "ProgramName", 1.1));
        pg.Grid.Columns.Add(Ui.FlexCol("Party / Source", "PartyName", 1.1));
        pg.Grid.Columns.Add(Ui.Col("Amount", "AmountText", 130, true));
        pg.Grid.Columns.Add(Ui.StatusCol("Status", "Status", 110));
        pg.Grid.Columns.Add(Ui.Col("Recorded By", "ActorName", 130));
        pg.Grid.Columns.Add(Ui.FlexCol("Notes", "Notes", 1.4));

        pg.SetRowHover(e => HoverPanel($"{e.EntryType} — {e.ReferenceNo}",
            ("Date", e.DateText),
            ("Program", e.ProgramName),
            ("Party / Source", e.PartyName),
            ("Amount", e.AmountText),
            ("Status", e.Status),
            ("Actor", e.ActorName),
            ("Storage Status", e.StorageText),
            ("Notes", e.Notes)));
        pg.SetEmptyState("No Ledger Entries Found", "Adjust filters or date range to review financial transactions.");

        var txtSearch = Ui.SearchBox("Search ref, program, donor, notes...", 215);
        var dpFrom = new DatePicker { Style = (Style)Application.Current.FindResource("ModernDatePicker"), Width = 135 };
        var dpTo = new DatePicker { Style = (Style)Application.Current.FindResource("ModernDatePicker"), Width = 135 };

        var cbType = new ComboBox { Style = (Style)Application.Current.FindResource("ModernComboBox"), Width = 148 };
        foreach (var t in new[] { "All", "Donation", "Allocation", "Reversal", "Void", "Disbursement", "Liquidation Return" })
            cbType.Items.Add(t);
        cbType.SelectedIndex = 0;

        var reconHost = new ContentControl { Margin = new Thickness(0, 0, 0, 12) };
        sp.Children.Insert(1, reconHost);

        var cbProg = new ComboBox { Style = (Style)Application.Current.FindResource("ModernComboBox"), Width = 185 };
        cbProg.Items.Add(new ComboBoxItem { Content = "All Programs", Tag = (int?)null });
        foreach (var pr in ProgramService.List())
            cbProg.Items.Add(new ComboBoxItem { Content = $"{pr.ProgramCode} — {pr.ProgramName}", Tag = (int?)pr.ProgramID });
        cbProg.SelectedIndex = 0;

        var pal = Ui.ChartPalette();
        void Load()
        {
            SafeRun(() =>
            {
                int? pid = (cbProg.SelectedItem as ComboBoxItem)?.Tag as int?;
                var res = FinancialLedgerService.GetLedger(
                    dpFrom.SelectedDate, dpTo.SelectedDate, pid,
                    cbType.SelectedItem?.ToString(), txtSearch.Text);
                kpiHost.Content = Ui.KpiRow(
                    Ui.KpiCard("Opening / Period", Fmt.Peso(res.OpeningBalance), "Balance prior to start date", accentStripe: pal[3]),
                    Ui.KpiCard("Total Inflow", Fmt.Peso(res.TotalInflow), "Recorded cash donations", darkAccent: true),
                    Ui.KpiCard("Gross Disbursed", Fmt.Peso(res.TotalDisbursed), "Cash released via vouchers", accentStripe: pal[2]),
                    Ui.KpiCard("Liquidation Returns", Fmt.Peso(res.TotalLiquidationReturns), "Verified unspent cash returned", accentStripe: pal[1]),
                    Ui.KpiCard("Closing Cash Balance", Fmt.Peso(res.NetCashRemaining), "Inflow - Disbursed + Returns", accentStripe: pal[0])
                );

                var recRes = new FinanceController().VerifyReconciliation();
                if (recRes.Ok && recRes.Data != null)
                {
                    var rec = recRes.Data;
                    string title = rec.IsReconciled ? "Financial Reconciliation Verified (Variance ₱0.00)" : $"Reconciliation Variance Detected ({Fmt.Peso(rec.Variance)})";
                    string detail = $"Donations: {Fmt.Peso(rec.TotalRecordedDonations)}  •  Unallocated Pool: {Fmt.Peso(rec.UnallocatedGeneralPool)}  •  Program Fund Balances: {Fmt.Peso(rec.SumProgramFundBalances)}  •  Net Disbursed: {Fmt.Peso(rec.NetDisbursedOutflow)}  •  Closing Cash Check: {Fmt.Peso(rec.ExpectedClosingCash)}  •  Open Unliquidated Requests: {rec.UnliquidatedCount}";
                    reconHost.Content = Analytics.InsightBanner(title, detail, warn: !rec.IsReconciled);
                }
                pg.SetItems(res.Entries);
            });
        }

        Load();
        txtSearch.TextChanged += (_, _) => Load();
        cbType.SelectionChanged += (_, _) => Load();
        cbProg.SelectionChanged += (_, _) => Load();

        var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        bar.Children.Add(Ui.Labeled("Search", txtSearch));
        bar.Children.Add(Ui.Labeled("Entry Type", cbType));
        bar.Children.Add(Ui.Labeled("Program", cbProg));
        bar.Children.Add(Ui.Labeled("From Date", dpFrom));
        bar.Children.Add(Ui.Labeled("To Date", dpTo));
        bar.Children.Add(Ui.Btn("Apply", (_, _) => Load(), "PrimaryButton", new Thickness(0, 19, 8, 4)));
        bar.Children.Add(Ui.Btn("Reset", (_, _) =>
        {
            txtSearch.Text = ""; dpFrom.SelectedDate = null; dpTo.SelectedDate = null;
            cbType.SelectedIndex = 0; cbProg.SelectedIndex = 0;
            Load();
        }, "OutlineButton", new Thickness(0, 19, 8, 4)));
        bar.Children.Add(Ui.Btn("Export PDF", async (_, _) =>
        {
            var path = Ui.PromptSavePdf($"NDFMS_Ledger_{DateTime.Now:yyyyMMdd}.pdf");
            if (path == null) return;
            try
            {
                var rows = pg.AllItems.Select(x => new[]
                {
                    x.DateText, x.EntryType, x.ReferenceNo, x.ProgramName, x.PartyName, x.AmountText, x.Status, x.Notes
                }).ToList();
                string typeText = cbType.SelectedItem?.ToString() ?? "All";
                string orgName = Session.OrgName;
                await Ui.RunBusyAsync("Exporting Ledger PDF...", () => Task.Run(() =>
                    PdfExporter.ExportTable(path, "Unified Financial Transaction Ledger", orgName,
                        $"Entry Type: {typeText}",
                        ["Date", "Type", "Reference", "Program", "Party", "Amount", "Status", "Notes"],
                        [0.9, 0.9, 1.0, 1.2, 1.2, 1.0, 0.8, 1.8], rows, $"Ledger Rows: {rows.Count}")));
                Audit.LogExport("Financial Transaction Ledger", "PDF", $"Type={typeText}; Entries={rows.Count}");
                Ui.OfferOpenPdf(path, "Transaction ledger exported to PDF.");
            }
            catch (Exception ex) { Ui.Warn(Ui.FriendlyError(ex)); }
        }, "SecondaryButton", new Thickness(0, 19, 0, 4)));

        var card = new StackPanel();
        card.Children.Add(bar);
        card.Children.Add(pg);
        sp.Children.Add(Ui.Card(card));
        return sp;
    }

    public static UIElement BuildLiquidations()
    {
        var sp = new StackPanel();
        var kpiHost = new ContentControl();
        sp.Children.Add(kpiHost);

        var pg = new PaginatedGrid<LiquidationService.LiquidationRow>(385, 10);
        pg.Grid.Columns.Add(Ui.Col("Liq No.", "LiquidationNo", 112));
        pg.Grid.Columns.Add(Ui.Col("Date", "DateText", 98));
        pg.Grid.Columns.Add(Ui.Col("Request No.", "RequestNo", 110));
        pg.Grid.Columns.Add(Ui.FlexCol("Program", "ProgramName", 1.1));
        pg.Grid.Columns.Add(Ui.Col("Coordinator", "SubmittedByName", 130));
        pg.Grid.Columns.Add(Ui.Col("Disbursed", "DisbursedText", 110, true));
        pg.Grid.Columns.Add(Ui.Col("Actual Spent", "ActualText", 110, true));
        pg.Grid.Columns.Add(Ui.Col("Unused Return", "UnusedText", 110, true));
        pg.Grid.Columns.Add(Ui.StatusCol("Status", "Status", 145));

        var txtSearch = Ui.SearchBox("Search liquidation, request, or program...", 240);
        var chips = new FilterChipsBar();
        string chipKey = "All";

        void Load()
        {
            SafeRun(() =>
            {
                var ctrl = new LiquidationController();
                var res = ctrl.List();
                var all = res.Ok && res.Data != null ? res.Data : [];
                var pal = Ui.ChartPalette();
                kpiHost.Content = Ui.KpiRow(
                    Ui.KpiCard("Awaiting Verification", all.Count(l => l.Status == "Submitted").ToString(), "Submitted by coordinators", darkAccent: true),
                    Ui.KpiCard("Verified Liquidations", all.Count(l => l.Status == "Verified").ToString(), "Complete receipts verified", accentStripe: pal[0]),
                    Ui.KpiCard("Verified Returned Cash", Fmt.Peso(all.Where(l => l.Status == "Verified" && l.ReturnMethod == "Returned to Fund").Sum(l => l.UnusedAmount)), "Credited back to program fund", accentStripe: pal[1]),
                    Ui.KpiCard("Returned for Revision", all.Count(l => l.Status == "Returned for Revision").ToString(), "Awaiting coordinator correction", accentStripe: pal[2])
                );

                chips.SetChips([
                    ("All", "All", all.Count),
                    ("Submitted", "Submitted", all.Count(l => l.Status == "Submitted")),
                    ("Verified", "Verified", all.Count(l => l.Status == "Verified")),
                    ("Returned for Revision", "Returned for Revision", all.Count(l => l.Status == "Returned for Revision")),
                    ("Draft", "Draft", all.Count(l => l.Status == "Draft"))
                ], chipKey);

                var list = all.AsEnumerable();
                if (chipKey != "All") list = list.Where(l => l.Status == chipKey);
                if (!string.IsNullOrWhiteSpace(txtSearch.Text))
                {
                    var q = txtSearch.Text.Trim().ToLower();
                    list = list.Where(l => l.LiquidationNo.ToLower().Contains(q) || l.RequestNo.ToLower().Contains(q) ||
                        l.ProgramName.ToLower().Contains(q) || l.SubmittedByName.ToLower().Contains(q));
                }
                pg.SetItems(list);
            });
        }

        chips.SelectionChanged += k => { chipKey = k; Load(); };
        txtSearch.TextChanged += (_, _) => Load();

        void OpenReview(LiquidationService.LiquidationRow row)
        {
            if (row.Status != "Submitted")
            {
                Ui.Info($"Liquidation {row.LiquidationNo} ({row.Status})\nSpent: {row.ActualText} of {row.DisbursedText}\nUnused: {row.UnusedText} ({row.ReturnMethod})\n\nNotes: {row.ExpenseBreakdown}", "Liquidation Details");
                return;
            }
            if (new LiquidationReviewDialog(row).ShowDialog() == true)
            {
                Load();
                Ui.Toast($"Updated liquidation {row.LiquidationNo}.");
            }
        }

        pg.SetRowHover(l => HoverPanel($"{l.LiquidationNo} — {l.Status}",
            ("Request", $"{l.RequestNo} ({l.ProgramName})"),
            ("Disbursed / Spent", $"{l.DisbursedText} disbursed • {l.ActualText} spent"),
            ("Unused Return", $"{l.UnusedText} ({l.ReturnMethod})"),
            ("Submitted By", $"{l.SubmittedByName} on {l.DateText}"),
            ("Summary", l.ExpenseBreakdown),
            ("Remarks", string.IsNullOrEmpty(l.ReviewerRemarks) ? "-" : l.ReviewerRemarks)));
        pg.SetEmptyState("No Expense Liquidations Yet", "Submitted coordinator liquidations will appear here for Finance verification.");
        pg.Grid.MouseDoubleClick += (_, _) => { if (pg.Grid.SelectedItem is LiquidationService.LiquidationRow r) OpenReview(r); };

        Load();

        var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        bar.Children.Add(Ui.Labeled("Search", txtSearch));
        bar.Children.Add(Ui.Btn("Review / Verify Selected", (_, _) =>
        {
            if (pg.Grid.SelectedItem is not LiquidationService.LiquidationRow r) { Ui.Warn("Select a liquidation row first."); return; }
            OpenReview(r);
        }, "PrimaryButton", new Thickness(0, 19, 8, 4)));
        bar.Children.Add(Ui.Btn("Refresh", (_, _) => Load(), "OutlineButton", new Thickness(0, 19, 0, 4)));

        var card = new StackPanel();
        card.Children.Add(bar);
        card.Children.Add(chips);
        card.Children.Add(pg);
        sp.Children.Add(Ui.Card(card));
        return sp;
    }
}
