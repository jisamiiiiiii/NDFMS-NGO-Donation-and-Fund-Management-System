using NDFMS.Models;
using NDFMS.Services;
using NDFMS.Views;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace NDFMS;

public partial class MainWindow : Window
{
    readonly List<(Button Btn, TextBlock Label, Path Icon)> _navItems = [];
    bool _collapsed;
    bool _lightSidebar;
    bool _warned14Min;
    bool _chatInitialized;
    string _currentMenu = "Dashboard";
    DateTime _lastActivity = DateTime.UtcNow;
    readonly DispatcherTimer _idleTimer;
    readonly DispatcherTimer _probeTimer;

    public MainWindow()
    {
        InitializeComponent();

        if (!Session.IsLoggedIn)
        {
            Close();
            return;
        }

        Title = $"NDFMS — {Session.RoleName}";
        TxtSidebarOrg.Text = Session.OrgID == null ? "System Administration" : Session.OrgName;
        TxtRoleBadge.Text = Session.RoleName;
        TxtUserFullName.Text = Session.FullName;
        TxtUserName.Text = $"@{Session.UserName}";
        TxtHeaderDate.Text = DateTime.Today.ToString("MMM dd, yyyy");

        Ui.ApplyAccessibility();

        BuildRoleMenu();
        InitHelpAssistant();
        RenderFaqList("");
        Navigate("Dashboard");

        ConnectivityService.StatusChanged += OnCloudStatusChanged;
        UpdateCloudPill(ConnectivityService.Current);
        _ = Task.Run(async () => { try { await ConnectivityService.ProbeAsync(autoSyncPending: false); } catch { } });

        PreviewKeyDown += MainWindow_PreviewKeyDown;

        // 15-Minute Session Idle Timeout with 60-second warning toast
        InputManager.Current.PreProcessInput += OnUserInputActivity;
        _idleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _idleTimer.Tick += (_, _) =>
        {
            var mins = (DateTime.UtcNow - _lastActivity).TotalMinutes;
            if (mins >= 14 && mins < 15 && !_warned14Min)
            {
                _warned14Min = true;
                ShowToast("Session expiring in 60 seconds due to inactivity. Click anywhere to stay signed in.", isWarning: true);
            }
            else if (mins >= 15)
            {
                _idleTimer.Stop();
                InputManager.Current.PreProcessInput -= OnUserInputActivity;
                ForceLogout("You were signed out after 15 minutes of inactivity.");
            }
        };
        _idleTimer.Start();

        _probeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(45) };
        _probeTimer.Tick += (_, _) =>
            _ = Task.Run(async () => { try { await ConnectivityService.ProbeAsync(autoSyncPending: true); } catch { } });
        _probeTimer.Start();

        Closed += (_, _) =>
        {
            _idleTimer.Stop();
            _probeTimer.Stop();
            ConnectivityService.StatusChanged -= OnCloudStatusChanged;
            InputManager.Current.PreProcessInput -= OnUserInputActivity;
        };
    }

    void OnCloudStatusChanged(ConnectivityService.CloudStatus cs)
    {
        try
        {
            Dispatcher.InvokeAsync(() => UpdateCloudPill(cs));
        }
        catch { }
    }

    void UpdateCloudPill(ConnectivityService.CloudStatus cs)
    {
        try
        {
            TxtCloudStatus.Text = cs.StatusLabel;
            BtnCloudStatus.ToolTip = $"{cs.DetailText}\nClick for Online / Offline storage details & Sync.";

            if (cs.IsSyncing)
            {
                DotCloud.Fill = Ui.Br("BrushTeal");
                IconCloud.Fill = Ui.Br("BrushTeal");
                TxtCloudStatus.Foreground = Ui.Br("BrushTeal");
                BtnCloudStatus.Background = Ui.Br("BrushTealSoft");
                BtnCloudStatus.BorderBrush = Ui.Br("BrushTeal");
            }
            else if (cs.IsOnline)
            {
                DotCloud.Fill = Ui.Br("BrushEmerald");
                IconCloud.Fill = Ui.Br("BrushEmerald");
                TxtCloudStatus.Foreground = Ui.Br("BrushForest");
                BtnCloudStatus.Background = cs.PendingCount > 0 ? Ui.Br("BrushTealSoft") : Ui.Br("BrushMint");
                BtnCloudStatus.BorderBrush = Ui.Br("BrushSage");
            }
            else
            {
                DotCloud.Fill = Ui.Br("BrushGold");
                IconCloud.Fill = Ui.Br("BrushGold");
                TxtCloudStatus.Foreground = Ui.Br("BrushWarning");
                BtnCloudStatus.Background = Ui.Br("BrushGoldSoft");
                BtnCloudStatus.BorderBrush = Ui.Br("BrushGold");
            }
        }
        catch { }
    }

    void OnUserInputActivity(object sender, PreProcessInputEventArgs e)
    {
        if (e.StagingItem.Input is MouseButtonEventArgs or KeyEventArgs)
        {
            _lastActivity = DateTime.UtcNow;
            _warned14Min = false;
        }
    }

    void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            e.Handled = true;
            FocusFirstSearchBox(PageHost);
        }
        else if (e.Key == Key.F5)
        {
            e.Handled = true;
            Navigate(_currentMenu);
            ShowToast("Refreshed.");
        }
        else if (e.Key == Key.Escape && HelpDrawer.Visibility == Visibility.Visible)
        {
            e.Handled = true;
            ToggleHelp(false);
        }
    }

    static bool FocusFirstSearchBox(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is TextBox tb && ReferenceEquals(tb.Style, Application.Current.FindResource("SearchTextBox")))
            {
                tb.Focus();
                tb.SelectAll();
                return true;
            }
            if (FocusFirstSearchBox(child)) return true;
        }
        return false;
    }

    public void RefreshBell()
    {
        try
        {
            int cnt = SmartService.PendingAttentionCount();
            BtnBell.ApplyTemplate();
            if (BtnBell.Template.FindName("BellBadge", BtnBell) is Border badge &&
                BtnBell.Template.FindName("TxtBellCount", BtnBell) is TextBlock txt)
            {
                txt.Text = cnt > 99 ? "99+" : cnt.ToString();
                badge.Visibility = cnt > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        catch { }
    }

    void BuildRoleMenu()
    {
        NavStack.Children.Clear();
        _navItems.Clear();

        string[] items = Session.RoleID switch
        {
            Roles.SuperAdmin => ["Dashboard", "Organizations", "Administrators", "Audit Logs", "Sync", "Backup"],
            Roles.Administrator => ["Dashboard", "Users", "Assign Coordinators", "Approval Threshold", "Expense Categories", "Donors", "Audit Logs", "Sync", "Backup"],
            Roles.FinanceOfficer => ["Dashboard", "Donors", "Donations", "Programs", "Allocations", "Disbursements", "Liquidations", "Transaction Ledger", "Reports"],
            Roles.ApprovingOfficer => ["Dashboard", "Review Requests", "Program Balances", "Transaction Ledger", "Reports"],
            Roles.ProgramCoordinator => ["Dashboard", "My Programs", "Submit Request", "My Requests", "Liquidations"],
            _ => ["Dashboard"]
        };

        foreach (var name in items)
        {
            var iconPath = new Path
            {
                Data = Geometry.Parse(GetMenuIcon(name)),
                Fill = new SolidColorBrush(Color.FromRgb(0xCB, 0xE4, 0xD2)),
                Width = 16,
                Height = 16,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };

            var lbl = new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(iconPath);
            row.Children.Add(lbl);

            var btn = new Button
            {
                Tag = null,
                Content = row,
                ToolTip = name,
                CommandParameter = name,
                Style = (Style)FindResource("NavButton")
            };
            System.Windows.Automation.AutomationProperties.SetName(btn, name);
            btn.Click += (_, _) => Navigate(name);
            _navItems.Add((btn, lbl, iconPath));
            NavStack.Children.Add(btn);
        }
    }

    // ==================== INTERACTIVE HELP CHATBOT & FAQ ENGINE ====================
    void InitHelpAssistant()
    {
        TxtHelpTitle.Text = $"{Session.RoleName} Assistant";
        if (!_chatInitialized)
        {
            _chatInitialized = true;
            ChatHistory.Children.Clear();
            AppendAssistantMessage(new SmartService.HelpReply(
                $"Hello {Session.FullName.Split(' ')[0]}! I'm your built-in NDFMS assistant for {Session.RoleName}.\n\nAsk me anything about live pending alerts, whether changes are saving online or offline, Peso formulas, approvals, or shortcuts — or tap a quick prompt below.",
                FollowUps: null));
        }

        ChatChips.Children.Clear();
        foreach (var prompt in SmartService.GetRoleStarterQuestions())
            AddChatChip(prompt);
    }

    void AddChatChip(string text)
    {
        var b = Ui.Btn(text, (_, _) => SendHelpMessage(text), "SmallActionButton", new Thickness(0, 0, 5, 5));
        b.FontSize = 11;
        b.Padding = new Thickness(8, 4, 8, 4);
        ChatChips.Children.Add(b);
    }

    void AppendUserMessage(string text)
    {
        var bubble = new Border
        {
            Background = Ui.Br("BrushEmerald"),
            CornerRadius = new CornerRadius(12, 12, 3, 12),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(42, 0, 0, 10),
            HorizontalAlignment = HorizontalAlignment.Right,
            Child = new TextBlock { Text = text, Foreground = Brushes.White, FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap }
        };
        ChatHistory.Children.Add(bubble);
        ChatScroll.ScrollToEnd();
    }

    void AppendAssistantMessage(SmartService.HelpReply reply)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = reply.Answer,
            Foreground = Ui.Br("BrushDeepest"),
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap
        });

        if (!string.IsNullOrEmpty(reply.ActionLabel) && !string.IsNullOrEmpty(reply.TargetMenu))
        {
            var actBtn = Ui.Btn($"{reply.ActionLabel} →", (_, _) =>
            {
                ToggleHelp(false);
                Navigate(reply.TargetMenu, reply.FilterHint);
            }, "SecondaryButton", new Thickness(0, 8, 0, 0));
            actBtn.HorizontalAlignment = HorizontalAlignment.Left;
            actBtn.Padding = new Thickness(10, 5, 10, 5);
            actBtn.FontSize = 11.5;
            stack.Children.Add(actBtn);
        }

        if (reply.FollowUps is { Length: > 0 })
        {
            var fp = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            foreach (var f in reply.FollowUps)
            {
                var fb = Ui.Btn(f, (_, _) => SendHelpMessage(f), "OutlineButton", new Thickness(0, 0, 4, 4));
                fb.FontSize = 10.5;
                fb.Padding = new Thickness(7, 3, 7, 3);
                fp.Children.Add(fb);
            }
            stack.Children.Add(fp);
        }

        var bubble = new Border
        {
            Background = Ui.Br("BrushMint"),
            BorderBrush = Ui.Br("BrushBorder"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12, 12, 12, 3),
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 0, 22, 10),
            Child = stack
        };
        ChatHistory.Children.Add(bubble);
        ChatScroll.ScrollToEnd();
    }

    void SendHelpMessage(string query)
    {
        try
        {
            var q = (query ?? "").Trim();
            if (string.IsNullOrEmpty(q)) return;
            AppendUserMessage(q);
            var reply = SmartService.AnswerHelpQuestion(q);
            AppendAssistantMessage(reply);
        }
        catch (Exception ex)
        {
            AppendAssistantMessage(new SmartService.HelpReply($"Sorry, I hit a snag reading that info: {Ui.FriendlyError(ex)}"));
        }
    }

    void RenderFaqList(string filter)
    {
        FaqList.Children.Clear();
        var q = (filter ?? "").Trim().ToLowerInvariant();
        var items = SmartService.GetFaqCatalog()
            .Where(f => string.IsNullOrEmpty(q)
                || f.Category.ToLowerInvariant().Contains(q)
                || f.Question.ToLowerInvariant().Contains(q)
                || f.Answer.ToLowerInvariant().Contains(q))
            .ToList();

        if (items.Count == 0)
        {
            FaqList.Children.Add(new TextBlock
            {
                Text = "No FAQs matched your search.",
                Foreground = Ui.Br("BrushMutedText"),
                FontSize = 12.5,
                Margin = new Thickness(4, 10, 4, 10)
            });
            return;
        }

        foreach (var f in items)
        {
            var body = new StackPanel { Margin = new Thickness(4, 6, 4, 4) };
            body.Children.Add(new TextBlock { Text = f.Answer, FontSize = 12, Foreground = Ui.Br("BrushDeepest"), TextWrapping = TextWrapping.Wrap });
            if (!string.IsNullOrEmpty(f.TargetMenu))
            {
                var go = Ui.Btn($"Open {f.TargetMenu} →", (_, _) => { ToggleHelp(false); Navigate(f.TargetMenu); }, "SmallActionButton", new Thickness(0, 6, 0, 0));
                go.HorizontalAlignment = HorizontalAlignment.Left;
                body.Children.Add(go);
            }

            var exp = new Expander
            {
                IsExpanded = !string.IsNullOrEmpty(q),
                Header = new StackPanel
                {
                    Margin = new Thickness(2, 2, 0, 2),
                    Children =
                    {
                        new TextBlock { Text = f.Category.ToUpperInvariant(), FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = Ui.Br("BrushTeal") },
                        new TextBlock { Text = f.Question, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Ui.Br("BrushDeepest"), TextWrapping = TextWrapping.Wrap }
                    }
                },
                Content = body
            };

            FaqList.Children.Add(new Border
            {
                Background = Brushes.White,
                BorderBrush = Ui.Br("BrushBorder"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 8),
                Child = exp
            });
        }
    }

    void TabChat_Click(object sender, RoutedEventArgs e)
    {
        ChatPanel.Visibility = Visibility.Visible;
        FaqPanel.Visibility = Visibility.Collapsed;
        TabChatBtn.Background = Ui.Br("BrushEmerald");
        TabChatBtn.Foreground = Brushes.White;
        TabFaqBtn.Background = Brushes.White;
        TabFaqBtn.Foreground = Ui.Br("BrushForest");
    }

    void TabFaq_Click(object sender, RoutedEventArgs e)
    {
        ChatPanel.Visibility = Visibility.Collapsed;
        FaqPanel.Visibility = Visibility.Visible;
        TabFaqBtn.Background = Ui.Br("BrushEmerald");
        TabFaqBtn.Foreground = Brushes.White;
        TabChatBtn.Background = Brushes.White;
        TabChatBtn.Foreground = Ui.Br("BrushForest");
    }

    void BtnHelpSend_Click(object sender, RoutedEventArgs e)
    {
        var txt = TxtHelpAsk.Text;
        TxtHelpAsk.Text = "";
        SendHelpMessage(txt);
    }

    void TxtHelpAsk_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            var txt = TxtHelpAsk.Text;
            TxtHelpAsk.Text = "";
            SendHelpMessage(txt);
        }
    }

    void TxtFaqSearch_TextChanged(object sender, TextChangedEventArgs e) => RenderFaqList(TxtFaqSearch.Text);

    void ToggleHelp(bool open)
    {
        if (open)
        {
            HelpDrawer.Visibility = Visibility.Visible;
            if (Ui.ShouldAnimate)
            {
                HelpSlide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(396, 0, TimeSpan.FromMilliseconds(200))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
            }
            else
            {
                HelpSlide.X = 0;
            }
        }
        else
        {
            if (Ui.ShouldAnimate)
            {
                var anim = new DoubleAnimation(0, 396, TimeSpan.FromMilliseconds(160));
                anim.Completed += (_, _) => HelpDrawer.Visibility = Visibility.Collapsed;
                HelpSlide.BeginAnimation(TranslateTransform.XProperty, anim);
            }
            else
            {
                HelpSlide.X = 396;
                HelpDrawer.Visibility = Visibility.Collapsed;
            }
        }
    }

    static string GetMenuIcon(string name) => name switch
    {
        "Dashboard" => "M3 13h8V3H3v10zm0 8h8v-6H3v6zm10 0h8V11h-8v10zm0-18v6h8V3h-8z",
        "Organizations" => "M12 7V3H2v18h20V7H12zM6 19H4v-2h2v2zm0-4H4v-2h2v2zm0-4H4V9h2v2zm0-4H4V5h2v2zm4 12H8v-2h2v2zm0-4H8v-2h2v2zm0-4H8V9h2v2zm0-4H8V5h2v2zm10 12h-8v-2h2v-2h-2v-2h2v-2h-2V9h8v10z",
        "Administrators" or "Users" => "M16 11c1.66 0 2.99-1.34 2.99-3S17.66 5 16 5c-1.66 0-3 1.34-3 3s1.34 3 3 3zm-8 0c1.66 0 2.99-1.34 2.99-3S9.66 5 8 5C6.34 5 5 6.34 5 8s1.34 3 3 3zm0 2c-2.33 0-7 1.17-7 3.5V19h14v-2.5c0-2.33-4.67-3.5-7-3.5zm8 0c-.29 0-.62.02-.97.05 1.16.84 1.97 1.97 1.97 3.45V19h6v-2.5c0-2.33-4.67-3.5-7-3.5z",
        "Assign Coordinators" => "M19 3h-4.18C14.4 1.84 13.3 1 12 1c-1.3 0-2.4.84-2.82 2H5c-1.1 0-2 .9-2 2v14c0 1.1.9 2 2 2h14c1.1 0 2-.9 2-2V5c0-1.1-.9-2-2-2zm-7 0c.55 0 1 .45 1 1s-.45 1-1 1-1-.45-1-1 .45-1 1-1zm-2 14l-4-4 1.41-1.41L10 14.17l6.59-6.59L18 9l-8 8z",
        "Approval Threshold" => "M12 1L3 5v6c0 5.55 3.84 10.74 9 12 5.16-1.26 9-6.45 9-12V5l-9-4zm0 10.99h7c-.53 4.12-3.28 7.79-7 8.94V12H5V6.3l7-3.11v8.8z",
        "Expense Categories" => "M17.63 5.84C17.27 5.33 16.67 5 16 5L5 5.01C3.9 5.01 3 5.9 3 7v10c0 1.1.9 1.99 2 1.99L16 19c.67 0 1.27-.33 1.63-.84L22 12l-4.37-6.16z",
        "Donors" => "M12 21.35l-1.45-1.32C5.4 15.36 2 12.28 2 8.5 2 5.42 4.42 3 7.5 3c1.74 0 3.41.81 4.5 2.09C13.09 3.81 14.76 3 16.5 3 19.58 3 22 5.42 22 8.5c0 3.78-3.4 6.86-8.55 11.54L12 21.35z",
        "Donations" => "M7 3h6c3.2 0 5.5 2.1 5.5 5s-2.3 5-5.5 5H9.6V21H7V3zm2.6 2.4v5.2H13c1.7 0 2.8-1 2.8-2.6S14.7 5.4 13 5.4H9.6z M4.5 6.8h15v1.6h-15z M4.5 9.6h15v1.6h-15z",
        "Programs" or "My Programs" or "Program Balances" => "M20 6h-4V4c0-1.11-.89-2-2-2h-4c-1.11 0-2 .89-2 2v2H4c-1.11 0-1.99.89-1.99 2L2 19c0 1.11.89 2 2 2h16c1.11 0 2-.89 2-2V8c0-1.11-.89-2-2-2zm-6 0h-4V4h4v2z",
        "Allocations" => "M3 5v14c0 1.1.89 2 2 2h14c1.1 0 2-.9 2-2V5c0-1.1-.9-2-2-2H5c-1.11 0-2 .9-2 2zm12 4c0 1.66-1.34 3-3 3s-3-1.34-3-3 1.34-3 3-3 3 1.34 3 3zm-9 8c0-2 4-3.1 6-3.1s6 1.1 6 3.1v1H6v-1z",
        "Disbursements" => "M21 18v1c0 1.1-.9 2-2 2H5c-1.11 0-2-.9-2-2V5c0-1.1.89-2 2-2h14c1.1 0 2 .9 2 2v1h-9c-1.11 0-2 .9-2 2v8c0 1.1.89 2 2 2h9zm-9-2h10V8H12v8zm4-2.5c-.83 0-1.5-.67-1.5-1.5s.67-1.5 1.5-1.5 1.5.67 1.5 1.5-.67 1.5-1.5 1.5z",
        "Liquidations" => "M9 16.17L4.83 12l-1.42 1.41L9 19 21 7l-1.41-1.41L9 16.17z M4 4h16v2H4V4zm0 4h10v2H4V8z",
        "Transaction Ledger" => "M19 3H5c-1.1 0-2 .9-2 2v14c0 1.1.9 2 2 2h14c1.1 0 2-.9 2-2V5c0-1.1-.9-2-2-2zm-5 14H7v-2h7v2zm3-4H7v-2h10v2zm0-4H7V7h10v2z",
        "Reports" => "M19 3H5c-1.1 0-2 .9-2 2v14c0 1.1.9 2 2 2h14c1.1 0 2-.9 2-2V5c0-1.1-.9-2-2-2zM9 17H7v-7h2v7zm4 0h-2V7h2v10zm4 0h-2v-4h2v4z",
        "Review Requests" or "My Requests" => "M14 2H6c-1.1 0-1.99.9-1.99 2L4 20c0 1.1.89 2 1.99 2H18c1.1 0 2-.9 2-2V8l-6-6zm2 16H8v-2h8v2zm0-4H8v-2h8v2zm-3-5V3.5L18.5 9H13z",
        "Submit Request" => "M19 13h-6v6h-2v-6H5v-2h6V5h2v6h6v2z",
        "Audit Logs" => "M13 3c-4.97 0-9 4.03-9 9H1l3.89 3.89.07.14L9 12H6c0-3.87 3.13-7 7-7s7 3.13 7 7-3.13 7-7 7c-1.93 0-3.68-.79-4.94-2.06l-1.42 1.42C8.27 19.99 10.51 21 13 21c4.97 0 9-4.03 9-9s-4.03-9-9-9zm-1 5v5l4.28 2.54.72-1.21-3.5-2.08V8H12z",
        "Sync" => "M12 4V1L8 5l4 4V6c3.31 0 6 2.69 6 6 0 1.01-.25 1.97-.7 2.8l1.46 1.46C19.54 15.03 20 13.57 20 12c0-4.42-3.58-8-8-8zm0 14c-3.31 0-6-2.69-6-6 0-1.01.25-1.97.7-2.8L5.24 7.74C4.46 8.97 4 10.43 4 12c0 4.42 3.58 8 8 8v3l4-4-4-4v3z",
        "Backup" => "M19.35 10.04C18.67 6.59 15.64 4 12 4 9.11 4 6.6 5.64 5.35 8.04 2.34 8.36 0 10.91 0 14c0 3.31 2.69 6 6 6h13c2.76 0 5-2.24 5-5 0-2.64-2.05-4.78-4.65-4.96zM17 13l-5 5-5-5h3V9h4v4h3z",
        _ => "M12 2a10 10 0 1 0 0 20 10 10 0 0 0 0-20z"
    };

    void BtnCollapse_Click(object sender, RoutedEventArgs e)
    {
        _collapsed = !_collapsed;
        SidebarCol.Width = new GridLength(_collapsed ? 76 : 256);

        var vis = _collapsed ? Visibility.Collapsed : Visibility.Visible;
        BrandHeaderStack.Margin = _collapsed ? new Thickness(8, 14, 8, 8) : new Thickness(12, 14, 12, 8);
        BrandCard.Padding = _collapsed ? new Thickness(6, 7, 6, 7) : new Thickness(10, 10, 10, 10);
        LogoBox.Width = _collapsed ? 38 : 44;
        LogoBox.Height = _collapsed ? 38 : 44;
        BrandCard.HorizontalAlignment = _collapsed ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        BtnCollapse.HorizontalAlignment = _collapsed ? HorizontalAlignment.Center : HorizontalAlignment.Right;

        BrandTextPanel.Visibility = vis;
        RoleBadgeCard.Visibility = vis;
        TxtNavSection.Visibility = vis;
        TxtSupportSection.Visibility = vis;
        TxtSidebarHelp.Visibility = vis;
        TxtSidebarAccess.Visibility = vis;
        UserInfoPanel.Visibility = vis;
        FooterBtnGrid.Visibility = vis;
        BtnThemeToggle.Visibility = vis;

        IconSidebarHelp.Margin = _collapsed ? new Thickness(4, 0, 0, 0) : new Thickness(0, 0, 10, 0);
        IconSidebarAccess.Margin = _collapsed ? new Thickness(4, 0, 0, 0) : new Thickness(0, 0, 10, 0);

        if (BtnCollapse.Template.FindName("ChevronPath", BtnCollapse) is Path chev)
        {
            chev.Data = Geometry.Parse(_collapsed
                ? "M8.59 16.59L10 18l6-6-6-6-1.41 1.41L13.17 12z"
                : "M15.41 7.41L14 6l-6 6 6 6 1.41-1.41L10.83 12z");
        }

        foreach (var (_, lbl, icon) in _navItems)
        {
            lbl.Visibility = vis;
            icon.Margin = _collapsed ? new Thickness(4, 0, 0, 0) : new Thickness(0, 0, 10, 0);
        }
    }

    void BtnThemeToggle_Click(object sender, RoutedEventArgs e)
    {
        _lightSidebar = !_lightSidebar;
        if (_lightSidebar)
        {
            SidebarBorder.Background = new SolidColorBrush(Color.FromRgb(0xEA, 0xF5, 0xED));
            BrandCard.Background = Brushes.White;
            TxtBrandTitle.Foreground = Ui.Br("BrushDeepest");
            TxtSidebarOrg.Foreground = Ui.Br("BrushMutedText");
            RoleBadgeCard.Background = Ui.Br("BrushMint");
            TxtRoleBadge.Foreground = Ui.Br("BrushForest");
            TxtNavSection.Foreground = Ui.Br("BrushMutedText");
            TxtSupportSection.Foreground = Ui.Br("BrushMutedText");
            SupportBorder.BorderBrush = Ui.Br("BrushBorder");
            SidebarFooter.Background = new SolidColorBrush(Color.FromRgb(0xDA, 0xF1, 0xDE));
            SidebarFooter.BorderBrush = Ui.Br("BrushBorder");
            TxtUserFullName.Foreground = Ui.Br("BrushDeepest");
            TxtUserName.Foreground = Ui.Br("BrushForest");
            TxtSidebarHelp.Foreground = Ui.Br("BrushDeepest");
            IconSidebarHelp.Fill = Ui.Br("BrushForest");
            TxtSidebarAccess.Foreground = Ui.Br("BrushDeepest");
            IconSidebarAccess.Fill = Ui.Br("BrushForest");
            foreach (var (_, lbl, icon) in _navItems)
            {
                lbl.Foreground = Ui.Br("BrushDeepest");
                icon.Fill = Ui.Br("BrushForest");
            }
        }
        else
        {
            SidebarBorder.Background = Ui.Br("SidebarGradient");
            BrandCard.Background = new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
            TxtBrandTitle.Foreground = Brushes.White;
            TxtSidebarOrg.Foreground = Ui.Br("BrushMint");
            RoleBadgeCard.Background = Ui.Br("BrushEmerald");
            TxtRoleBadge.Foreground = Ui.Br("BrushMint");
            TxtNavSection.Foreground = Ui.Br("BrushSage");
            TxtSupportSection.Foreground = Ui.Br("BrushSage");
            SupportBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(0x1B, 0x42, 0x39));
            SidebarFooter.Background = Ui.Br("BrushDeepest");
            SidebarFooter.BorderBrush = new SolidColorBrush(Color.FromRgb(0x1B, 0x42, 0x39));
            TxtUserFullName.Foreground = Brushes.White;
            TxtUserName.Foreground = Ui.Br("BrushSage");
            TxtSidebarHelp.Foreground = new SolidColorBrush(Color.FromRgb(0xCB, 0xE4, 0xD2));
            IconSidebarHelp.Fill = new SolidColorBrush(Color.FromRgb(0xCB, 0xE4, 0xD2));
            TxtSidebarAccess.Foreground = new SolidColorBrush(Color.FromRgb(0xCB, 0xE4, 0xD2));
            IconSidebarAccess.Fill = new SolidColorBrush(Color.FromRgb(0xCB, 0xE4, 0xD2));
            foreach (var (_, lbl, icon) in _navItems)
            {
                lbl.Foreground = new SolidColorBrush(Color.FromRgb(0xCB, 0xE4, 0xD2));
                icon.Fill = new SolidColorBrush(Color.FromRgb(0xCB, 0xE4, 0xD2));
            }
        }
    }

    void BtnBackDash_Click(object sender, RoutedEventArgs e) => Navigate("Dashboard");
    void BtnVerifyDoc_Click(object sender, RoutedEventArgs e)
    {
        try { new VerifyDocumentDialog().ShowDialog(); }
        catch (Exception ex) { Ui.Warn(Ui.FriendlyError(ex)); }
    }
    void BtnHelp_Click(object sender, RoutedEventArgs e) => ToggleHelp(HelpDrawer.Visibility != Visibility.Visible);
    void BtnCloseHelp_Click(object sender, RoutedEventArgs e) => ToggleHelp(false);

    void BtnCloudStatus_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            new CloudStatusDialog(() =>
            {
                UpdateCloudPill(ConnectivityService.Current);
                Navigate(_currentMenu);
            }).ShowDialog();
        }
        catch (SessionRevokedException sre) { HandleSessionRevoked(sre); }
        catch (Exception ex) { Ui.Warn(Ui.FriendlyError(ex)); }
    }

    void BtnSidebarAccess_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            new AccessibilityDialog(() =>
            {
                Ui.ApplyAccessibility();
                Navigate(_currentMenu);
                ShowToast("Accessibility settings applied.");
            }).ShowDialog();
        }
        catch (Exception ex) { Ui.Warn(Ui.FriendlyError(ex)); }
    }

    void BtnBell_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dlg = new NotificationsDialog();
            if (dlg.ShowDialog() == true && !string.IsNullOrEmpty(dlg.SelectedTargetMenu))
                Navigate(dlg.SelectedTargetMenu, dlg.SelectedFilterHint);
        }
        catch (SessionRevokedException sre) { HandleSessionRevoked(sre); }
        catch (Exception ex) { Ui.Warn(Ui.FriendlyError(ex)); }
    }

    public void SetBusy(bool busy, string text = "Working...")
    {
        BusyBadge.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        TxtBusy.Text = text;
    }

    public void ShowToast(string message, bool isWarning = false)
    {
        var iconPath = new Path
        {
            Data = Geometry.Parse(isWarning
                ? "M1 21h22L12 2 1 21zm12-3h-2v-2h2v2zm0-4h-2v-4h2v4z"
                : "M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm-2 15l-5-5 1.41-1.41L10 14.17l7.59-7.59L19 8l-9 9z"),
            Fill = isWarning ? Ui.Br("BrushWarning") : Ui.Br("BrushMint"),
            Width = 17,
            Height = 17,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0)
        };

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(iconPath);
        row.Children.Add(new TextBlock
        {
            Text = message,
            Foreground = isWarning ? Ui.Br("BrushDeepest") : Brushes.White,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            MaxWidth = 340,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        });

        var slide = new TranslateTransform(Ui.ShouldAnimate ? 40 : 0, 0);
        var toast = new Border
        {
            Background = isWarning ? Ui.Br("BrushWarningSoft") : Ui.Br("BrushForest"),
            BorderBrush = isWarning ? Ui.Br("BrushWarning") : Ui.Br("BrushSage"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 10, 14, 10),
            Margin = new Thickness(0, 0, 0, 8),
            Effect = (System.Windows.Media.Effects.Effect)FindResource("CardShadow"),
            RenderTransform = slide,
            Cursor = Cursors.Hand,
            Child = row
        };

        void Dismiss()
        {
            if (Ui.ShouldAnimate)
            {
                var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(180));
                fadeOut.Completed += (_, _) => ToastHost.Children.Remove(toast);
                toast.BeginAnimation(OpacityProperty, fadeOut);
            }
            else
            {
                ToastHost.Children.Remove(toast);
            }
        }

        toast.MouseLeftButtonUp += (_, _) => Dismiss();
        ToastHost.Children.Add(toast);

        if (Ui.ShouldAnimate)
        {
            toast.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
            slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(40, 0, TimeSpan.FromMilliseconds(200))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
        }

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.6) };
        timer.Tick += (_, _) => { timer.Stop(); if (ToastHost.Children.Contains(toast)) Dismiss(); };
        timer.Start();
    }

    public void Navigate(string menu, string? filterHint = null)
    {
        _currentMenu = menu;
        BtnBackDash.Visibility = menu == "Dashboard" ? Visibility.Collapsed : Visibility.Visible;
        foreach (var (b, _, _) in _navItems)
            b.Tag = (b.CommandParameter?.ToString() == menu) ? "Active" : null;

        try
        {
            (string sub, UIElement view) = menu switch
            {
                "Dashboard" => Session.RoleID switch
                {
                    Roles.SuperAdmin => ("Organization overview and platform analytics", AdminViews.BuildDashboard(m => Navigate(m), Navigate)),
                    Roles.Administrator => ($"Staff overview, approvals, and activity for {Session.OrgName}", AdminViews.BuildDashboard(m => Navigate(m), Navigate)),
                    Roles.FinanceOfficer => ($"Donations, program balances, and fund analytics for {Session.OrgName}", FinanceViews.BuildDashboard(m => Navigate(m))),
                    Roles.ApprovingOfficer => ($"Approval queue, request analytics, and decisions for {Session.OrgName}", WorkflowViews.BuildApproverDashboard(m => Navigate(m))),
                    Roles.ProgramCoordinator => ("Assigned programs, available funds, and request tracker", WorkflowViews.BuildCoordinatorDashboard(m => Navigate(m))),
                    _ => ("Overview", new TextBlock())
                },

                "Organizations" => ("Manage partner organizations", AdminViews.BuildOrganizations()),
                "Administrators" => ("Manage organization administrators", AdminViews.BuildUsers(filterHint)),
                "Users" => ("Manage staff accounts, roles, and access", AdminViews.BuildUsers(filterHint)),
                "Assign Coordinators" => ("Assign program coordinators to active programs", AdminViews.BuildAssignCoordinators()),
                "Approval Threshold" => ("Set the amount requiring two approving officers", AdminViews.BuildThreshold()),
                "Expense Categories" => ("Manage active and inactive expense categories", AdminViews.BuildCategories()),
                "Donors" => Session.RoleID == Roles.Administrator
                    ? ("View registered donors and loyalty insights", FinanceViews.BuildDonors(readOnly: true))
                    : ("Manage individual and organization donors", FinanceViews.BuildDonors(readOnly: false)),
                "Audit Logs" => ("Track system activity and verify integrity", AdminViews.BuildAuditLogs(filterHint)),
                "Sync" => ("Synchronize records and inspect sync history", AdminViews.BuildSync()),
                "Backup" => ("Back up or restore system data", AdminViews.BuildBackup()),

                "Donations" => ("Record cash donations, filter records, and export receipts", FinanceViews.BuildDonations()),
                "Programs" => ("Manage programs, utilization, and funding runway", FinanceViews.BuildPrograms(canManage: true)),
                "Allocations" => ("Allocate general funds and manage program distributions", FinanceViews.BuildAllocations()),
                "Disbursements" => ("Release partial or full disbursements for approved requests", FinanceViews.BuildDisbursements()),
                "Liquidations" => Session.RoleID == Roles.ProgramCoordinator
                    ? ("Submit and track post-disbursement expense liquidations", WorkflowViews.BuildCoordinatorLiquidations())
                    : ("Verify submitted liquidations and reconcile unused fund returns", FinanceViews.BuildLiquidations()),
                "Transaction Ledger" => ("Unified ledger, liquidation returns, and cash reconciliation", FinanceViews.BuildTransactionLedger()),
                "Reports" => ("Financial analytics, PDF reports, and board packs", FinanceViews.BuildReports()),

                "Review Requests" => ("Review pending requests and record decisions", WorkflowViews.BuildReviewRequests()),
                "Program Balances" => ("Monitor live fund balances and funding runway", FinanceViews.BuildPrograms(canManage: false)),

                "My Programs" => ("View assigned programs and available balances", FinanceViews.BuildPrograms(canManage: false)),
                "Submit Request" => ("Submit a new expense request", WorkflowViews.BuildSubmitRequestView(m => Navigate(m))),
                "My Requests" => ("Track, edit, cancel, or resubmit your expense requests", WorkflowViews.BuildMyRequests(filterHint)),

                _ => ("Overview", new TextBlock { Text = "View not found." })
            };

            TxtPageTitle.Text = menu;
            TxtPageSub.Text = sub;
            TxtSidebarOrg.Text = Session.OrgID == null ? "System Administration" : Session.OrgName;
            PageHost.Content = view;
            RefreshBell();
            UpdateCloudPill(ConnectivityService.Current);

            if (Ui.ShouldAnimate)
            {
                PageHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
                PageSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(200))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
            }
        }
        catch (SessionRevokedException sre)
        {
            HandleSessionRevoked(sre);
        }
        catch (Exception ex)
        {
            Ui.Warn(Ui.FriendlyError(ex), "Navigation Error");
        }
    }

    void BtnChangePassword_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (new ChangePasswordDialog().ShowDialog() == true)
                ShowToast("Your password has been updated.");
        }
        catch (SessionRevokedException sre) { HandleSessionRevoked(sre); }
        catch (Exception ex) { Ui.Warn(Ui.FriendlyError(ex)); }
    }

    void BtnLogout_Click(object sender, RoutedEventArgs e)
    {
        if (!Ui.Confirm("Are you sure you want to log out?")) return;
        int? oid = Session.OrgID;
        int uid = Session.UserID;
        _ = Task.Run(() => { try { SyncService.SyncNow(allowSystemAuto: true, orgOverride: oid, userOverride: uid); } catch { } });
        ForceLogout(null);
    }

    public void HandleSessionRevoked(SessionRevokedException ex) => ForceLogout(ex.Message);

    public void ForceLogout(string? reason)
    {
        AuthService.Logout();
        var login = new LoginWindow();
        Application.Current.MainWindow = login;
        login.Show();
        Close();
        if (!string.IsNullOrEmpty(reason))
            MessageBox.Show(reason, "Session Ended", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
