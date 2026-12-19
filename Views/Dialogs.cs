using Microsoft.EntityFrameworkCore;
using Microsoft.Win32;
using NDFMS.Controllers;
using NDFMS.Data;
using NDFMS.Infrastructure;
using NDFMS.Models;
using NDFMS.Services;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace NDFMS.Views;

/// <summary>Shared UI builders, pagination, filter chips, hover popovers, analytics charts, and accessibility helpers.</summary>
public static class Ui
{
    public static Brush Br(string key) => (Brush)Application.Current.FindResource(key);

    public static bool ShouldAnimate => !AppPrefs.ReducedMotion;

    static bool CanUseCustomModal =>
        Application.Current?.MainWindow is Window w && w.IsLoaded && w.IsVisible;

    public static void Info(string msg, string title = "NDFMS")
    {
        if (CanUseCustomModal) new ConfirmDialog(title, msg, ConfirmKind.Info).ShowDialog();
        else MessageBox.Show(msg, title, MessageBoxButton.OK, MessageBoxImage.Information);
    }

    public static void Warn(string msg, string title = "Notice")
    {
        if (CanUseCustomModal) new ConfirmDialog(title, msg, ConfirmKind.Warning).ShowDialog();
        else MessageBox.Show(msg, title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    public static bool Confirm(string msg, string title = "Confirm")
    {
        if (CanUseCustomModal) return new ConfirmDialog(title, msg, ConfirmKind.Question).ShowDialog() == true;
        return MessageBox.Show(msg, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
    }

    public static void Toast(string msg, bool isWarning = false)
    {
        if (Application.Current.MainWindow is MainWindow mw)
            mw.ShowToast(msg, isWarning);
        else
            Info(msg);
    }

    public static async Task RunBusyAsync(string text, Func<Task> action)
    {
        var mw = Application.Current.MainWindow as MainWindow;
        mw?.SetBusy(true, text);
        try { await action(); }
        finally { mw?.SetBusy(false); }
    }

    public static string FriendlyError(Exception ex) => ErrorHandler.ToUserMessage(ex);

    public static void NumericOnly(TextBox tb)
    {
        tb.PreviewTextInput += (_, e) =>
        {
            bool ok = e.Text.All(c => char.IsDigit(c) || c == '.');
            if (e.Text == "." && tb.Text.Contains('.')) ok = false;
            e.Handled = !ok;
        };
        DataObject.AddPastingHandler(tb, (_, e) =>
        {
            if (e.DataObject.GetDataPresent(typeof(string)))
            {
                var pasted = (e.DataObject.GetData(typeof(string)) as string ?? "").Trim();
                if (!decimal.TryParse(pasted.Replace(",", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out var val) || val < 0)
                    e.CancelCommand();
            }
            else
            {
                e.CancelCommand();
            }
        });
    }

    public static void ApplyAccessibility()
    {
        var res = Application.Current?.Resources;
        if (res == null) return;

        int scale = AppPrefs.TextScaleIndex;
        res["AppFontSize"] = scale switch { 0 => 12d, 2 => 15d, 3 => 17d, _ => 13d };
        res["AppFontSmall"] = scale switch { 0 => 11d, 2 => 13.5d, 3 => 15d, _ => 12d };
        res["AppRowHeight"] = scale switch { 0 => 36d, 2 => 46d, 3 => 52d, _ => 40d };
        res["AppFontFamily"] = new FontFamily(AppPrefs.ReadableFont ? "Verdana" : "Segoe UI");
        res["AppFocusThickness"] = AppPrefs.BoldFocusRings ? 3.2d : 2d;
        res["BrushFocusRing"] = AppPrefs.HighContrast
            ? new SolidColorBrush(Color.FromRgb(0x00, 0x3D, 0x2E))
            : AppPrefs.BoldFocusRings
                ? new SolidColorBrush(Color.FromRgb(0x0E, 0x74, 0x90))
                : new SolidColorBrush(Color.FromRgb(0x23, 0x53, 0x47));

        bool hc = AppPrefs.HighContrast;
        res["BrushDeepest"] = new SolidColorBrush(hc ? Color.FromRgb(0x00, 0x00, 0x00) : Color.FromRgb(0x05, 0x1F, 0x20));
        res["BrushMutedText"] = new SolidColorBrush(hc ? Color.FromRgb(0x1E, 0x30, 0x2A) : Color.FromRgb(0x4C, 0x6B, 0x62));
        res["BrushBorder"] = new SolidColorBrush(hc ? Color.FromRgb(0x23, 0x53, 0x47) : Color.FromRgb(0xCF, 0xE2, 0xD4));
        res["BrushPageBg"] = new SolidColorBrush(hc ? Color.FromRgb(0xEA, 0xF2, 0xEC) : Color.FromRgb(0xF2, 0xF8, 0xF3));
        res["BrushKpiGreenBorder"] = new SolidColorBrush(hc ? Color.FromRgb(0x23, 0x53, 0x47) : Color.FromRgb(0xB6, 0xDB, 0xC2));
        res["KpiGreenGradient"] = new LinearGradientBrush(
            hc ? Color.FromRgb(0xFA, 0xFD, 0xFB) : Color.FromRgb(0xF4, 0xFB, 0xF6),
            hc ? Color.FromRgb(0xEC, 0xF6, 0xEF) : Color.FromRgb(0xE6, 0xF5, 0xEA),
            new Point(0, 0), new Point(1, 1));

        bool cb = AppPrefs.ColorblindSafe;
        res["BrushTeal"] = new SolidColorBrush(cb ? Color.FromRgb(0x00, 0x72, 0xB2) : Color.FromRgb(0x0D, 0x7A, 0x8A));
        res["BrushGold"] = new SolidColorBrush(cb ? Color.FromRgb(0xE6, 0x9F, 0x00) : Color.FromRgb(0xB8, 0x7A, 0x14));
        res["BrushCoral"] = new SolidColorBrush(cb ? Color.FromRgb(0xD5, 0x5E, 0x00) : Color.FromRgb(0xBF, 0x4F, 0x38));
        res["BrushIndigo"] = new SolidColorBrush(cb ? Color.FromRgb(0xCC, 0x79, 0xA7) : Color.FromRgb(0x4A, 0x56, 0x99));
        res["BrushWarning"] = new SolidColorBrush(cb ? Color.FromRgb(0xB4, 0x53, 0x09) : Color.FromRgb(0xB9, 0x77, 0x0E));
    }

    public static Brush[] ChartPalette() =>
    [
        Br("BrushEmerald"),
        Br("BrushTeal"),
        Br("BrushGold"),
        Br("BrushIndigo"),
        Br("BrushCoral")
    ];

    public static Border Card(UIElement child, Thickness? margin = null, Thickness? padding = null) => new()
    {
        Style = (Style)Application.Current.FindResource("CardBorder"),
        Margin = margin ?? new Thickness(0, 0, 0, 14),
        Padding = padding ?? new Thickness(18),
        Child = child
    };

    public static Border KpiCard(string label, string value, string sub, bool darkAccent = false, string? formulaTip = null, Action? onClick = null, Brush? accentStripe = null)
    {
        var indicator = accentStripe ?? Br("BrushEmerald");
        var indColor = (indicator as SolidColorBrush)?.Color ?? Color.FromRgb(0x23, 0x53, 0x47);

        var sp = new StackPanel();
        var topRow = new Grid();
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var labelWrap = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var dotRing = new Border
        {
            Width = 16,
            Height = 16,
            CornerRadius = new CornerRadius(8),
            Margin = new Thickness(0, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = darkAccent
                ? new SolidColorBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF))
                : new SolidColorBrush(Color.FromArgb(0x2A, indColor.R, indColor.G, indColor.B)),
            Child = new Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = darkAccent ? Br("BrushSage") : indicator,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        labelWrap.Children.Add(dotRing);
        labelWrap.Children.Add(new TextBlock
        {
            Text = label.ToUpperInvariant(),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = darkAccent ? Br("BrushMint") : Br("BrushForest"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        topRow.Children.Add(labelWrap);

        if (!string.IsNullOrEmpty(formulaTip))
        {
            var tip = HelpTip(formulaTip, darkAccent);
            System.Windows.Controls.Grid.SetColumn(tip, 1);
            topRow.Children.Add(tip);
        }
        sp.Children.Add(topRow);

        var valView = new Viewbox
        {
            Stretch = Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Left,
            MaxHeight = 34,
            Margin = new Thickness(0, 7, 0, 7),
            Child = new TextBlock
            {
                Text = value,
                FontSize = 24,
                FontWeight = FontWeights.Bold,
                Foreground = darkAccent ? Brushes.White : Br("BrushDeepest")
            }
        };
        sp.Children.Add(valView);

        var subPill = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 3, 8, 3),
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = darkAccent
                ? new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF))
                : new SolidColorBrush(Color.FromArgb(0x18, indColor.R, indColor.G, indColor.B)),
            Child = new TextBlock
            {
                Text = sub,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = darkAccent ? Br("BrushMint") : Br("BrushForest"),
                TextTrimming = TextTrimming.CharacterEllipsis
            }
        };
        sp.Children.Add(subPill);

        var slide = new TranslateTransform(0, 0);
        var defaultBorder = darkAccent ? Br("BrushForest") : Br("BrushKpiGreenBorder");
        var card = new Border
        {
            Background = darkAccent ? Br("HeroCardGradient") : Br("KpiGreenGradient"),
            BorderBrush = defaultBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16, 14, 16, 14),
            Effect = (System.Windows.Media.Effects.Effect)Application.Current.FindResource("SoftShadow"),
            RenderTransform = slide,
            Cursor = onClick != null ? Cursors.Hand : Cursors.Arrow,
            Child = sp
        };
        System.Windows.Automation.AutomationProperties.SetName(card, $"{label}: {value}. {sub}");

        card.MouseEnter += (_, _) =>
        {
            if (ShouldAnimate)
                slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-3, TimeSpan.FromMilliseconds(140)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            if (!darkAccent) card.BorderBrush = indicator;
        };
        card.MouseLeave += (_, _) =>
        {
            if (ShouldAnimate)
                slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(140)));
            else
                slide.Y = 0;
            if (!darkAccent) card.BorderBrush = Br("BrushKpiGreenBorder");
        };
        if (onClick != null) card.MouseLeftButtonUp += (_, _) => onClick();
        return card;
    }

    public static Border HelpTip(string tooltip, bool onDark = false) => new()
    {
        Width = 17,
        Height = 17,
        CornerRadius = new CornerRadius(9),
        Background = onDark ? new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)) : Br("BrushMint"),
        BorderBrush = onDark ? Br("BrushSage") : Br("BrushBorder"),
        BorderThickness = new Thickness(1),
        ToolTip = tooltip,
        Cursor = Cursors.Help,
        Child = new TextBlock
        {
            Text = "?",
            FontSize = 10.5,
            FontWeight = FontWeights.Bold,
            Foreground = onDark ? Brushes.White : Br("BrushForest"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        }
    };

    public static System.Windows.Controls.Primitives.UniformGrid KpiRow(params UIElement[] cards)
    {
        var g = new System.Windows.Controls.Primitives.UniformGrid { Columns = cards.Length, Margin = new Thickness(0, 0, 0, 16) };
        for (int i = 0; i < cards.Length; i++)
        {
            if (cards[i] is FrameworkElement fe)
                fe.Margin = new Thickness(i == 0 ? 0 : 6, 0, i == cards.Length - 1 ? 0 : 6, 0);
            g.Children.Add(cards[i]);
        }
        return g;
    }

    public static TextBlock SectionTitle(string text) => new()
    {
        Text = text,
        FontSize = 15,
        FontWeight = FontWeights.Bold,
        Foreground = Br("BrushDeepest"),
        Margin = new Thickness(0, 0, 0, 10)
    };

    public static TextBox SearchBox(string placeholder = "Search...", double width = 220)
    {
        var tb = new TextBox
        {
            Style = (Style)Application.Current.FindResource("SearchTextBox"),
            Tag = placeholder,
            Width = width
        };
        System.Windows.Automation.AutomationProperties.SetName(tb, placeholder);
        return tb;
    }

    public static StackPanel Labeled(string label, UIElement ctrl, string? tip = null)
    {
        var p = new StackPanel { Margin = new Thickness(0, 0, 10, 6) };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        head.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Br("BrushForest")
        });
        if (!string.IsNullOrEmpty(tip))
        {
            var h = HelpTip(tip);
            h.Margin = new Thickness(5, 0, 0, 0);
            head.Children.Add(h);
        }
        p.Children.Add(head);
        p.Children.Add(ctrl);
        return p;
    }

    public static DataGrid Grid() => new() { Style = (Style)Application.Current.FindResource("ModernDataGrid") };

    public static DataGridTextColumn Col(string header, string path, double width = 0, bool rightAlign = false)
    {
        var c = new DataGridTextColumn
        {
            Header = header,
            Binding = new Binding(path) { Mode = BindingMode.OneWay },
            Width = width > 0 ? new DataGridLength(width) : DataGridLength.Auto
        };
        if (rightAlign)
        {
            var st = new Style(typeof(TextBlock));
            st.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
            st.Setters.Add(new Setter(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right));
            st.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
            c.ElementStyle = st;
        }
        return c;
    }

    public static DataGridTextColumn FlexCol(string header, string path, double star = 1)
        => new() { Header = header, Binding = new Binding(path) { Mode = BindingMode.OneWay }, Width = new DataGridLength(star, DataGridLengthUnitType.Star) };

    /// <summary>Colorblind-safe status badge pairing a vector icon with status text.</summary>
    public static DataGridTemplateColumn StatusCol(string header = "Status", string path = "Status", double width = 138)
    {
        var col = new DataGridTemplateColumn { Header = header, Width = new DataGridLength(width) };
        var borderFactory = new FrameworkElementFactory(typeof(Border));
        borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
        borderFactory.SetValue(Border.PaddingProperty, new Thickness(8, 3, 9, 3));
        borderFactory.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
        borderFactory.SetBinding(Border.BackgroundProperty, new Binding(path) { Converter = StatusBgConverter.Instance, Mode = BindingMode.OneWay });

        var spFactory = new FrameworkElementFactory(typeof(StackPanel));
        spFactory.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);

        var iconFactory = new FrameworkElementFactory(typeof(System.Windows.Shapes.Path));
        iconFactory.SetBinding(System.Windows.Shapes.Path.DataProperty, new Binding(path) { Converter = StatusIconConverter.Instance, Mode = BindingMode.OneWay });
        iconFactory.SetBinding(System.Windows.Shapes.Path.FillProperty, new Binding(path) { Converter = StatusFgConverter.Instance, Mode = BindingMode.OneWay });
        iconFactory.SetValue(FrameworkElement.WidthProperty, 11.0);
        iconFactory.SetValue(FrameworkElement.HeightProperty, 11.0);
        iconFactory.SetValue(Shape.StretchProperty, Stretch.Uniform);
        iconFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        iconFactory.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 5, 0));

        var txtFactory = new FrameworkElementFactory(typeof(TextBlock));
        txtFactory.SetBinding(TextBlock.TextProperty, new Binding(path) { Mode = BindingMode.OneWay });
        txtFactory.SetValue(TextBlock.FontSizeProperty, 11.5);
        txtFactory.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        txtFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        txtFactory.SetBinding(TextBlock.ForegroundProperty, new Binding(path) { Converter = StatusFgConverter.Instance, Mode = BindingMode.OneWay });

        spFactory.AppendChild(iconFactory);
        spFactory.AppendChild(txtFactory);
        borderFactory.AppendChild(spFactory);
        col.CellTemplate = new DataTemplate { VisualTree = borderFactory };
        return col;
    }

    /// <summary>Visual Utilization Progress Bar column for Programs.</summary>
    public static DataGridTemplateColumn UtilizationCol(double width = 130)
    {
        var col = new DataGridTemplateColumn { Header = "Utilization", Width = new DataGridLength(width) };
        var wrap = new FrameworkElementFactory(typeof(StackPanel));
        wrap.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

        var bar = new FrameworkElementFactory(typeof(ProgressBar));
        bar.SetBinding(System.Windows.Controls.Primitives.RangeBase.ValueProperty, new Binding("UtilizationPercent") { Mode = BindingMode.OneWay });
        bar.SetValue(System.Windows.Controls.Primitives.RangeBase.MaximumProperty, 100.0);
        bar.SetValue(FrameworkElement.HeightProperty, 7.0);
        bar.SetValue(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(0xE4, 0xEF, 0xE7)));
        bar.SetBinding(Control.ForegroundProperty, new Binding("IsLowBalance") { Converter = LowBalanceBarBrushConverter.Instance, Mode = BindingMode.OneWay });
        bar.SetValue(Control.BorderThicknessProperty, new Thickness(0));

        var lbl = new FrameworkElementFactory(typeof(TextBlock));
        lbl.SetBinding(TextBlock.TextProperty, new Binding("HealthText") { Mode = BindingMode.OneWay });
        lbl.SetValue(TextBlock.FontSizeProperty, 10.5);
        lbl.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        lbl.SetValue(TextBlock.ForegroundProperty, Br("BrushMutedText"));
        lbl.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 2, 0, 0));

        wrap.AppendChild(bar);
        wrap.AppendChild(lbl);
        col.CellTemplate = new DataTemplate { VisualTree = wrap };
        return col;
    }

    public static Button Btn(string text, RoutedEventHandler onClick, string styleKey = "PrimaryButton", Thickness? margin = null)
    {
        var b = new Button { Content = text, Style = (Style)Application.Current.FindResource(styleKey) };
        System.Windows.Automation.AutomationProperties.SetName(b, text);
        if (margin is Thickness m) b.Margin = m;
        b.Click += onClick;
        return b;
    }

    public static string? PromptSavePdf(string defaultFileName)
    {
        var dlg = new SaveFileDialog
        {
            Filter = "PDF Document (*.pdf)|*.pdf",
            FileName = defaultFileName,
            DefaultExt = ".pdf"
        };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }

    public static void OfferOpenPdf(string filePath, string successMessage)
    {
        if (MessageBox.Show($"{successMessage}\n\nOpen the PDF file now?", "PDF Export Complete",
                MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
        {
            try
            {
                Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Warn($"PDF was saved successfully, but could not be opened automatically:\n{FriendlyError(ex)}");
            }
        }
    }
}

// =====================================================================================
//  QUICK FILTER CHIPS BAR (Live Counts)
// =====================================================================================
public sealed class FilterChipsBar : WrapPanel
{
    readonly List<(Button Btn, Border Badge, TextBlock BadgeTxt, string Key)> _buttons = [];
    public string ActiveKey { get; private set; } = "";
    public event Action<string>? SelectionChanged;

    public FilterChipsBar() => Margin = new Thickness(0, 0, 0, 10);

    public void SetChips(IEnumerable<(string Key, string Label, int Count)> chips, string? activeKey = null, Dictionary<string, string>? tooltips = null)
    {
        Children.Clear();
        _buttons.Clear();
        ActiveKey = activeKey ?? chips.FirstOrDefault().Key ?? "";

        foreach (var (key, label, count) in chips)
        {
            bool isAct = key == ActiveKey;

            var lblTxt = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
            var badgeTxt = new TextBlock
            {
                Text = count.ToString(),
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                Foreground = isAct ? Brushes.White : Ui.Br("BrushForest")
            };
            var badge = new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(7, 1, 7, 1),
                Margin = new Thickness(7, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Background = isAct ? new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)) : Brushes.White,
                Child = badgeTxt
            };
            var contentStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            contentStack.Children.Add(lblTxt);
            contentStack.Children.Add(badge);

            var btn = new Button
            {
                Content = contentStack,
                Cursor = Cursors.Hand,
                Margin = new Thickness(0, 0, 7, 5),
                Padding = new Thickness(12, 6, 10, 6),
                FontSize = 12,
                FontWeight = isAct ? FontWeights.Bold : FontWeights.SemiBold,
                Background = isAct ? Ui.Br("BrushEmerald") : Ui.Br("BrushMint"),
                Foreground = isAct ? Brushes.White : Ui.Br("BrushDeepest"),
                BorderBrush = isAct ? Ui.Br("BrushForest") : Ui.Br("BrushBorder"),
                BorderThickness = new Thickness(1)
            };
            if (tooltips != null && tooltips.TryGetValue(key, out var tip) && !string.IsNullOrWhiteSpace(tip))
                btn.ToolTip = tip;

            btn.Template = CreatePillTemplate();
            btn.Click += (_, _) =>
            {
                ActiveKey = key;
                UpdateStyles();
                SelectionChanged?.Invoke(key);
            };
            _buttons.Add((btn, badge, badgeTxt, key));
            Children.Add(btn);
        }
    }

    void UpdateStyles()
    {
        foreach (var (b, badge, badgeTxt, k) in _buttons)
        {
            bool isAct = k == ActiveKey;
            b.Background = isAct ? Ui.Br("BrushEmerald") : Ui.Br("BrushMint");
            b.Foreground = isAct ? Brushes.White : Ui.Br("BrushDeepest");
            b.BorderBrush = isAct ? Ui.Br("BrushForest") : Ui.Br("BrushBorder");
            b.FontWeight = isAct ? FontWeights.Bold : FontWeights.SemiBold;
            badge.Background = isAct ? new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)) : Brushes.White;
            badgeTxt.Foreground = isAct ? Brushes.White : Ui.Br("BrushForest");
        }
    }

    static ControlTemplate CreatePillTemplate()
    {
        var bd = new FrameworkElementFactory(typeof(Border));
        bd.SetBinding(Border.BackgroundProperty, new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
        bd.SetBinding(Border.BorderBrushProperty, new Binding("BorderBrush") { RelativeSource = RelativeSource.TemplatedParent });
        bd.SetBinding(Border.BorderThicknessProperty, new Binding("BorderThickness") { RelativeSource = RelativeSource.TemplatedParent });
        bd.SetBinding(Border.PaddingProperty, new Binding("Padding") { RelativeSource = RelativeSource.TemplatedParent });
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(15));
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        bd.AppendChild(cp);
        return new ControlTemplate(typeof(Button)) { VisualTree = bd };
    }
}

// =====================================================================================
//  REUSABLE PAGINATED DATAGRID WITH RICH HOVER PREVIEW & EMPTY-STATE CARD
// =====================================================================================
public sealed class PaginatedGrid<T> : StackPanel
{
    public DataGrid Grid { get; }
    List<T> _all = [];
    int _page = 1;
    int _pageSize = 10;

    readonly TextBlock _lblInfo = new() { FontSize = 12, Foreground = Ui.Br("BrushMutedText"), VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _lblPage = new() { FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Ui.Br("BrushDeepest"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
    readonly Button _btnPrev;
    readonly Button _btnNext;
    readonly ComboBox _cbSize;
    readonly Border _emptyCard;
    readonly StackPanel _emptyStack = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    Func<T, UIElement>? _hoverBuilder;
    Func<T, ContextMenu>? _contextMenuBuilder;

    public PaginatedGrid(double height = 390, int defaultPageSize = 10)
    {
        _pageSize = defaultPageSize;
        Grid = Ui.Grid();
        Grid.Height = height;

        Grid.LoadingRow += (_, e) =>
        {
            if (e.Row.Item is T item)
            {
                try
                {
                    if (_hoverBuilder != null)
                    {
                        e.Row.ToolTip = new ToolTip
                        {
                            Background = Brushes.Transparent,
                            BorderThickness = new Thickness(0),
                            Padding = new Thickness(0),
                            Content = new Border
                            {
                                Background = Brushes.White,
                                BorderBrush = Ui.Br("BrushSage"),
                                BorderThickness = new Thickness(1.2),
                                CornerRadius = new CornerRadius(10),
                                Padding = new Thickness(14, 10, 14, 10),
                                MaxWidth = 360,
                                Effect = (System.Windows.Media.Effects.Effect)Application.Current.FindResource("CardShadow"),
                                Child = _hoverBuilder(item)
                            }
                        };
                        ToolTipService.SetInitialShowDelay(e.Row, 280);
                        ToolTipService.SetShowDuration(e.Row, 15000);
                    }
                    if (_contextMenuBuilder != null)
                    {
                        e.Row.ContextMenu = _contextMenuBuilder(item);
                    }
                }
                catch { }
            }
        };

        _emptyCard = new Border
        {
            Height = height,
            Background = new SolidColorBrush(Color.FromRgb(0xF8, 0xFC, 0xF9)),
            BorderBrush = Ui.Br("BrushBorder"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Visibility = Visibility.Collapsed,
            Child = _emptyStack
        };

        _btnPrev = Ui.Btn("Previous", (_, _) => { if (_page > 1) { _page--; RenderPage(); } }, "SmallActionButton");
        _btnNext = Ui.Btn("Next", (_, _) => { if (_page < TotalPages) { _page++; RenderPage(); } }, "SmallActionButton");

        _cbSize = new ComboBox { Width = 68, Height = 30, FontSize = 12, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        foreach (var n in new[] { 10, 20, 50 }) _cbSize.Items.Add(n);
        _cbSize.SelectedItem = defaultPageSize;
        _cbSize.SelectionChanged += (_, _) =>
        {
            if (_cbSize.SelectedItem is int s) { _pageSize = s; _page = 1; RenderPage(); }
        };

        var footer = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(_lblInfo);
        left.Children.Add(new TextBlock { Text = "   |   Rows per page:", FontSize = 12, Foreground = Ui.Br("BrushMutedText"), VerticalAlignment = VerticalAlignment.Center });
        left.Children.Add(_cbSize);

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(_btnPrev);
        right.Children.Add(_lblPage);
        right.Children.Add(_btnNext);
        System.Windows.Controls.Grid.SetColumn(right, 1);

        footer.Children.Add(left);
        footer.Children.Add(right);

        Children.Add(Grid);
        Children.Add(_emptyCard);
        Children.Add(footer);
    }

    public void SetRowHover(Func<T, UIElement> builder) => _hoverBuilder = builder;
    public void SetRowContextMenu(Func<T, ContextMenu> builder) => _contextMenuBuilder = builder;

    public void SetEmptyState(string title, string message, string? actionText = null, Action? onAction = null)
    {
        _emptyStack.Children.Clear();
        _emptyStack.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.Bold, Foreground = Ui.Br("BrushDeepest"), HorizontalAlignment = HorizontalAlignment.Center });
        _emptyStack.Children.Add(new TextBlock { Text = message, FontSize = 13, Foreground = Ui.Br("BrushMutedText"), Margin = new Thickness(0, 4, 0, 14), HorizontalAlignment = HorizontalAlignment.Center });
        if (!string.IsNullOrEmpty(actionText) && onAction != null)
            _emptyStack.Children.Add(Ui.Btn(actionText, (_, _) => onAction(), "PrimaryButton"));
    }

    int TotalPages => Math.Max(1, (int)Math.Ceiling(_all.Count / (double)_pageSize));
    public IReadOnlyList<T> AllItems => _all;

    public void SetItems(IEnumerable<T> items)
    {
        _all = items.ToList();
        if (_page > TotalPages) _page = TotalPages;
        if (_page < 1) _page = 1;
        RenderPage();
    }

    void RenderPage()
    {
        int total = _all.Count;
        bool isEmpty = total == 0 && _emptyStack.Children.Count > 0;
        Grid.Visibility = isEmpty ? Visibility.Collapsed : Visibility.Visible;
        _emptyCard.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;

        int pages = TotalPages;
        var slice = _all.Skip((_page - 1) * _pageSize).Take(_pageSize).ToList();
        Grid.ItemsSource = slice;

        int start = total == 0 ? 0 : ((_page - 1) * _pageSize) + 1;
        int end = Math.Min(total, _page * _pageSize);
        _lblInfo.Text = total == 0 ? "No records found" : $"Showing {start}–{end} of {total}";
        _lblPage.Text = $"Page {_page} of {pages}";
        _btnPrev.IsEnabled = _page > 1;
        _btnNext.IsEnabled = _page < pages;
    }
}

// =====================================================================================
//  SMART ANALYTICS & INTERACTIVE VISUAL CHARTS
// =====================================================================================
public static class Analytics
{
    public record ChartItem(string Label, decimal Value, string ValueText, Brush Color);

    public static Border BarChartCard(string title, string subtitle, IReadOnlyList<ChartItem> items)
    {
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.Bold, Foreground = Ui.Br("BrushDeepest") });
        sp.Children.Add(new TextBlock { Text = subtitle, FontSize = 12, Foreground = Ui.Br("BrushMutedText"), Margin = new Thickness(0, 2, 0, 12) });

        if (items.Count == 0)
        {
            sp.Children.Add(new TextBlock { Text = "No data available for visualization.", FontSize = 12.5, Foreground = Ui.Br("BrushMutedText"), Margin = new Thickness(0, 8, 0, 8) });
            var emptyCard = Ui.Card(sp, new Thickness(0));
            emptyCard.VerticalAlignment = VerticalAlignment.Stretch;
            return emptyCard;
        }

        decimal total = Math.Max(1m, items.Sum(x => Math.Max(0m, x.Value)));
        decimal max = Math.Max(1m, items.Max(x => x.Value));
        foreach (var item in items)
        {
            var rowWrap = new Border
            {
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(6, 4, 6, 6),
                Margin = new Thickness(-6, 0, -6, 6),
                Background = Brushes.Transparent,
                ToolTip = $"{item.Label}\nValue: {item.ValueText} ({Math.Round(item.Value / total * 100m, 1):0.#}% of shown)"
            };
            rowWrap.MouseEnter += (_, _) => rowWrap.Background = new SolidColorBrush(Color.FromRgb(0xF0, 0xF8, 0xF2));
            rowWrap.MouseLeave += (_, _) => rowWrap.Background = Brushes.Transparent;

            var row = new StackPanel();
            var top = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            top.Children.Add(new TextBlock { Text = item.Label, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Ui.Br("BrushDeepest"), TextTrimming = TextTrimming.CharacterEllipsis });
            var valTxt = new TextBlock { Text = item.ValueText, FontSize = 12.5, FontWeight = FontWeights.Bold, Foreground = Ui.Br("BrushForest") };
            Grid.SetColumn(valTxt, 1);
            top.Children.Add(valTxt);
            row.Children.Add(top);

            double ratio = (double)Math.Max(0m, Math.Min(1m, item.Value / max));
            var track = new Border { Height = 10, CornerRadius = new CornerRadius(5), Background = new SolidColorBrush(Color.FromRgb(0xEA, 0xF3, 0xEC)) };
            var barGrid = new Grid();
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.02, ratio), GridUnitType.Star) });
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, 1.0 - Math.Max(0.02, ratio)), GridUnitType.Star) });
            var fill = new Border
            {
                Height = 10,
                CornerRadius = new CornerRadius(5),
                Background = item.Color,
                RenderTransformOrigin = new Point(0, 0.5),
                RenderTransform = new ScaleTransform(Ui.ShouldAnimate ? 0.05 : 1, 1)
            };
            fill.Loaded += (_, _) =>
            {
                if (!Ui.ShouldAnimate) return;
                ((ScaleTransform)fill.RenderTransform).BeginAnimation(ScaleTransform.ScaleXProperty,
                    new DoubleAnimation(0.05, 1, TimeSpan.FromMilliseconds(360)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            };
            barGrid.Children.Add(fill);
            track.Child = barGrid;

            row.Children.Add(track);
            rowWrap.Child = row;
            sp.Children.Add(rowWrap);
        }

        var barCard = Ui.Card(sp, new Thickness(0));
        barCard.VerticalAlignment = VerticalAlignment.Stretch;
        return barCard;
    }

    /// <summary>Vertical column bar chart with full-width gridlines, compact top values, and animated columns.</summary>
    public static Border ColumnChartCard(string title, string subtitle, IReadOnlyList<ChartItem> items)
    {
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.Bold, Foreground = Ui.Br("BrushDeepest") });
        sp.Children.Add(new TextBlock { Text = subtitle, FontSize = 12, Foreground = Ui.Br("BrushMutedText"), Margin = new Thickness(0, 2, 0, 12) });

        if (items.Count == 0)
        {
            sp.Children.Add(new TextBlock { Text = "No data available for visualization.", FontSize = 12.5, Foreground = Ui.Br("BrushMutedText"), Margin = new Thickness(0, 12, 0, 12) });
            var emptyCol = Ui.Card(sp, new Thickness(0));
            emptyCol.VerticalAlignment = VerticalAlignment.Stretch;
            return emptyCol;
        }

        decimal max = Math.Max(1m, items.Max(x => x.Value));
        double plotH = 152;
        var colsGrid = new Grid { MinHeight = plotH + 42, Margin = new Thickness(0, 4, 0, 0) };
        colsGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(plotH) });
        colsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, MinHeight = 38 });

        // Horizontal baseline & midlines spanning all columns
        var guideStack = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
        for (int g = 0; g < 3; g++)
        {
            guideStack.Children.Add(new Border
            {
                Height = plotH / 3,
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xE8, 0xF1, 0xEB)),
                BorderThickness = new Thickness(0, g == 0 ? 0 : 1, 0, g == 2 ? 1 : 0)
            });
        }
        Grid.SetRow(guideStack, 0);
        Grid.SetColumnSpan(guideStack, items.Count);
        colsGrid.Children.Add(guideStack);

        var barArea = new Grid();
        for (int i = 0; i < items.Count; i++)
        {
            colsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            barArea.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var item = items[i];
            bool isZero = item.Value <= 0;
            double h = isZero ? 4 : Math.Max(10, (double)Math.Max(0m, Math.Min(1m, item.Value / max)) * (plotH - 34));

            var colStack = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Bottom,
                HorizontalAlignment = HorizontalAlignment.Center,
                ToolTip = $"{item.Label}\n{item.ValueText}",
                Cursor = Cursors.Hand
            };
            colStack.Children.Add(new TextBlock
            {
                Text = Fmt.CompactLabel(item.ValueText, item.Value),
                FontSize = 10.5,
                FontWeight = FontWeights.Bold,
                Foreground = isZero ? Ui.Br("BrushMutedText") : Ui.Br("BrushForest"),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(2, 0, 2, 4)
            });

            var colBar = new Border
            {
                Width = Math.Min(46, Math.Max(20, 260.0 / Math.Max(1, items.Count))),
                Height = h,
                CornerRadius = new CornerRadius(6, 6, 2, 2),
                Background = item.Color,
                Opacity = isZero ? 0.35 : 1.0,
                RenderTransformOrigin = new Point(0.5, 1.0),
                RenderTransform = new ScaleTransform(1, Ui.ShouldAnimate && !isZero ? 0.05 : 1)
            };
            colBar.MouseEnter += (_, _) => colBar.Opacity = isZero ? 0.55 : 0.82;
            colBar.MouseLeave += (_, _) => colBar.Opacity = isZero ? 0.35 : 1.0;
            colBar.Loaded += (_, _) =>
            {
                if (!Ui.ShouldAnimate || isZero) return;
                ((ScaleTransform)colBar.RenderTransform).BeginAnimation(ScaleTransform.ScaleYProperty,
                    new DoubleAnimation(0.05, 1, TimeSpan.FromMilliseconds(380)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            };
            colStack.Children.Add(colBar);
            Grid.SetColumn(colStack, i);
            barArea.Children.Add(colStack);

            var lbl = new TextBlock
            {
                Text = item.Label,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = Ui.Br("BrushDeepest"),
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxHeight = 36,
                Margin = new Thickness(4, 6, 4, 0),
                ToolTip = item.Label
            };
            Grid.SetRow(lbl, 1);
            Grid.SetColumn(lbl, i);
            colsGrid.Children.Add(lbl);
        }

        Grid.SetRow(barArea, 0);
        Grid.SetColumnSpan(barArea, items.Count);
        colsGrid.Children.Add(barArea);
        sp.Children.Add(colsGrid);

        var colCard = Ui.Card(sp, new Thickness(0));
        colCard.VerticalAlignment = VerticalAlignment.Stretch;
        return colCard;
    }

    /// <summary>True WPF vector Donut Chart with auto-fitting center metric, crisp slice gaps, and non-overlapping legend.</summary>
    public static Border DonutChartCard(string title, string subtitle, IReadOnlyList<ChartItem> slices, string centerValue, string centerLabel)
    {
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.Bold, Foreground = Ui.Br("BrushDeepest") });
        sp.Children.Add(new TextBlock { Text = subtitle, FontSize = 12, Foreground = Ui.Br("BrushMutedText"), Margin = new Thickness(0, 2, 0, 12) });

        decimal total = slices.Sum(s => Math.Max(0m, s.Value));
        var layout = new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var ringHost = new Grid
        {
            Width = 168,
            Height = 168,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = $"{centerLabel}: {centerValue}"
        };
        var canvas = new Canvas { Width = 168, Height = 168 };
        double cx = 84, cy = 84, outerR = 75, innerR = 50;

        if (total <= 0)
        {
            canvas.Children.Add(new Ellipse
            {
                Width = outerR * 2, Height = outerR * 2,
                Stroke = new SolidColorBrush(Color.FromRgb(0xDF, 0xEC, 0xE3)),
                StrokeThickness = outerR - innerR,
                Fill = Brushes.Transparent
            });
            Canvas.SetLeft(canvas.Children[0], cx - outerR);
            Canvas.SetTop(canvas.Children[0], cy - outerR);
        }
        else
        {
            double midR = (outerR + innerR) / 2.0;
            double strokeW = outerR - innerR;
            var positive = slices.Where(s => s.Value > 0).ToList();

            if (positive.Count == 1)
            {
                var ring = new Ellipse
                {
                    Width = midR * 2, Height = midR * 2,
                    Stroke = positive[0].Color,
                    StrokeThickness = strokeW,
                    Fill = Brushes.Transparent,
                    ToolTip = $"{positive[0].Label}: {positive[0].ValueText} (100%)"
                };
                Canvas.SetLeft(ring, cx - midR);
                Canvas.SetTop(ring, cy - midR);
                canvas.Children.Add(ring);
            }
            else
            {
                // Enforce minimum 5-degree visibility per positive slice and normalize to 360 deg
                const double minDeg = 5.0;
                double[] sweeps = positive.Select(s => (double)(s.Value / total) * 360.0).ToArray();
                double fixedSum = 0;
                double flexSum = 0;
                for (int i = 0; i < sweeps.Length; i++)
                {
                    if (sweeps[i] < minDeg) fixedSum += minDeg;
                    else flexSum += sweeps[i];
                }
                if (fixedSum > 0 && flexSum > 0)
                {
                    double scale = Math.Max(0.1, (360.0 - fixedSum) / flexSum);
                    for (int i = 0; i < sweeps.Length; i++)
                        sweeps[i] = sweeps[i] < minDeg ? minDeg : sweeps[i] * scale;
                }

                double startDeg = -90.0;
                for (int i = 0; i < positive.Count; i++)
                {
                    var sl = positive[i];
                    double rawPct = (double)(sl.Value / total);
                    double sliceSpan = sweeps[i];
                    double drawSweep = Math.Max(2.5, sliceSpan - 1.5);
                    double a1 = (startDeg + 0.75) * Math.PI / 180.0;
                    double a2 = (startDeg + 0.75 + drawSweep) * Math.PI / 180.0;

                    var p1 = new Point(cx + midR * Math.Cos(a1), cy + midR * Math.Sin(a1));
                    var p2 = new Point(cx + midR * Math.Cos(a2), cy + midR * Math.Sin(a2));

                    var fig = new PathFigure { StartPoint = p1, IsClosed = false };
                    fig.Segments.Add(new ArcSegment(p2, new Size(midR, midR), 0, drawSweep > 180.0, SweepDirection.Clockwise, true));

                    var arcPath = new System.Windows.Shapes.Path
                    {
                        Stroke = sl.Color,
                        StrokeThickness = strokeW,
                        Data = new PathGeometry([fig]),
                        ToolTip = $"{sl.Label}: {sl.ValueText} ({Math.Round(rawPct * 100, 1):0.#}%)",
                        Cursor = Cursors.Hand
                    };
                    arcPath.MouseEnter += (_, _) => arcPath.Opacity = 0.80;
                    arcPath.MouseLeave += (_, _) => arcPath.Opacity = 1.0;
                    canvas.Children.Add(arcPath);

                    startDeg += sliceSpan;
                }
            }
        }

        ringHost.Children.Add(canvas);
        var centerStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 92 };
        centerStack.Children.Add(new Viewbox
        {
            Stretch = Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly,
            MaxWidth = 88,
            MaxHeight = 26,
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new TextBlock
            {
                Text = centerValue,
                FontSize = 15,
                FontWeight = FontWeights.Bold,
                Foreground = Ui.Br("BrushDeepest")
            }
        });
        centerStack.Children.Add(new TextBlock
        {
            Text = centerLabel,
            FontSize = 10.5,
            Foreground = Ui.Br("BrushMutedText"),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 2, 0, 0)
        });
        ringHost.Children.Add(centerStack);
        layout.Children.Add(ringHost);

        var legend = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        foreach (var sl in slices)
        {
            decimal pct = total > 0 ? Math.Round(sl.Value / total * 100m, 1) : 0m;
            var wrap = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6, 5, 6, 5),
                Margin = new Thickness(0, 0, 0, 3),
                Background = Brushes.Transparent,
                ToolTip = $"{sl.Label}: {sl.ValueText} ({pct:0.#}%)"
            };
            wrap.MouseEnter += (_, _) => wrap.Background = new SolidColorBrush(Color.FromRgb(0xF0, 0xF8, 0xF2));
            wrap.MouseLeave += (_, _) => wrap.Background = Brushes.Transparent;

            if (sl.ValueText.Length > 7)
            {
                var st = new StackPanel();
                var r1 = new Grid();
                r1.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                r1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                r1.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                r1.Children.Add(new Ellipse { Width = 10, Height = 10, Fill = sl.Color, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
                var lbl = new TextBlock { Text = sl.Label, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Ui.Br("BrushDeepest"), TextTrimming = TextTrimming.CharacterEllipsis };
                Grid.SetColumn(lbl, 1);
                var pctTxt = new TextBlock { Text = $"{pct:0.#}%", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Ui.Br("BrushMutedText"), Margin = new Thickness(6, 0, 0, 0) };
                Grid.SetColumn(pctTxt, 2);
                r1.Children.Add(lbl);
                r1.Children.Add(pctTxt);
                st.Children.Add(r1);
                st.Children.Add(new TextBlock { Text = sl.ValueText, FontSize = 12, FontWeight = FontWeights.Bold, Foreground = Ui.Br("BrushForest"), Margin = new Thickness(18, 1, 0, 0) });
                wrap.Child = st;
            }
            else
            {
                var r = new Grid();
                r.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                r.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                r.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                r.Children.Add(new Ellipse { Width = 10, Height = 10, Fill = sl.Color, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
                var lbl = new TextBlock { Text = sl.Label, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Ui.Br("BrushDeepest"), TextTrimming = TextTrimming.CharacterEllipsis };
                Grid.SetColumn(lbl, 1);
                var val = new TextBlock { Text = $"{sl.ValueText} ({pct:0.#}%)", FontSize = 12, FontWeight = FontWeights.Bold, Foreground = Ui.Br("BrushForest"), Margin = new Thickness(8, 0, 0, 0) };
                Grid.SetColumn(val, 2);
                r.Children.Add(lbl);
                r.Children.Add(val);
                wrap.Child = r;
            }
            legend.Children.Add(wrap);
        }
        Grid.SetColumn(legend, 2);
        layout.Children.Add(legend);

        sp.Children.Add(layout);
        var donutCard = Ui.Card(sp, new Thickness(0));
        donutCard.VerticalAlignment = VerticalAlignment.Stretch;
        return donutCard;
    }

    /// <summary>Grouped dual-bar comparison chart with full-width header, clean legend pills, and aligned series values.</summary>
    public static Border ComparisonBarChartCard(string title, string subtitle,
        string series1Label, Brush series1Brush, string series2Label, Brush series2Brush,
        IReadOnlyList<(string Label, decimal Val1, string Val1Text, decimal Val2, string Val2Text)> items)
    {
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.Bold, Foreground = Ui.Br("BrushDeepest") });
        sp.Children.Add(new TextBlock { Text = subtitle, FontSize = 12, Foreground = Ui.Br("BrushMutedText"), Margin = new Thickness(0, 2, 0, 8) });

        var legRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        void AddLeg(string l, Brush b)
        {
            var pill = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            pill.Children.Add(new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(3), Background = b, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            pill.Children.Add(new TextBlock { Text = l, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Ui.Br("BrushDeepest"), VerticalAlignment = VerticalAlignment.Center });
            legRow.Children.Add(new Border
            {
                Background = Ui.Br("BrushPageBg"),
                BorderBrush = Ui.Br("BrushBorder"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(0, 0, 8, 4),
                Child = pill
            });
        }
        AddLeg(series1Label, series1Brush);
        AddLeg(series2Label, series2Brush);
        sp.Children.Add(legRow);

        if (items.Count == 0)
        {
            sp.Children.Add(new TextBlock { Text = "No comparison data available.", FontSize = 12.5, Foreground = Ui.Br("BrushMutedText"), Margin = new Thickness(0, 8, 0, 8) });
            var emptyComp = Ui.Card(sp, new Thickness(0));
            emptyComp.VerticalAlignment = VerticalAlignment.Stretch;
            return emptyComp;
        }

        decimal max = Math.Max(1m, items.Max(x => Math.Max(x.Val1, x.Val2)));
        foreach (var item in items)
        {
            var wrap = new Border
            {
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(6, 5, 6, 6),
                Margin = new Thickness(-6, 0, -6, 6),
                Background = Brushes.Transparent,
                ToolTip = $"{item.Label}\n{series1Label}: {item.Val1Text}\n{series2Label}: {item.Val2Text}"
            };
            wrap.MouseEnter += (_, _) => wrap.Background = new SolidColorBrush(Color.FromRgb(0xF0, 0xF8, 0xF2));
            wrap.MouseLeave += (_, _) => wrap.Background = Brushes.Transparent;

            var row = new StackPanel();
            row.Children.Add(new TextBlock
            {
                Text = item.Label,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Ui.Br("BrushDeepest"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 0, 4)
            });

            void AddBar(decimal v, string valText, Brush b, bool boldVal)
            {
                var line = new Grid { Margin = new Thickness(0, 0, 0, 3) };
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var track = new Border { Height = 7, CornerRadius = new CornerRadius(3.5), Background = new SolidColorBrush(Color.FromRgb(0xEA, 0xF3, 0xEC)), VerticalAlignment = VerticalAlignment.Center };
                if (v > 0)
                {
                    double r = (double)Math.Max(0m, Math.Min(1m, v / max));
                    var bg = new Grid();
                    bg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.03, r), GridUnitType.Star) });
                    bg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, 1.0 - Math.Max(0.03, r)), GridUnitType.Star) });
                    bg.Children.Add(new Border { Height = 7, CornerRadius = new CornerRadius(3.5), Background = b });
                    track.Child = bg;
                }
                line.Children.Add(track);

                var valBlk = new TextBlock
                {
                    Text = valText,
                    MinWidth = 96,
                    FontSize = 11,
                    FontWeight = boldVal ? FontWeights.Bold : FontWeights.SemiBold,
                    Foreground = boldVal ? Ui.Br("BrushForest") : Ui.Br("BrushMutedText"),
                    TextAlignment = TextAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(valBlk, 2);
                line.Children.Add(valBlk);
                row.Children.Add(line);
            }
            AddBar(item.Val1, item.Val1Text, series1Brush, true);
            AddBar(item.Val2, item.Val2Text, series2Brush, false);

            wrap.Child = row;
            sp.Children.Add(wrap);
        }

        var compCard = Ui.Card(sp, new Thickness(0));
        compCard.VerticalAlignment = VerticalAlignment.Stretch;
        return compCard;
    }

    public static Border SegmentedBreakdownCard(string title, string subtitle, IReadOnlyList<ChartItem> segments)
    {
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.Bold, Foreground = Ui.Br("BrushDeepest") });
        sp.Children.Add(new TextBlock { Text = subtitle, FontSize = 12, Foreground = Ui.Br("BrushMutedText"), Margin = new Thickness(0, 2, 0, 12) });

        decimal total = segments.Sum(s => Math.Max(0m, s.Value));
        var barTrack = new Border { Height = 16, CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(Color.FromRgb(0xEA, 0xF3, 0xEC)), Margin = new Thickness(0, 0, 0, 14), ClipToBounds = true };
        var barGrid = new Grid();

        if (total > 0)
        {
            for (int i = 0; i < segments.Count; i++)
            {
                double weight = (double)Math.Max(0.01m, segments[i].Value / total);
                barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(weight, GridUnitType.Star) });
                decimal pctSeg = Math.Round(segments[i].Value / total * 100m, 1);
                var seg = new Border { Background = segments[i].Color, ToolTip = $"{segments[i].Label}: {segments[i].ValueText} ({pctSeg:0.#}%)" };
                Grid.SetColumn(seg, i);
                barGrid.Children.Add(seg);
            }
        }
        barTrack.Child = barGrid;
        sp.Children.Add(barTrack);

        foreach (var seg in segments)
        {
            decimal pct = total > 0 ? Math.Round(seg.Value / total * 100m, 1) : 0m;
            var wrap = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(-6, 0, -6, 3), Background = Brushes.Transparent };
            wrap.MouseEnter += (_, _) => wrap.Background = new SolidColorBrush(Color.FromRgb(0xF0, 0xF8, 0xF2));
            wrap.MouseLeave += (_, _) => wrap.Background = Brushes.Transparent;

            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            row.Children.Add(new Ellipse { Width = 10, Height = 10, Fill = seg.Color, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            var lbl = new TextBlock { Text = seg.Label, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Ui.Br("BrushDeepest") };
            Grid.SetColumn(lbl, 1);
            var val = new TextBlock { Text = $"{seg.ValueText} ({pct:0.#}%)", FontSize = 12.5, FontWeight = FontWeights.Bold, Foreground = Ui.Br("BrushForest") };
            Grid.SetColumn(val, 2);

            row.Children.Add(lbl);
            row.Children.Add(val);
            wrap.Child = row;
            sp.Children.Add(wrap);
        }

        var segCard = Ui.Card(sp, new Thickness(0));
        segCard.VerticalAlignment = VerticalAlignment.Stretch;
        return segCard;
    }

    public static Border InsightBanner(string title, string message, bool warn = false, Action? onClick = null)
    {
        var iconPath = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(warn
                ? "M1 21h22L12 2 1 21zm12-3h-2v-2h2v2zm0-4h-2v-4h2v4z"
                : "M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm1 15h-2v-6h2v6zm0-8h-2V7h2v2z"),
            Fill = warn ? Ui.Br("BrushWarning") : Ui.Br("BrushEmerald"),
            Width = 18,
            Height = 18,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0)
        };

        var txt = new StackPanel();
        txt.Children.Add(new TextBlock { Text = title, FontSize = 12.5, FontWeight = FontWeights.Bold, Foreground = warn ? Ui.Br("BrushWarning") : Ui.Br("BrushForest"), TextWrapping = TextWrapping.Wrap });
        txt.Children.Add(new TextBlock { Text = message, FontSize = 12.5, Foreground = Ui.Br("BrushDeepest"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(iconPath, 0);
        Grid.SetColumn(txt, 1);
        row.Children.Add(iconPath);
        row.Children.Add(txt);

        var bd = new Border
        {
            Background = warn ? Ui.Br("BrushWarningSoft") : Ui.Br("BrushMint"),
            BorderBrush = warn ? Ui.Br("BrushWarning") : Ui.Br("BrushSage"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 10, 14, 10),
            Margin = new Thickness(0, 0, 0, 12),
            Cursor = onClick != null ? Cursors.Hand : Cursors.Arrow,
            Child = row
        };
        if (onClick != null) bd.MouseLeftButtonUp += (_, _) => onClick();
        return bd;
    }
}

public sealed class StatusBgConverter : IValueConverter
{
    public static readonly StatusBgConverter Instance = new();
    public object Convert(object value, Type t, object p, CultureInfo c)
    {
        var s = value?.ToString() ?? "";
        return s switch
        {
            "Active" or "Recorded" or "Approved" or "Disbursed" or "Success" or "Synced" or "Approve" or "Backup" or "Restore" or "Export" or "Matched" or "Verified" or "Healthy" or "Verified Matched" or "Normal"
                => new SolidColorBrush(Color.FromRgb(0xDA, 0xF1, 0xDE)),
            "Pending" or "Partially Approved" or "Partially Disbursed" or "Submitted" or "Draft" or "Conflict" or "Returned" or "Returned for Revision" or "Return" or "Suspended" or "Warning" or "Review"
                => new SolidColorBrush(Color.FromRgb(0xFE, 0xF5, 0xE7)),
            "Voided" or "Rejected" or "Locked" or "Reversed" or "Failed" or "Reject" or "Void" or "Restricted" or "Archived" or "Orphan" or "Error"
                => new SolidColorBrush(Color.FromRgb(0xFD, 0xEC, 0xEC)),
            _ => new SolidColorBrush(Color.FromRgb(0xEB, 0xF0, 0xED))
        };
    }
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotImplementedException();
}

public sealed class StatusFgConverter : IValueConverter
{
    public static readonly StatusFgConverter Instance = new();
    public object Convert(object value, Type t, object p, CultureInfo c)
    {
        var s = value?.ToString() ?? "";
        return s switch
        {
            "Active" or "Recorded" or "Approved" or "Disbursed" or "Success" or "Synced" or "Approve" or "Backup" or "Restore" or "Export" or "Matched" or "Verified" or "Healthy" or "Verified Matched" or "Normal"
                => new SolidColorBrush(Color.FromRgb(0x16, 0x38, 0x32)),
            "Pending" or "Partially Approved" or "Partially Disbursed" or "Submitted" or "Draft" or "Conflict" or "Returned" or "Returned for Revision" or "Return" or "Suspended" or "Warning" or "Review"
                => new SolidColorBrush(Color.FromRgb(0x9A, 0x5B, 0x04)),
            "Voided" or "Rejected" or "Locked" or "Reversed" or "Failed" or "Reject" or "Void" or "Restricted" or "Archived" or "Orphan" or "Error"
                => new SolidColorBrush(Color.FromRgb(0xA6, 0x26, 0x26)),
            _ => new SolidColorBrush(Color.FromRgb(0x40, 0x5D, 0x54))
        };
    }
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotImplementedException();
}

public sealed class StatusIconConverter : IValueConverter
{
    public static readonly StatusIconConverter Instance = new();
    public object Convert(object value, Type t, object p, CultureInfo c)
    {
        var s = value?.ToString() ?? "";
        string path = s switch
        {
            "Active" or "Recorded" or "Approved" or "Disbursed" or "Success" or "Synced" or "Approve" or "Backup" or "Restore" or "Export" or "Matched" or "Verified" or "Healthy" or "Verified Matched" or "Normal"
                => "M9 16.17L4.83 12l-1.42 1.41L9 19 21 7l-1.41-1.41z",
            "Pending" or "Partially Approved" or "Partially Disbursed" or "Submitted" or "Draft" or "Conflict" or "Returned" or "Returned for Revision" or "Return" or "Suspended" or "Warning" or "Review"
                => "M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm1 11h-4V7h2v4h2v2z",
            "Voided" or "Rejected" or "Locked" or "Reversed" or "Failed" or "Reject" or "Void" or "Restricted" or "Archived" or "Orphan" or "Error"
                => "M19 6.41L17.59 5 12 10.59 6.41 5 5 6.41 10.59 12 5 17.59 6.41 19 12 13.41 17.59 19 19 17.59 13.41 12z",
            _ => "M12 2a10 10 0 1 0 0 20 10 10 0 0 0 0-20z"
        };
        return Geometry.Parse(path);
    }
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotImplementedException();
}

public sealed class LowBalanceBarBrushConverter : IValueConverter
{
    public static readonly LowBalanceBarBrushConverter Instance = new();
    public object Convert(object value, Type t, object p, CultureInfo c)
        => value is true ? Ui.Br("BrushWarning") : Ui.Br("BrushEmerald");
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotImplementedException();
}

// =====================================================================================
//  BASE MODAL DIALOG (Esc to Close + Friendly Error Trapping)
// =====================================================================================
public abstract class ModalDialog : Window
{
    protected readonly StackPanel Body = new() { Margin = new Thickness(0, 4, 0, 10) };
    protected readonly StackPanel Footer = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
    readonly TextBlock _errTxt = new() { Foreground = Ui.Br("BrushDanger"), FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    readonly Border _errBox;

    protected ModalDialog(string title, string subtitle, double width = 490)
    {
        Title = title;
        Width = Math.Min(width, SystemParameters.WorkArea.Width - 36);
        MaxHeight = Math.Min(SystemParameters.WorkArea.Height - 40, 760);
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        if (Application.Current?.MainWindow is Window mw && mw.IsVisible && !ReferenceEquals(mw, this))
            Owner = mw;
        else
        {
            var active = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsVisible && !ReferenceEquals(w, this));
            if (active != null) Owner = active;
        }
        ResizeMode = ResizeMode.NoResize;
        Background = Ui.Br("BrushPageBg");

        Loaded += (_, _) =>
        {
            if (Ui.ShouldAnimate)
                BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
        };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; DialogResult = false; } };

        _errBox = new Border
        {
            Background = Ui.Br("BrushDangerSoft"),
            BorderBrush = Ui.Br("BrushDanger"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(20, 12, 20, 0),
            Visibility = Visibility.Collapsed,
            Child = _errTxt
        };

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new Border
        {
            Background = Ui.Br("HeroCardGradient"),
            Padding = new Thickness(20, 14, 20, 14),
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = title, FontSize = 16.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White },
                    new TextBlock { Text = subtitle, FontSize = 12, Foreground = Ui.Br("BrushMint"), Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap }
                }
            }
        };
        Grid.SetRow(header, 0);

        Grid.SetRow(_errBox, 1);

        var scroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(20, 14, 20, 8),
            Content = Body
        };
        Grid.SetRow(scroller, 2);

        var footerBar = new Border
        {
            Background = Brushes.White,
            BorderBrush = Ui.Br("BrushBorder"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(20, 12, 20, 14),
            Child = Footer
        };
        Grid.SetRow(footerBar, 3);

        root.Children.Add(header);
        root.Children.Add(_errBox);
        root.Children.Add(scroller);
        root.Children.Add(footerBar);
        Content = root;
    }

    protected void ShowError(string msg) { _errTxt.Text = msg; _errBox.Visibility = Visibility.Visible; }
    protected void ClearError() => _errBox.Visibility = Visibility.Collapsed;

    protected TextBox AddTextField(string label, string initial = "", bool readOnly = false, bool multiline = false, bool numericOnly = false)
    {
        Body.Children.Add(new TextBlock { Text = label, Style = (Style)Application.Current.FindResource("FieldLabel") });
        var tb = new TextBox
        {
            Text = initial,
            IsReadOnly = readOnly,
            Style = (Style)Application.Current.FindResource("ModernTextBox"),
            Margin = new Thickness(0, 0, 0, 10)
        };
        if (numericOnly) Ui.NumericOnly(tb);
        if (multiline)
        {
            tb.Height = 76;
            tb.AcceptsReturn = true;
            tb.TextWrapping = TextWrapping.Wrap;
            tb.VerticalContentAlignment = VerticalAlignment.Top;
            tb.Padding = new Thickness(10, 8, 10, 8);
        }
        Body.Children.Add(tb);
        return tb;
    }

    protected PasswordBox AddPasswordField(string label)
    {
        Body.Children.Add(new TextBlock { Text = label, Style = (Style)Application.Current.FindResource("FieldLabel") });
        var pb = new PasswordBox { Style = (Style)Application.Current.FindResource("ModernPasswordBox"), Margin = new Thickness(0, 0, 0, 10) };
        Body.Children.Add(pb);
        return pb;
    }

    protected ComboBox AddComboField(string label)
    {
        Body.Children.Add(new TextBlock { Text = label, Style = (Style)Application.Current.FindResource("FieldLabel") });
        var cb = new ComboBox { Style = (Style)Application.Current.FindResource("ModernComboBox"), Margin = new Thickness(0, 0, 0, 10) };
        Body.Children.Add(cb);
        return cb;
    }

    protected void AddSaveCancel(string saveText, Action onSave)
    {
        Footer.Children.Add(Ui.Btn("Cancel", (_, _) => DialogResult = false, "OutlineButton", new Thickness(0, 0, 8, 0)));
        Footer.Children.Add(Ui.Btn(saveText, (_, _) =>
        {
            ClearError();
            try
            {
                onSave();
                DialogResult = true;
            }
            catch (SessionRevokedException sre)
            {
                DialogResult = false;
                if (Application.Current?.MainWindow is MainWindow mw)
                    mw.HandleSessionRevoked(sre);
            }
            catch (Exception ex)
            {
                ShowError(Ui.FriendlyError(ex));
            }
        }, "PrimaryButton"));
    }
}

// =====================================================================================
//  CONCRETE DIALOGS & THEMED CONFIRMATION DIALOG
// =====================================================================================
public enum ConfirmKind { Info, Warning, Question }

public sealed class ConfirmDialog : ModalDialog
{
    public ConfirmDialog(string title, string message, ConfirmKind kind = ConfirmKind.Question)
        : base(title, kind == ConfirmKind.Warning ? "Please review this notice before continuing." : kind == ConfirmKind.Info ? "System notification" : "Please confirm this action.", 460)
    {
        var iconPath = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(kind == ConfirmKind.Warning
                ? "M1 21h22L12 2 1 21zm12-3h-2v-2h2v2zm0-4h-2v-4h2v4z"
                : kind == ConfirmKind.Question
                    ? "M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm1 17h-2v-2h2v2zm2.07-7.75l-.9.92C13.45 12.9 13 13.5 13 15h-2v-.5c0-1.1.45-2.1 1.17-2.83l1.24-1.26c.37-.36.59-.86.59-1.41 0-1.1-.9-2-2-2s-2 .9-2 2H8c0-2.21 1.79-4 4-4s4 1.79 4 4c0 .88-.36 1.68-.93 2.25z"
                    : "M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm-2 15l-5-5 1.41-1.41L10 14.17l7.59-7.59L19 8l-9 9z"),
            Fill = kind == ConfirmKind.Warning ? Ui.Br("BrushWarning") : kind == ConfirmKind.Question ? Ui.Br("BrushTeal") : Ui.Br("BrushEmerald"),
            Width = 22, Height = 22, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 12, 0)
        };

        var msgTxt = new TextBlock
        {
            Text = message,
            FontSize = 13.5,
            Foreground = Ui.Br("BrushDeepest"),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(iconPath);
        Grid.SetColumn(msgTxt, 1);
        row.Children.Add(msgTxt);

        Body.Children.Add(new Border
        {
            Background = kind == ConfirmKind.Warning ? Ui.Br("BrushWarningSoft") : Ui.Br("BrushMint"),
            BorderBrush = kind == ConfirmKind.Warning ? Ui.Br("BrushWarning") : Ui.Br("BrushSage"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 12, 14, 12),
            Child = row
        });

        if (kind == ConfirmKind.Question)
        {
            Footer.Children.Add(Ui.Btn("Cancel", (_, _) => DialogResult = false, "OutlineButton", new Thickness(0, 0, 8, 0)));
            Footer.Children.Add(Ui.Btn("Confirm", (_, _) => DialogResult = true, "PrimaryButton"));
        }
        else
        {
            Footer.Children.Add(Ui.Btn("OK", (_, _) => DialogResult = true, "PrimaryButton"));
        }
    }
}

public sealed class ChangePasswordDialog : ModalDialog
{
    public ChangePasswordDialog() : base("Change Password", "Update your account password (minimum 8 characters, letters & numbers).", 430)
    {
        var cur = AddPasswordField("Current Password *");
        var next = AddPasswordField("New Password *");
        var conf = AddPasswordField("Confirm New Password *");
        AddSaveCancel("Update Password", () => AuthService.ChangePassword(cur.Password, next.Password, conf.Password));
    }
}

public sealed class OrganizationDialog : ModalDialog
{
    public OrganizationDialog(Organization? existing = null)
        : base(existing == null ? "Add Organization" : "Edit Organization",
            existing == null ? "Create a new NGO organization and optionally its initial Administrator." : "Update NGO organization profile.", 490)
    {
        var name = AddTextField("Organization Name *", existing?.OrgName ?? "");
        var addr = AddTextField("Address", existing?.Address ?? "");
        var contact = AddTextField("Contact Number", existing?.ContactNo ?? "");

        CheckBox? chkAdmin = null;
        TextBox? admFull = null, admUser = null;
        PasswordBox? admPw = null;

        if (existing == null)
        {
            chkAdmin = new CheckBox { Content = "Also create initial Administrator account now", IsChecked = false, FontWeight = FontWeights.SemiBold, FontSize = 12.5, Foreground = Ui.Br("BrushForest"), Margin = new Thickness(0, 4, 0, 8) };
            Body.Children.Add(chkAdmin);

            var admBox = new StackPanel { Visibility = Visibility.Collapsed };
            admBox.Children.Add(new TextBlock { Text = "Administrator Full Name *", Style = (Style)Application.Current.FindResource("FieldLabel") });
            admFull = new TextBox { Style = (Style)Application.Current.FindResource("ModernTextBox"), Margin = new Thickness(0, 0, 0, 8) };
            admBox.Children.Add(admFull);
            admBox.Children.Add(new TextBlock { Text = "Administrator Username *", Style = (Style)Application.Current.FindResource("FieldLabel") });
            admUser = new TextBox { Style = (Style)Application.Current.FindResource("ModernTextBox"), Margin = new Thickness(0, 0, 0, 8) };
            admBox.Children.Add(admUser);
            admBox.Children.Add(new TextBlock { Text = "Administrator Password *", Style = (Style)Application.Current.FindResource("FieldLabel") });
            admPw = new PasswordBox { Style = (Style)Application.Current.FindResource("ModernPasswordBox"), Margin = new Thickness(0, 0, 0, 8) };
            admBox.Children.Add(admPw);
            Body.Children.Add(admBox);

            chkAdmin.Checked += (_, _) => admBox.Visibility = Visibility.Visible;
            chkAdmin.Unchecked += (_, _) => admBox.Visibility = Visibility.Collapsed;

            bool admUserEdited = false;
            bool admUpdating = false;
            admUser.TextChanged += (_, _) => { if (!admUpdating) admUserEdited = !string.IsNullOrWhiteSpace(admUser.Text); };
            admFull.TextChanged += (_, _) =>
            {
                if (admUserEdited || admFull.Text.Trim().Length < 3) return;
                try
                {
                    admUpdating = true;
                    admUser.Text = RegisterService.SuggestUserName(admFull.Text);
                }
                catch { }
                finally { admUpdating = false; }
            };
        }

        AddSaveCancel("Save", () =>
        {
            if (existing == null && chkAdmin?.IsChecked == true)
                OrgService.SaveWithAdmin(name.Text, addr.Text, contact.Text, admFull!.Text, admUser!.Text, admPw!.Password);
            else
                OrgService.Save(existing?.OrgID, name.Text, addr.Text, contact.Text);
        });
    }
}

public sealed class OrgProfileDialog : ModalDialog
{
    public OrgProfileDialog() : base("Organization Profile",
        "Update your NGO profile details shown on financial reports, vouchers, and receipts.", 470)
    {
        var org = AdminService.MyOrg();
        var name = AddTextField("Organization Name *", org.OrgName);
        var addr = AddTextField("Registered Address", org.Address ?? "", multiline: true);
        var contact = AddTextField("Contact Details", org.ContactNo ?? "");
        AddTextField("Current Status", org.Status, readOnly: true);

        AddSaveCancel("Save Profile", () =>
            AdminService.UpdateOrgProfile(name.Text, addr.Text, contact.Text));
    }
}

public sealed class RolePermissionsDialog : ModalDialog
{
    public RolePermissionsDialog() : base("Team Permissions Overview",
        "View what each staff role can access, approve, and manage across the system.", 980)
    {
        Body.Children.Add(Analytics.InsightBanner("Role Access & Data Protection",
            $"Signed in as {Roles.Name(Session.RoleID)}. All actions are automatically verified against your organization and role permissions."));

        var grid = Ui.Grid();
        grid.MaxHeight = 380;
        grid.AutoGenerateColumns = false;
        grid.IsReadOnly = true;
        grid.HeadersVisibility = DataGridHeadersVisibility.Column;
        grid.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;

        void AddCol(string header, string binding, double width, bool center = false, double minWidth = 0)
        {
            var col = new DataGridTextColumn
            {
                Header = header,
                Binding = new System.Windows.Data.Binding(binding) { Mode = System.Windows.Data.BindingMode.OneWay },
                Width = width > 0 ? new DataGridLength(width) : new DataGridLength(1, DataGridLengthUnitType.Star),
                MinWidth = minWidth
            };
            var st = new Style(typeof(TextBlock));
            if (center)
            {
                st.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Center));
                st.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
            }
            else
            {
                st.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
            }
            col.ElementStyle = st;
            grid.Columns.Add(col);
        }

        AddCol("Permission / Capability", "Capability", 0, false, 315);
        AddCol("Module", "Module", 115);
        AddCol("SuperAdmin", "SuperAdmin", 104, center: true);
        AddCol("Admin", "Administrator", 90, center: true);
        AddCol("Finance", "FinanceOfficer", 90, center: true);
        AddCol("Approver", "ApprovingOfficer", 92, center: true);
        AddCol("Coordinator", "ProgramCoordinator", 104, center: true);

        grid.ItemsSource = Rbac.MatrixSummary();

        Body.Children.Add(grid);
        Footer.Children.Add(Ui.Btn("Close", (_, _) => DialogResult = true, "PrimaryButton"));
    }
}

public sealed class UserDialog : ModalDialog
{
    public UserDialog(UserService.UserRow? existing = null, int? preselectOrgId = null)
        : base(existing == null ? "New User Account" : "Edit User Account",
            Session.RoleID == Roles.SuperAdmin
                ? "Create or update an organization administrator."
                : $"Create or update a staff account in {Session.OrgName}.", 470)
    {
        ComboBox? orgCb = null;
        if (Session.RoleID == Roles.SuperAdmin)
        {
            orgCb = AddComboField("Organization *");
            var orgs = OrgService.List().Where(o => o.Status == "Active" || o.OrgID == existing?.OrgID).ToList();
            orgCb.ItemsSource = orgs;
            orgCb.DisplayMemberPath = "OrgName";
            int? targetOid = existing?.OrgID ?? preselectOrgId;
            if (targetOid is int oid) orgCb.SelectedItem = orgs.FirstOrDefault(o => o.OrgID == oid);
            else if (orgs.Count > 0) orgCb.SelectedIndex = 0;
            if (existing != null) orgCb.IsEnabled = false;
        }

        var roleCb = AddComboField("Role *");
        var allowedRoles = Session.RoleID == Roles.SuperAdmin
            ? new[] { Roles.Administrator }
            : new[] { Roles.FinanceOfficer, Roles.ApprovingOfficer, Roles.ProgramCoordinator };
        foreach (var r in allowedRoles)
            roleCb.Items.Add(new ComboBoxItem { Content = Roles.Name(r), Tag = r });
        roleCb.SelectedIndex = existing != null ? Math.Max(0, Array.IndexOf(allowedRoles, existing.RoleID)) : 0;

        var fullName = AddTextField("Full Name *", existing?.FullName ?? "");
        var userName = AddTextField("Username *", existing?.UserName ?? "");
        var pw = AddPasswordField(existing == null ? "Password *" : "New Password (optional)");

        if (existing == null)
        {
            bool userEdited = false;
            bool updating = false;
            userName.TextChanged += (_, _) => { if (!updating) userEdited = !string.IsNullOrWhiteSpace(userName.Text); };
            fullName.TextChanged += (_, _) =>
            {
                if (userEdited || fullName.Text.Trim().Length < 3) return;
                try
                {
                    updating = true;
                    userName.Text = RegisterService.SuggestUserName(fullName.Text);
                }
                catch { }
                finally { updating = false; }
            };
        }

        AddSaveCancel("Save", () =>
        {
            int? orgId = Session.RoleID == Roles.SuperAdmin ? (orgCb?.SelectedItem as Organization)?.OrgID : Session.OrgID;
            int roleId = (int)((ComboBoxItem)roleCb.SelectedItem).Tag;
            UserService.Save(existing?.UserID, orgId, roleId, fullName.Text, userName.Text, string.IsNullOrEmpty(pw.Password) ? null : pw.Password);
        });
    }
}

public sealed class ResetPasswordDialog : ModalDialog
{
    public ResetPasswordDialog(UserService.UserRow user)
        : base("Reset Password", $"Set a new password for {user.FullName} (@{user.UserName}).", 430)
    {
        var pw = AddPasswordField("New Password *");
        var conf = AddPasswordField("Confirm Password *");
        AddSaveCancel("Reset Password", () =>
        {
            if (pw.Password != conf.Password) throw new BusinessException("Passwords do not match.");
            UserService.ResetPassword(user.UserID, pw.Password);
        });
    }
}

public sealed class AssignCoordinatorDialog : ModalDialog
{
    public AssignCoordinatorDialog() : base("Assign Coordinator (Batch)", "Assign a Program Coordinator to one or multiple active programs at once.", 480)
    {
        var userCb = AddComboField("Program Coordinator *");
        var coords = AdminService.Coordinators();
        userCb.ItemsSource = coords;
        userCb.DisplayMemberPath = "FullName";
        if (coords.Count > 0) userCb.SelectedIndex = 0;

        Body.Children.Add(new TextBlock { Text = "Select Active Program(s) *", Style = (Style)Application.Current.FindResource("FieldLabel") });
        var progs = ProgramService.List(activeOnly: true);
        var checkPanel = new StackPanel();
        var boxes = new List<(CheckBox Cb, int ProgramId)>();
        foreach (var p in progs)
        {
            var cb = new CheckBox { Content = $"{p.ProgramCode} — {p.ProgramName}", Margin = new Thickness(0, 3, 0, 3), FontSize = 13 };
            boxes.Add((cb, p.ProgramID));
            checkPanel.Children.Add(cb);
        }
        if (progs.Count == 0)
            checkPanel.Children.Add(new TextBlock { Text = "No active programs available.", Foreground = Ui.Br("BrushMutedText") });

        Body.Children.Add(new Border
        {
            Background = Brushes.White,
            BorderBrush = Ui.Br("BrushBorder"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 6, 10, 6),
            MaxHeight = 175,
            Margin = new Thickness(0, 0, 0, 10),
            Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = checkPanel }
        });

        AddSaveCancel("Assign Selected", () =>
        {
            if (userCb.SelectedItem is not User u) throw new BusinessException("No active Program Coordinator available.");
            var selectedIds = boxes.Where(b => b.Cb.IsChecked == true).Select(b => b.ProgramId).ToList();
            AdminService.AssignMultiple(selectedIds, u.UserID);
        });
    }
}

public sealed class CategoryDialog : ModalDialog
{
    public CategoryDialog(ExpenseCategory? existing = null)
        : base(existing == null ? "Add Expense Category" : "Edit Expense Category", "Organize expense requests by category with clear descriptions.", 450)
    {
        var name = AddTextField("Category Name *", existing?.CategoryName ?? "");
        var desc = AddTextField("Description (Optional)", existing?.Description ?? "", multiline: true);
        AddSaveCancel("Save", () => AdminService.SaveCategory(existing?.CategoryID, name.Text, desc.Text));
    }
}

public sealed class DonorDialog : ModalDialog
{
    public DonorDialog(Donor? existing = null)
        : base(existing == null ? "Add Donor" : "Edit Donor",
            "Manage individual and organization donor records.", 470)
    {
        var typeCb = AddComboField("Donor Type *");
        typeCb.Items.Add("Individual");
        typeCb.Items.Add("Organization");
        typeCb.SelectedItem = existing?.DonorType == "Organization" ? "Organization" : "Individual";

        var name = AddTextField("Donor Name *", existing?.DonorName ?? "");
        var contact = AddTextField("Contact Number", existing?.ContactNo ?? "");
        var email = AddTextField("Email Address", existing?.Email ?? "");
        var addr = AddTextField("Address", existing?.Address ?? "");

        ComboBox? statusCb = null;
        if (existing != null)
        {
            statusCb = AddComboField("Status");
            statusCb.Items.Add("Active");
            statusCb.Items.Add("Inactive");
            statusCb.SelectedItem = existing.Status;
        }

        AddSaveCancel("Save", () =>
        {
            var saved = DonorService.Save(existing?.DonorID, typeCb.SelectedItem?.ToString() ?? "Individual",
                name.Text, contact.Text, email.Text, addr.Text);
            if (existing != null && statusCb?.SelectedItem is string st && st != existing.Status)
                DonorService.SetStatus(saved.DonorID, st);
        });
    }
}

public sealed class ProgramDialog : ModalDialog
{
    public ProgramDialog(Models.Program? existing = null)
        : base(existing == null ? "Add Program" : "Edit Program",
            "Programs can be closed once Fund Balance is ₱0.00 and no open requests remain.", 480)
    {
        var code = AddTextField("Program Code * (e.g. FEED-01)", existing?.ProgramCode ?? "");
        var name = AddTextField("Program Name *", existing?.ProgramName ?? "");
        var desc = AddTextField("Description", existing?.Description ?? "", multiline: true);

        if (existing == null)
        {
            bool codeEdited = false;
            bool codeUpdating = false;
            code.TextChanged += (_, _) => { if (!codeUpdating) codeEdited = !string.IsNullOrWhiteSpace(code.Text); };
            name.TextChanged += (_, _) =>
            {
                if (codeEdited || name.Text.Trim().Length < 3) return;
                try
                {
                    codeUpdating = true;
                    code.Text = ProgramService.SuggestCode(name.Text);
                }
                catch { }
                finally { codeUpdating = false; }
            };
        }

        var datesGrid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        datesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        datesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        datesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var spStart = new StackPanel();
        spStart.Children.Add(new TextBlock { Text = "Start Date *", Style = (Style)Application.Current.FindResource("FieldLabel") });
        var dpStart = new DatePicker { SelectedDate = existing?.StartDate ?? DateTime.Today, Style = (Style)Application.Current.FindResource("ModernDatePicker") };
        spStart.Children.Add(dpStart);

        var spEnd = new StackPanel();
        spEnd.Children.Add(new TextBlock { Text = "End Date (Optional)", Style = (Style)Application.Current.FindResource("FieldLabel") });
        var dpEnd = new DatePicker { SelectedDate = existing?.EndDate, Style = (Style)Application.Current.FindResource("ModernDatePicker") };
        spEnd.Children.Add(dpEnd);
        Grid.SetColumn(spEnd, 2);

        datesGrid.Children.Add(spStart);
        datesGrid.Children.Add(spEnd);
        Body.Children.Add(datesGrid);

        ComboBox? statusCb = null;
        if (existing != null)
        {
            statusCb = AddComboField("Program Status");
            statusCb.Items.Add("Active");
            statusCb.Items.Add("Closed");
            statusCb.SelectedItem = existing.Status;
        }

        AddSaveCancel("Save", () =>
        {
            var saved = ProgramService.Save(existing?.ProgramID, code.Text, name.Text, desc.Text,
                dpStart.SelectedDate ?? DateTime.Today, dpEnd.SelectedDate);
            if (existing != null && statusCb?.SelectedItem is string st && st != existing.Status)
                ProgramService.SetStatus(saved.ProgramID, st);
        });
    }
}

public sealed class RecordDonationDialog : ModalDialog
{
    public bool OpenAllocateAfterSave { get; private set; }

    public RecordDonationDialog() : base("Record Cash Donation",
        "Record a cash donation and classify it as General or Restricted.", 510)
    {
        AddTextField("Reference No.", DonationService.NextRefNo(), readOnly: true);

        var donors = DonorService.List(includeInactive: false);
        var donorSearch = AddTextField("Search Donor", "");
        var donorCb = AddComboField("Donor *");
        donorCb.ItemsSource = donors;
        donorCb.DisplayMemberPath = "DonorName";
        if (donors.Count > 0) donorCb.SelectedIndex = 0;

        donorSearch.TextChanged += (_, _) =>
        {
            var q = donorSearch.Text.Trim();
            var currentId = (donorCb.SelectedItem as DonorService.DonorRow)?.DonorID;
            var filtered = string.IsNullOrWhiteSpace(q)
                ? donors
                : donors.Where(d => d.DonorName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                    d.DonorType.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
            donorCb.ItemsSource = filtered;
            var match = currentId.HasValue ? filtered.FirstOrDefault(d => d.DonorID == currentId.Value) : null;
            donorCb.SelectedItem = match ?? filtered.FirstOrDefault();
        };

        var row = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var spAmt = new StackPanel();
        spAmt.Children.Add(new TextBlock { Text = "Amount (PHP) *", Style = (Style)Application.Current.FindResource("FieldLabel") });
        var amtTxt = new TextBox { Style = (Style)Application.Current.FindResource("ModernTextBox") };
        Ui.NumericOnly(amtTxt);
        spAmt.Children.Add(amtTxt);

        var presetAmounts = new WrapPanel { Margin = new Thickness(0, 5, 0, 0) };
        foreach (var (lbl, val) in new[] { ("₱5k", 5000m), ("₱10k", 10000m), ("₱25k", 25000m), ("₱50k", 50000m), ("₱100k", 100000m) })
        {
            var b = Ui.Btn(lbl, (_, _) => amtTxt.Text = val.ToString("0.00", CultureInfo.InvariantCulture), "SmallActionButton", new Thickness(0, 0, 4, 2));
            b.Padding = new Thickness(7, 2, 7, 2);
            b.FontSize = 11;
            presetAmounts.Children.Add(b);
        }
        spAmt.Children.Add(presetAmounts);

        var spDate = new StackPanel();
        spDate.Children.Add(new TextBlock { Text = "Donation Date *", Style = (Style)Application.Current.FindResource("FieldLabel") });
        var datePick = new DatePicker { SelectedDate = DateTime.Today, DisplayDateEnd = DateTime.Today, Style = (Style)Application.Current.FindResource("ModernDatePicker") };
        spDate.Children.Add(datePick);
        Grid.SetColumn(spDate, 2);

        row.Children.Add(spAmt);
        row.Children.Add(spDate);
        Body.Children.Add(row);

        Body.Children.Add(new TextBlock { Text = "Classification *", Style = (Style)Application.Current.FindResource("FieldLabel") });
        var rbGeneral = new RadioButton { Content = "General (Unallocated pool)", IsChecked = true, FontSize = 13, Margin = new Thickness(0, 0, 14, 6) };
        var rbRestricted = new RadioButton { Content = "Restricted (Auto-allocates 100% to program)", FontSize = 13, Margin = new Thickness(0, 0, 0, 10) };
        Body.Children.Add(rbGeneral);
        Body.Children.Add(rbRestricted);

        var progPanel = new StackPanel { Visibility = Visibility.Collapsed };
        progPanel.Children.Add(new TextBlock { Text = "Designated Program *", Style = (Style)Application.Current.FindResource("FieldLabel") });
        var progCb = new ComboBox { Style = (Style)Application.Current.FindResource("ModernComboBox"), Margin = new Thickness(0, 0, 0, 6) };
        var progs = ProgramService.List(activeOnly: true);
        progCb.ItemsSource = progs;
        progCb.DisplayMemberPath = "ProgramName";
        if (progs.Count > 0) progCb.SelectedIndex = 0;
        progPanel.Children.Add(progCb);

        var endDateWarn = new TextBlock { FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Ui.Br("BrushWarning"), Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 8) };
        progPanel.Children.Add(endDateWarn);
        progCb.SelectionChanged += (_, _) =>
        {
            if (progCb.SelectedItem is Models.Program pr && pr.EndDate is DateTime ed && ed.Date < DateTime.Today)
            {
                endDateWarn.Text = $"Note: Program end date ({Fmt.Date(ed)}) has passed.";
                endDateWarn.Visibility = Visibility.Visible;
            }
            else endDateWarn.Visibility = Visibility.Collapsed;
        };
        Body.Children.Add(progPanel);

        var remarks = AddTextField("Remarks (Optional)", "", multiline: true);

        var dupHost = new StackPanel();
        Body.Children.Add(dupHost);

        void CheckDuplicate()
        {
            dupHost.Children.Clear();
            if (donorCb.SelectedItem is not DonorService.DonorRow d) return;
            if (!decimal.TryParse(amtTxt.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var a) || a <= 0) return;
            var dup = SmartService.DetectDonationDuplicate(d.DonorID, a, datePick.SelectedDate ?? DateTime.Today);
            if (dup != null)
                dupHost.Children.Add(Analytics.InsightBanner(dup.Title, dup.Message, warn: true));
        }

        donorCb.SelectionChanged += (_, _) =>
        {
            CheckDuplicate();
            if (donorCb.SelectedItem is not DonorService.DonorRow d) return;
            try
            {
                var lastPid = DonationService.LastRestrictedProgramForDonor(d.DonorID);
                if (lastPid is int lp)
                {
                    var match = progs.FirstOrDefault(p => p.ProgramID == lp);
                    if (match != null) progCb.SelectedItem = match;
                }
            }
            catch { }
        };
        amtTxt.TextChanged += (_, _) => CheckDuplicate();
        datePick.SelectedDateChanged += (_, _) => CheckDuplicate();

        var autoRemarkBtn = Ui.Btn("Auto-Fill Remarks", (_, _) =>
        {
            var donorName = (donorCb.SelectedItem as DonorService.DonorRow)?.DonorName ?? "Donor";
            var progName = rbRestricted.IsChecked == true && progCb.SelectedItem is Models.Program p ? $" for {p.ProgramName}" : " (General pool)";
            remarks.Text = $"Cash contribution from {donorName}{progName}";
        }, "SmallActionButton", new Thickness(0, -4, 0, 8));
        autoRemarkBtn.HorizontalAlignment = HorizontalAlignment.Left;
        Body.Children.Add(autoRemarkBtn);

        var btnSaveAlloc = Ui.Btn("Save & Allocate Now", (_, _) => SaveAction(allocateNow: true), "SecondaryButton", new Thickness(0, 0, 8, 0));

        rbGeneral.Checked += (_, _) => { progPanel.Visibility = Visibility.Collapsed; btnSaveAlloc.Visibility = Visibility.Visible; };
        rbRestricted.Checked += (_, _) => { progPanel.Visibility = Visibility.Visible; btnSaveAlloc.Visibility = Visibility.Collapsed; };

        Footer.Children.Add(Ui.Btn("Cancel", (_, _) => DialogResult = false, "OutlineButton", new Thickness(0, 0, 8, 0)));
        Footer.Children.Add(btnSaveAlloc);
        Footer.Children.Add(Ui.Btn("Save Donation", (_, _) => SaveAction(allocateNow: false), "PrimaryButton"));

        void SaveAction(bool allocateNow)
        {
            ClearError();
            try
            {
                if (donorCb.SelectedItem is not DonorService.DonorRow donor)
                    throw new BusinessException("Please select a donor.");
                if (!decimal.TryParse(amtTxt.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var amount))
                    throw new BusinessException("Please enter a valid numeric amount.");
                bool restricted = rbRestricted.IsChecked == true;
                int? pid = restricted ? (progCb.SelectedItem as Models.Program)?.ProgramID : null;
                DonationService.Record(donor.DonorID, amount, datePick.SelectedDate ?? DateTime.Today,
                    restricted ? "Restricted" : "General", pid, remarks.Text);
                OpenAllocateAfterSave = allocateNow && !restricted;
                DialogResult = true;
            }
            catch (Exception ex)
            {
                ShowError(Ui.FriendlyError(ex));
            }
        }
    }
}

public sealed class DonationDetailsDialog : ModalDialog
{
    public DonationDetailsDialog(DonationService.DonationRow d)
        : base($"Donation {d.ReferenceNo}", $"{d.Classification} Cash Donation • {d.Status}", 510)
    {
        AddRow("Reference No.", d.ReferenceNo);
        AddRow("Authenticity Seal", d.SealCode);
        AddRow("Date Received", d.DateText);
        AddRow("Donor", d.DonorName);
        AddRow("Amount", d.AmountText);
        AddRow("Classification", d.Classification);
        AddRow("Designated Program", d.DesignatedProgramName);
        if (d.Classification == "General") AddRow("Unallocated Balance", d.UnallocatedText);
        AddRow("Recorded By", d.RecordedByName);
        AddRow("Storage Status", d.StorageText);
        AddRow("Remarks", string.IsNullOrEmpty(d.Remarks) ? "-" : d.Remarks);
        if (d.IsVoided) AddRow("Void Reason", d.VoidReason);

        var allocs = AllocationService.List().Where(a => a.DonationID == d.DonationID).ToList();
        Body.Children.Add(new TextBlock { Text = "Transaction Timeline", Style = (Style)Application.Current.FindResource("FieldLabel"), Margin = new Thickness(0, 8, 0, 5) });
        var spTimeline = new StackPanel();
        spTimeline.Children.Add(new TextBlock { Text = $"1. Donation Recorded ({d.DateText}) • {d.AmountText} by {d.RecordedByName} [{d.Classification}]", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Ui.Br("BrushDeepest"), Margin = new Thickness(0, 0, 0, 3) });
        int step = 2;
        foreach (var a in allocs)
            spTimeline.Children.Add(new TextBlock { Text = $"{step++}. Allocated to {a.ProgramName} ({a.DateText}): {a.AmountText} [{a.AllocationType}, {a.Status}]", FontSize = 12, Foreground = Ui.Br("BrushDeepest"), Margin = new Thickness(0, 0, 0, 3) });
        if (d.IsVoided)
            spTimeline.Children.Add(new TextBlock { Text = $"{step}. Donation Voided — Reason: {d.VoidReason}", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Ui.Br("BrushDanger") });
        Body.Children.Add(new Border { Background = Ui.Br("BrushMint"), BorderBrush = Ui.Br("BrushSage"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7, 10, 7), Child = spTimeline });

        Footer.Children.Add(Ui.Btn("Print Receipt PDF", (_, _) =>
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
        }, "SecondaryButton", new Thickness(0, 0, 8, 0)));
        Footer.Children.Add(Ui.Btn("Close", (_, _) => DialogResult = true, "PrimaryButton"));
    }

    void AddRow(string label, string val)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(155) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, Foreground = Ui.Br("BrushMutedText"), FontSize = 12.5 });
        var v = new TextBlock { Text = val, Foreground = Ui.Br("BrushDeepest"), FontWeight = FontWeights.SemiBold, FontSize = 13, TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(v, 1);
        g.Children.Add(v);
        Body.Children.Add(g);
    }
}

public sealed class AllocateGeneralDialog : ModalDialog
{
    public AllocateGeneralDialog() : base("Allocate Funds", "Distribute unallocated general funds to an active program.", 520)
    {
        var donCb = AddComboField("Source Donation *");
        var options = AllocationService.GeneralDonationsWithUnallocated();
        donCb.ItemsSource = options;
        donCb.DisplayMemberPath = "Display";
        if (options.Count > 0) donCb.SelectedIndex = 0;

        var progCb = AddComboField("Target Program *");
        var balances = ProgramService.ListWithBalances(activeOnly: true);
        progCb.ItemsSource = balances;
        progCb.DisplayMemberPath = "ProgramName";
        if (balances.Count > 0) progCb.SelectedIndex = 0;

        Body.Children.Add(new TextBlock { Text = "Amount to Allocate (PHP) *", Style = (Style)Application.Current.FindResource("FieldLabel") });
        var amtRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        amtRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        amtRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        amtRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var amt = new TextBox { Text = options.Count > 0 ? options[0].Unallocated.ToString("0.00") : "", Style = (Style)Application.Current.FindResource("ModernTextBox") };
        Ui.NumericOnly(amt);
        amtRow.Children.Add(amt);

        var quickPct = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (lbl, frac) in new[] { ("25%", 0.25m), ("50%", 0.50m), ("Max (100%)", 1.00m) })
        {
            var b = Ui.Btn(lbl, (_, _) =>
            {
                if (donCb.SelectedItem is AllocationService.GeneralDonationOption don)
                    amt.Text = decimal.Round(don.Unallocated * frac, 2).ToString("0.00", CultureInfo.InvariantCulture);
            }, frac == 1.00m ? "SecondaryButton" : "OutlineButton", new Thickness(frac == 0.25m ? 0 : 4, 0, 0, 0));
            b.Padding = new Thickness(10, 6, 10, 6);
            quickPct.Children.Add(b);
        }
        Grid.SetColumn(quickPct, 2);
        amtRow.Children.Add(quickPct);
        Body.Children.Add(amtRow);

        var previewTxt = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Ui.Br("BrushForest"), TextWrapping = TextWrapping.Wrap };
        Body.Children.Add(new Border
        {
            Background = Ui.Br("BrushMint"),
            BorderBrush = Ui.Br("BrushSage"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(11, 7, 11, 7),
            Margin = new Thickness(0, 0, 0, 10),
            Child = previewTxt
        });

        void RefreshPreview()
        {
            if (progCb.SelectedItem is ProgramService.ProgramRow pr &&
                decimal.TryParse(amt.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var val) && val > 0)
            {
                previewTxt.Text = $"{pr.ProgramName} Available: {pr.AvailableText}  →  After Allocation: {Fmt.Peso(pr.AvailableBalance + val)}";
            }
            else if (progCb.SelectedItem is ProgramService.ProgramRow pr2)
            {
                previewTxt.Text = $"{pr2.ProgramName} Current Available Balance: {pr2.AvailableText}";
            }
            else
            {
                previewTxt.Text = "Select an active program.";
            }
        }
        donCb.SelectionChanged += (_, _) =>
        {
            if (donCb.SelectedItem is AllocationService.GeneralDonationOption don)
                amt.Text = don.Unallocated.ToString("0.00", CultureInfo.InvariantCulture);
            RefreshPreview();
        };
        progCb.SelectionChanged += (_, _) => RefreshPreview();
        amt.TextChanged += (_, _) => RefreshPreview();
        RefreshPreview();

        AddSaveCancel("Allocate", () =>
        {
            if (donCb.SelectedItem is not AllocationService.GeneralDonationOption don)
                throw new BusinessException("No general donation with unallocated balance is available.");
            if (progCb.SelectedItem is not ProgramService.ProgramRow p)
                throw new BusinessException("No active program is available.");
            if (!decimal.TryParse(amt.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var val))
                throw new BusinessException("Please enter a valid numeric amount.");
            AllocationService.AllocateGeneral(don.DonationID, p.ProgramID, val);
        });
    }
}

public sealed class SmartSuggestAllocationDialog : ModalDialog
{
    public SmartSuggestAllocationDialog() : base("Smart Allocation Suggestion",
        "Recommended split of unallocated General funds prioritized by pending demand and low balances.", 560)
    {
        var splits = SmartService.SuggestGeneralAllocations();
        if (splits.Count == 0)
        {
            Body.Children.Add(new TextBlock { Text = "No unallocated General funds or active programs available.", FontSize = 13, Foreground = Ui.Br("BrushMutedText") });
            Footer.Children.Add(Ui.Btn("Close", (_, _) => DialogResult = false, "PrimaryButton"));
            return;
        }

        foreach (var s in splits)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var left = new StackPanel();
            left.Children.Add(new TextBlock { Text = $"{s.ReferenceNo} → {s.ProgramName}", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Ui.Br("BrushDeepest") });
            left.Children.Add(new TextBlock { Text = $"Priority reason: {s.Reason}", FontSize = 11.5, Foreground = Ui.Br("BrushMutedText") });
            var right = new TextBlock { Text = Fmt.Peso(s.Amount), FontSize = 13.5, FontWeight = FontWeights.Bold, Foreground = Ui.Br("BrushForest"), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(right, 1);
            row.Children.Add(left);
            row.Children.Add(right);
            Body.Children.Add(new Border { Background = Ui.Br("BrushMint"), BorderBrush = Ui.Br("BrushBorder"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 0, 0, 6), Child = row });
        }

        AddSaveCancel($"Apply All ({Fmt.Peso(splits.Sum(x => x.Amount))})", () =>
        {
            foreach (var s in splits)
                AllocationService.AllocateGeneral(s.DonationID, s.ProgramID, s.Amount);
        });
    }
}

public sealed class DisburseDialog : ModalDialog
{
    public DisburseDialog(ExpenseService.RequestRow req)
        : base($"Release Disbursement — {req.RequestNo}", $"{req.ProgramName} • Approved: {req.AmountText} • Remaining: {req.RemainingToDisburseText}", 500)
    {
        AddTextField("Expense Request", $"{req.RequestNo} — {req.CategoryName}", readOnly: true);
        if (req.DisbursedAmount > 0)
            AddTextField("Already Released / Remaining", $"{Fmt.Peso(req.DisbursedAmount)} released • {req.RemainingToDisburseText} remaining", readOnly: true);

        var amtBox = AddTextField("Amount to Release (PHP) * — partial or full tranche", req.RemainingToDisburse.ToString("0.00"), numericOnly: true);
        var methodCb = AddComboField("Payment Method *");
        methodCb.ItemsSource = new[] { "Cash", "Bank Transfer", "Check", "E-Wallet" };
        methodCb.SelectedIndex = 0;

        var refBox = AddTextField("Payment Reference / Check No.", "");
        var payeeBox = AddTextField("Payee / Recipient Name", req.RequestedByName);
        var voucher = AddTextField("Voucher / Receipt No. *", ExpenseService.NextVoucherNo());
        var remarks = AddTextField("Remarks", $"Disbursed for {req.RequestNo} — {req.ProgramName}", multiline: true);

        AddSaveCancel("Release Disbursement", () =>
        {
            if (!decimal.TryParse(amtBox.Text.Replace(",", ""), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var amt))
                throw new BusinessException("Enter a valid Peso amount to disburse.");
            var method = methodCb.SelectedItem?.ToString() ?? "Cash";
            ExpenseService.Disburse(req.RequestID, voucher.Text, remarks.Text, req.UpdatedAt, amt, method, refBox.Text, payeeBox.Text);
        });
    }
}

public sealed class ExpenseRequestDialog : ModalDialog
{
    public ExpenseRequestDialog(ExpenseService.RequestRow? existing = null, int? preselectProgramId = null,
        int? preselectCategoryId = null, decimal? prefillAmount = null, string? prefillPurpose = null)
        : base(existing == null ? "Submit Expense Request"
            : existing.IsDraft ? $"Draft Request — {existing.RequestNo}"
            : existing.IsReturned ? $"Revise & Resubmit — {existing.RequestNo}"
            : $"Edit Request — {existing.RequestNo}",
            "Request funds for an assigned active program.", 560)
    {
        var org = AdminService.MyOrg();
        var balances = ProgramService.BalancesForCurrentUser();

        if (existing?.IsReturned == true && !string.IsNullOrWhiteSpace(existing.RevisionNotes))
            Body.Children.Add(Analytics.InsightBanner("Returned for Revision", existing.RevisionNotes, warn: true));

        var localDraft = existing == null && preselectProgramId == null && preselectCategoryId == null && prefillAmount == null && string.IsNullOrEmpty(prefillPurpose)
            ? RequestDraftStore.Load(Session.UserID)
            : null;
        bool hasLocalDraft = localDraft != null && (!string.IsNullOrWhiteSpace(localDraft.Purpose) || !string.IsNullOrWhiteSpace(localDraft.AmountText) || !string.IsNullOrWhiteSpace(localDraft.AttachmentPath));
        if (hasLocalDraft)
            Body.Children.Add(Analytics.InsightBanner("Unsaved Draft Restored", "Your previous unsubmitted entries were restored automatically.", warn: false));

        var progCb = AddComboField("Assigned Program *");
        progCb.ItemsSource = balances;
        progCb.DisplayMemberPath = "Program.ProgramName";
        int? pid = existing?.ProgramID ?? preselectProgramId ?? (hasLocalDraft && localDraft!.ProgramID > 0 ? localDraft.ProgramID : null);
        if (pid != null) progCb.SelectedItem = balances.FirstOrDefault(b => b.Program.ProgramID == pid) ?? (balances.Count > 0 ? balances[0] : null);
        else if (balances.Count > 0) progCb.SelectedIndex = 0;

        var balText = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Ui.Br("BrushForest"), TextWrapping = TextWrapping.Wrap };
        Body.Children.Add(new Border
        {
            Background = Ui.Br("BrushMint"),
            BorderBrush = Ui.Br("BrushSage"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(11, 7, 11, 7),
            Margin = new Thickness(0, 0, 0, 10),
            Child = balText
        });

        var catCb = AddComboField("Category *");
        var cats = AdminService.Categories(activeOnly: true);
        catCb.ItemsSource = cats;
        catCb.DisplayMemberPath = "CategoryName";
        int? cid = existing?.CategoryID ?? preselectCategoryId ?? (hasLocalDraft && localDraft!.CategoryID > 0 ? localDraft.CategoryID : null);
        if (cid != null) catCb.SelectedItem = cats.FirstOrDefault(c => c.CategoryID == cid) ?? (cats.Count > 0 ? cats[0] : null);
        else if (cats.Count > 0) catCb.SelectedIndex = 0;

        var initialAmt = existing != null ? existing.Amount.ToString("0.00")
            : prefillAmount is decimal pa ? pa.ToString("0.00")
            : hasLocalDraft ? localDraft!.AmountText
            : "";
        var amtTxt = AddTextField("Amount Requested (PHP) *", initialAmt, numericOnly: true);

        var fillMaxBtn = Ui.Btn("Fill Available Balance", (_, _) =>
        {
            if (progCb.SelectedItem is ProgramBalance pb)
                amtTxt.Text = pb.Available.ToString("0.00", CultureInfo.InvariantCulture);
        }, "SmallActionButton", new Thickness(0, -4, 0, 8));
        fillMaxBtn.HorizontalAlignment = HorizontalAlignment.Left;
        Body.Children.Add(fillMaxBtn);

        string? attachedName = existing?.AttachmentName ?? (hasLocalDraft ? localDraft!.AttachmentName : null);
        string? attachedPath = existing?.AttachmentPath ?? (hasLocalDraft ? localDraft!.AttachmentPath : null);
        Body.Children.Add(new TextBlock { Text = "Supporting Document (Optional — PDF, PNG, JPG up to 5 MB)", Style = (Style)Application.Current.FindResource("FieldLabel") });
        var attachLbl = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Br("BrushDeepest"), TextTrimming = TextTrimming.CharacterEllipsis };
        Button btnViewAtt = null!;
        Button btnClearAtt = null!;
        TextBox purpose = null!;
        btnViewAtt = Ui.Btn("View", (_, _) => { try { AttachmentStore.OpenAttachment(attachedPath); } catch (Exception ex) { ShowError(Ui.FriendlyError(ex)); } }, "SmallActionButton", new Thickness(6, 0, 0, 0));
        btnClearAtt = Ui.Btn("Clear", (_, _) => { attachedName = null; attachedPath = null; RefreshAttachmentUi(); PersistLocalDraft(); }, "SmallActionButton", new Thickness(6, 0, 0, 0));
        var btnPickAtt = Ui.Btn("Attach File", (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Select Supporting Document",
                Filter = "Supported Documents (*.pdf;*.png;*.jpg;*.jpeg)|*.pdf;*.png;*.jpg;*.jpeg"
            };
            if (dlg.ShowDialog() != true) return;
            try
            {
                ClearError();
                var saved = AttachmentStore.SaveAttachment(dlg.FileName);
                attachedName = saved.DisplayName;
                attachedPath = saved.StoredPath;
                RefreshAttachmentUi();
                PersistLocalDraft();
            }
            catch (Exception ex) { ShowError(Ui.FriendlyError(ex)); }
        }, "SecondaryButton", new Thickness(8, 0, 0, 0));

        var attachRow = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(btnPickAtt, Dock.Right);
        DockPanel.SetDock(btnClearAtt, Dock.Right);
        DockPanel.SetDock(btnViewAtt, Dock.Right);
        attachRow.Children.Add(btnPickAtt);
        attachRow.Children.Add(btnClearAtt);
        attachRow.Children.Add(btnViewAtt);
        attachRow.Children.Add(new Border
        {
            Background = Ui.Br("BrushMint"),
            BorderBrush = Ui.Br("BrushSage"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 6, 10, 6),
            Child = attachLbl
        });
        Body.Children.Add(attachRow);

        var alertHost = new StackPanel();
        Body.Children.Add(alertHost);

        var checklistText = new TextBlock { FontSize = 12, Foreground = Ui.Br("BrushDeepest"), TextWrapping = TextWrapping.Wrap, LineHeight = 18 };
        Body.Children.Add(new Border
        {
            Background = Ui.Br("BrushPageBg"),
            BorderBrush = Ui.Br("BrushBorder"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 2, 0, 10),
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = "Pre-Submission Readiness", FontSize = 12, FontWeight = FontWeights.Bold, Foreground = Ui.Br("BrushForest"), Margin = new Thickness(0, 0, 0, 3) },
                    checklistText
                }
            }
        });

        var purposePanel = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        var initialPurpose = existing?.Purpose ?? prefillPurpose ?? (hasLocalDraft ? localDraft!.Purpose : "");
        purpose = AddTextField("Purpose *", initialPurpose, multiline: true);
        int pIdx = Body.Children.IndexOf(purpose);
        if (pIdx > 0) Body.Children.Insert(pIdx, purposePanel);

        void RefreshAttachmentUi()
        {
            bool has = !string.IsNullOrWhiteSpace(attachedName) && !string.IsNullOrWhiteSpace(attachedPath);
            attachLbl.Text = has ? attachedName : "No file attached";
            attachLbl.Foreground = Ui.Br(has ? "BrushForest" : "BrushMutedText");
            btnViewAtt.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
            btnClearAtt.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        }

        void PersistLocalDraft()
        {
            if (existing != null || purpose == null) return;
            RequestDraftStore.Save(Session.UserID, new RequestDraftStore.LocalDraft(
                (progCb.SelectedItem as ProgramBalance)?.Program.ProgramID ?? 0,
                (catCb.SelectedItem as ExpenseCategory)?.CategoryID ?? 0,
                amtTxt.Text.Trim(),
                purpose.Text,
                attachedName,
                attachedPath,
                DateTime.Now));
        }

        void RefreshPurposeTemplates()
        {
            purposePanel.Children.Clear();
            var catName = (catCb.SelectedItem as ExpenseCategory)?.CategoryName ?? "";
            var progName = (progCb.SelectedItem as ProgramBalance)?.Program.ProgramName ?? "program";
            string[] templates = catName switch
            {
                "Food" => [$"Food packs & ingredients for {progName}", $"Community meal distribution ({progName})"],
                "Transportation" => [$"Van / truck fuel & transport for {progName}", $"Delivery & logistics haulage ({progName})"],
                "Supplies" => [$"Field supplies & materials for {progName}", $"Batch equipment & consumables ({progName})"],
                "Honorarium" => [$"Facilitator & volunteer honorarium ({progName})", $"Session instructor allowance ({progName})"],
                "Medical Supplies" => [$"Medicines & health kits for {progName}", $"Clinical screening supplies ({progName})"],
                "Venue and Logistics" => [$"Venue coordination & setup for {progName}", $"Sound, tents & outreach logistics ({progName})"],
                _ => [$"{catName} disbursement for {progName}", $"Direct program operational cost ({progName})"]
            };
            foreach (var tmpl in templates)
            {
                var chip = Ui.Btn($"+ {tmpl}", (_, _) => purpose.Text = tmpl, "SmallActionButton", new Thickness(0, 0, 6, 4));
                chip.FontSize = 11;
                chip.Padding = new Thickness(8, 3, 8, 3);
                purposePanel.Children.Add(chip);
            }
        }

        void UpdateLiveIndicators()
        {
            alertHost.Children.Clear();
            decimal.TryParse(amtTxt.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var a);

            bool hasProg = progCb.SelectedItem is ProgramBalance;
            bool hasCat = catCb.SelectedItem is ExpenseCategory;
            bool validBal = false;

            if (progCb.SelectedItem is ProgramBalance pb)
            {
                balText.Text = a > 0
                    ? $"Available: {Fmt.Peso(pb.Available)}  →  After Request: {Fmt.Peso(pb.Available - a)}"
                    : $"Available Balance: {Fmt.Peso(pb.Available)}";
                validBal = a > 0 && a <= pb.Available;

                if (a > pb.Available)
                    alertHost.Children.Add(Analytics.InsightBanner("Insufficient Funds", $"Requested amount exceeds Available Balance ({Fmt.Peso(pb.Available)}).", warn: true));
            }
            else
            {
                balText.Text = "No assigned active program selected.";
            }

            bool needsTwo = org.ApprovalThreshold > 0 && a > org.ApprovalThreshold;
            if (needsTwo)
                alertHost.Children.Add(Analytics.InsightBanner("Dual Approval Required", $"This request needs 2 approvals (exceeds {Fmt.Peso(org.ApprovalThreshold)} threshold).", warn: true));

            if (existing != null && ((existing.RequiredApprovals == 1 && needsTwo) || (existing.RequiredApprovals == 2 && !needsTwo)))
                alertHost.Children.Add(Analytics.InsightBanner("Approval Path Changed", $"Editing this amount changes required approvals from {existing.RequiredApprovals} to {(needsTwo ? 2 : 1)}.", warn: false));

            if (progCb.SelectedItem is ProgramBalance pb2 && catCb.SelectedItem is ExpenseCategory cat2 && a > 0)
            {
                foreach (var al in SmartService.DetectRequestAnomalies(pb2.Program.ProgramID, cat2.CategoryID, a, existing?.RequestID))
                    alertHost.Children.Add(Analytics.InsightBanner(al.Title, al.Message, al.Severity == "Warn"));
            }

            bool purposeOk = purpose.Text.Trim().Length >= 5;
            bool hasAtt = !string.IsNullOrWhiteSpace(attachedName);
            checklistText.Text =
                $"{(hasProg ? "[OK]" : "[--]")} Program assigned   •   " +
                $"{(hasCat ? "[OK]" : "[--]")} Category selected   •   " +
                $"{(validBal ? "[OK]" : "[--]")} Within available balance   •   " +
                $"{(purposeOk ? "[OK]" : "[--]")} Purpose details\n" +
                $"Approval path: {(needsTwo ? "2-Step Dual Approval" : "1-Step Approval")}   •   " +
                $"Supporting doc: {(hasAtt ? attachedName : "None attached (optional)")}";
        }

        progCb.SelectionChanged += (_, _) => { UpdateLiveIndicators(); RefreshPurposeTemplates(); PersistLocalDraft(); };
        catCb.SelectionChanged += (_, _) => { UpdateLiveIndicators(); RefreshPurposeTemplates(); PersistLocalDraft(); };
        amtTxt.TextChanged += (_, _) => { UpdateLiveIndicators(); PersistLocalDraft(); };
        purpose.TextChanged += (_, _) => { UpdateLiveIndicators(); PersistLocalDraft(); };

        RefreshAttachmentUi();
        UpdateLiveIndicators();
        RefreshPurposeTemplates();

        void SaveAction(bool saveAsDraft)
        {
            ClearError();
            try
            {
                if (progCb.SelectedItem is not ProgramBalance pb)
                    throw new BusinessException("No assigned program is selected.");
                if (catCb.SelectedItem is not ExpenseCategory cat)
                    throw new BusinessException("Please select an expense category.");
                if (!decimal.TryParse(amtTxt.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var amount))
                    throw new BusinessException("Please enter a valid numeric amount.");

                if (existing == null)
                {
                    if (saveAsDraft)
                        ExpenseService.SaveDraft(null, pb.Program.ProgramID, cat.CategoryID, amount, purpose.Text, attachedName, attachedPath);
                    else
                        ExpenseService.Submit(pb.Program.ProgramID, cat.CategoryID, amount, purpose.Text, attachedName, attachedPath);
                    RequestDraftStore.Clear(Session.UserID);
                }
                else if (saveAsDraft && (existing.IsDraft || existing.IsReturned))
                {
                    ExpenseService.SaveDraft(existing.RequestID, pb.Program.ProgramID, cat.CategoryID, amount, purpose.Text, attachedName, attachedPath);
                }
                else
                {
                    bool submitNow = !saveAsDraft && (existing.IsDraft || existing.IsReturned);
                    ExpenseService.UpdatePending(existing.RequestID, pb.Program.ProgramID, cat.CategoryID, amount, purpose.Text,
                        attachedName, attachedPath, submitNow: submitNow, expectedUpdatedAt: existing.UpdatedAt);
                }
                DialogResult = true;
            }
            catch (Exception ex)
            {
                ShowError(Ui.FriendlyError(ex));
            }
        }

        Footer.Children.Add(Ui.Btn("Cancel", (_, _) => DialogResult = false, "OutlineButton", new Thickness(0, 0, 8, 0)));
        if (existing == null || existing.IsDraft || existing.IsReturned)
            Footer.Children.Add(Ui.Btn("Save Draft", (_, _) => SaveAction(saveAsDraft: true), "SecondaryButton", new Thickness(0, 0, 8, 0)));
        string primaryText = existing == null || existing.IsDraft ? "Submit Request"
            : existing.IsReturned ? "Resubmit Request"
            : "Save Changes";
        Footer.Children.Add(Ui.Btn(primaryText, (_, _) => SaveAction(saveAsDraft: false), "PrimaryButton"));
    }
}

public sealed class ApproveRejectDialog : ModalDialog
{
    public ApproveRejectDialog(ExpenseService.RequestRow req)
        : base($"Review Request {req.RequestNo}",
            $"Step {req.NextStepNo} of {req.RequiredApprovals} • {req.ProgramName}", 575)
    {
        var summary = new StackPanel();
        summary.Children.Add(Row("Program", $"{req.ProgramCode} — {req.ProgramName}"));
        summary.Children.Add(Row("Category", req.CategoryName));
        summary.Children.Add(Row("Requested By", $"{req.RequestedByName} on {req.DateText}"));
        summary.Children.Add(Row("Requested Amount", req.AmountText));
        summary.Children.Add(Row("Available Balance", req.AvailableText));
        summary.Children.Add(Row("Approval Step", $"Step {req.NextStepNo} of {req.RequiredApprovals}"));
        if (req.NextStepNo == req.RequiredApprovals)
            summary.Children.Add(Row("If Approved (Impact)", $"Available: {req.AvailableText}  →  {Fmt.Peso(req.AvailableBalance - req.Amount)}"));
        summary.Children.Add(Row("Purpose", req.Purpose));
        summary.Children.Add(Row("Supporting Doc", req.HasAttachment ? req.AttachmentName! : "None attached"));
        if (!string.IsNullOrEmpty(req.Step1Approver))
            summary.Children.Add(Row("Step 1 Approved By", $"{req.Step1Display} ({(string.IsNullOrEmpty(req.Step1Remarks) ? "No remarks" : req.Step1Remarks)})"));

        if (req.HasAttachment)
        {
            var attBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            attBar.Children.Add(Ui.Btn($"Open Attachment ({req.AttachmentName})", (_, _) =>
            {
                try { AttachmentStore.OpenAttachment(req.AttachmentPath); }
                catch (Exception ex) { ShowError(Ui.FriendlyError(ex)); }
            }, "SmallActionButton"));
            summary.Children.Add(attBar);
        }

        Body.Children.Add(new Border
        {
            Background = Ui.Br("BrushMint"),
            BorderBrush = Ui.Br("BrushSage"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12),
            Margin = new Thickness(0, 0, 0, 10),
            Child = summary
        });

        bool sufficient = req.Amount <= req.AvailableBalance;
        var assistantTxt = new TextBlock
        {
            FontSize = 12,
            Foreground = Ui.Br("BrushDeepest"),
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 18,
            Text = $"{(sufficient ? "[OK]" : "[SHORTFALL]")} Program available balance check ({req.AvailableText} vs {req.AmountText})\n" +
                   $"[OK] Separation of duties verified (not requester{(req.NextStepNo == 2 ? " or Step 1 approver" : "")})   •   " +
                   $"Attachment: {(req.HasAttachment ? "Provided" : "Not provided")}"
        };
        Body.Children.Add(new Border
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
                    new TextBlock { Text = "Decision Verification Assistant", FontSize = 12, FontWeight = FontWeights.Bold, Foreground = Ui.Br("BrushForest"), Margin = new Thickness(0, 0, 0, 3) },
                    assistantTxt
                }
            }
        });

        if (req.NextStepNo == req.RequiredApprovals && !sufficient)
        {
            Body.Children.Add(Analytics.InsightBanner("Insufficient Balance for Final Approval",
                $"Available Balance ({req.AvailableText}) is now lower than {req.AmountText}. Return for revision, reject, or wait for additional allocation.", warn: true));
        }

        if (req.IsOverdue)
            Body.Children.Add(Analytics.InsightBanner("Overdue Review", $"This request has been open for {req.AgeDays} days.", warn: true));

        foreach (var al in SmartService.DetectRequestAnomalies(req.ProgramID, req.CategoryID, req.Amount, req.RequestID))
            Body.Children.Add(Analytics.InsightBanner(al.Title, al.Message, al.Severity == "Warn"));

        var remarks = AddTextField("Remarks (Required for Reject or Return for Revision)", "", multiline: true);

        Footer.Children.Add(Ui.Btn("Cancel", (_, _) => DialogResult = false, "OutlineButton", new Thickness(0, 0, 8, 0)));
        Footer.Children.Add(Ui.Btn("Reject", (_, _) => Decide(false, false, remarks.Text), "DangerButton", new Thickness(0, 0, 8, 0)));
        Footer.Children.Add(Ui.Btn("Return for Revision", (_, _) => Decide(false, true, remarks.Text), "SecondaryButton", new Thickness(0, 0, 8, 0)));
        var btnApprove = Ui.Btn("Approve", (_, _) => Decide(true, false, remarks.Text), "PrimaryButton");
        if (req.NextStepNo == req.RequiredApprovals && !sufficient) btnApprove.IsEnabled = false;
        Footer.Children.Add(btnApprove);

        void Decide(bool approve, bool returnForRevision, string rem)
        {
            ClearError();
            var verb = approve ? "approve" : returnForRevision ? "return for revision" : "reject";
            if (!Ui.Confirm($"Confirm that you want to {verb} request {req.RequestNo} ({req.AmountText})?")) return;
            try
            {
                ExpenseService.Decide(req.RequestID, approve, rem, returnForRevision: returnForRevision, expectedUpdatedAt: req.UpdatedAt);
                DialogResult = true;
            }
            catch (Exception ex)
            {
                ShowError(Ui.FriendlyError(ex));
            }
        }
    }

    static Grid Row(string k, string v)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.Children.Add(new TextBlock { Text = k, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Ui.Br("BrushForest") });
        var tv = new TextBlock { Text = v, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Ui.Br("BrushDeepest"), TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(tv, 1);
        g.Children.Add(tv);
        return g;
    }
}

public sealed class ReasonPromptDialog : ModalDialog
{
    public string ReasonText { get; private set; } = "";
    public ReasonPromptDialog(string title, string subtitle, string confirmBtnText, Action<string> onConfirm, string? impactSummary = null)
        : base(title, subtitle, 470)
    {
        if (!string.IsNullOrWhiteSpace(impactSummary))
            Body.Children.Add(Analytics.InsightBanner("Balance Impact Preview", impactSummary, warn: true));
        var txt = AddTextField("Reason *", "", multiline: true);
        AddSaveCancel(confirmBtnText, () =>
        {
            var r = txt.Text.Trim();
            if (r.Length < 3) throw new BusinessException("Please enter a valid reason (at least 3 characters).");
            ReasonText = r;
            onConfirm(r);
        });
    }
}

public sealed class RequestDetailsDialog : ModalDialog
{
    public RequestDetailsDialog(ExpenseService.RequestRow req, Action? onChanged = null)
        : base($"Expense Request — {req.RequestNo}", $"{req.ProgramName} • {req.Status}", 560)
    {
        if (req.IsReturned && !string.IsNullOrWhiteSpace(req.RevisionNotes))
            Body.Children.Add(Analytics.InsightBanner("Returned for Revision", req.RevisionNotes, warn: true));

        AddDetail("Request No.", req.RequestNo);
        AddDetail("Program", $"{req.ProgramCode} — {req.ProgramName}");
        AddDetail("Category", req.CategoryName);
        AddDetail("Requested By", $"{req.RequestedByName} on {req.DateText}");
        AddDetail("Amount", req.AmountText);
        AddDetail("Live Available Balance", req.AvailableText);
        AddDetail("Approval Progress", $"{req.ApprovalProgress} ({req.Status})");
        AddDetail("Storage Status", req.StorageText);
        AddDetail("Supporting Doc", req.HasAttachment ? req.AttachmentName! : "None attached");
        AddDetail("Purpose", req.Purpose);

        if (req.HasAttachment)
        {
            var attBtn = Ui.Btn($"Open Attachment ({req.AttachmentName})", (_, _) =>
            {
                try { AttachmentStore.OpenAttachment(req.AttachmentPath); }
                catch (Exception ex) { ShowError(Ui.FriendlyError(ex)); }
            }, "SmallActionButton", new Thickness(0, 0, 0, 8));
            attBtn.HorizontalAlignment = HorizontalAlignment.Left;
            Body.Children.Add(attBtn);
        }

        var timeline = new StackPanel();
        int step = 1;
        timeline.Children.Add(new TextBlock
        {
            Text = $"{step++}. {(req.IsDraft ? "Saved as Draft" : "Submitted")} ({req.DateText}) by {req.RequestedByName} — {req.AmountText}",
            FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Ui.Br("BrushDeepest"), Margin = new Thickness(0, 0, 0, 3)
        });
        if (!string.IsNullOrEmpty(req.Step1Approver))
            timeline.Children.Add(new TextBlock
            {
                Text = $"{step++}. Step 1 ({(req.Step1Date is DateTime d1 ? Fmt.DateTime(d1) : "")}) — {req.Step1Display}: {(string.IsNullOrEmpty(req.Step1Remarks) ? "No remarks" : req.Step1Remarks)}",
                FontSize = 12, Foreground = Ui.Br("BrushDeepest"), Margin = new Thickness(0, 0, 0, 3), TextWrapping = TextWrapping.Wrap
            });
        if (!string.IsNullOrEmpty(req.Step2Approver))
            timeline.Children.Add(new TextBlock
            {
                Text = $"{step++}. Step 2 ({(req.Step2Date is DateTime d2 ? Fmt.DateTime(d2) : "")}) — {req.Step2Approver}: {(string.IsNullOrEmpty(req.Step2Remarks) ? "No remarks" : req.Step2Remarks)}",
                FontSize = 12, Foreground = Ui.Br("BrushDeepest"), Margin = new Thickness(0, 0, 0, 3), TextWrapping = TextWrapping.Wrap
            });
        if (!string.IsNullOrEmpty(req.VoucherNo))
            timeline.Children.Add(new TextBlock
            {
                Text = $"{step++}. Disbursed ({(req.DisbursementDate is DateTime dd ? Fmt.Date(dd) : "")}) — Voucher {req.VoucherNo}",
                FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Ui.Br("BrushForest")
            });
        Body.Children.Add(new Border
        {
            Background = Ui.Br("BrushMint"),
            BorderBrush = Ui.Br("BrushSage"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 4, 0, 6),
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = "Request Lifecycle Timeline", FontSize = 11.5, FontWeight = FontWeights.Bold, Foreground = Ui.Br("BrushForest"), Margin = new Thickness(0, 0, 0, 4) },
                    timeline
                }
            }
        });

        if (req.CanCurrentApproverAct)
        {
            Footer.Children.Add(Ui.Btn("Review & Decide", (_, _) =>
            {
                if (new ApproveRejectDialog(req).ShowDialog() == true)
                {
                    onChanged?.Invoke();
                    DialogResult = true;
                }
            }, "SecondaryButton", new Thickness(0, 0, 8, 0)));
        }
        else if (req.CanEditOrCancel || req.CanSubmitDraft)
        {
            Footer.Children.Add(Ui.Btn(req.CanSubmitDraft ? "Edit / Submit Draft" : "Edit Pending", (_, _) =>
            {
                if (new ExpenseRequestDialog(req).ShowDialog() == true)
                {
                    onChanged?.Invoke();
                    DialogResult = true;
                }
            }, "SecondaryButton", new Thickness(0, 0, 8, 0)));
        }

        Footer.Children.Add(Ui.Btn("Close", (_, _) => DialogResult = false, "PrimaryButton"));
    }

    void AddDetail(string k, string v)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 7) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.Children.Add(new TextBlock { Text = k, FontWeight = FontWeights.SemiBold, Foreground = Ui.Br("BrushMutedText"), FontSize = 12.5 });
        var tv = new TextBlock { Text = v, Foreground = Ui.Br("BrushDeepest"), FontWeight = FontWeights.SemiBold, FontSize = 13, TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(tv, 1);
        g.Children.Add(tv);
        Body.Children.Add(g);
    }
}

public sealed class ProgramDetailsDialog : ModalDialog
{
    public ProgramDetailsDialog(ProgramService.ProgramRow p, bool canManage, Action? onChanged = null)
        : base($"{p.ProgramCode} — {p.ProgramName}", $"Status: {p.Status} • {p.HealthText} • Runway: {p.RunwayText}", 520)
    {
        AddDetail("Program Code", p.ProgramCode);
        AddDetail("Program Name", p.ProgramName);
        AddDetail("Description", string.IsNullOrEmpty(p.Description) ? "-" : p.Description);
        AddDetail("Timeline", $"{p.StartDateText} to {p.EndDateText}");
        AddDetail("Total Allocated", p.AllocatedText);
        AddDetail("Total Disbursed", p.DisbursedText);
        AddDetail("Fund Balance", p.FundBalanceText);
        AddDetail("Committed (Approved)", p.CommittedText);
        AddDetail("Available Balance", p.AvailableText);
        AddDetail("Funding Runway", p.RunwayText);
        AddDetail("Storage Status", p.StorageText);

        if (p.IsLowBalance)
        {
            Body.Children.Add(Analytics.InsightBanner("Low Balance Warning",
                $"Available balance is below 15% of total allocated funds ({p.HealthText}).", warn: true));
        }

        if (Session.RoleID is Roles.FinanceOfficer or Roles.ApprovingOfficer or Roles.Administrator)
        {
            var snap = ProgramService.GetPreClosureSnapshot(p.ProgramID);
            var statusMsg = snap.Blockers.Count == 0
                ? $"Ready for closure (Fund Balance ₱0.00, 0 open requests, 0 unverified liquidations). Liquidation Returns credited: {Fmt.Peso(snap.LiquidationReturned)}."
                : "Closure Blockers:\n• " + string.Join("\n• ", snap.Blockers);
            Body.Children.Add(Analytics.InsightBanner("Pre-Closure Readiness Snapshot", statusMsg, warn: snap.Blockers.Count > 0));

            var allocs = AllocationService.HistoryByProgram(p.ProgramID).Take(4).ToList();
            if (allocs.Count > 0)
            {
                Body.Children.Add(new TextBlock { Text = "Recent Allocations", Style = (Style)Application.Current.FindResource("FieldLabel"), Margin = new Thickness(0, 6, 0, 4) });
                var sp = new StackPanel();
                foreach (var a in allocs)
                    sp.Children.Add(new TextBlock { Text = $"{a.DateText} • {a.ReferenceNo} ({a.AllocationType}): {a.AmountText} [{a.Status}]", FontSize = 12, Foreground = Ui.Br("BrushDeepest"), Margin = new Thickness(0, 0, 0, 2) });
                Body.Children.Add(new Border { Background = Ui.Br("BrushMint"), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 0, 0, 8), Child = sp });
            }

            var hist = ProgramService.GetLifecycleHistory(p.ProgramID).Take(6).ToList();
            if (hist.Count > 0)
            {
                Body.Children.Add(new TextBlock { Text = "Program Lifecycle History", Style = (Style)Application.Current.FindResource("FieldLabel"), Margin = new Thickness(0, 4, 0, 4) });
                var hsp = new StackPanel();
                foreach (var h in hist)
                    hsp.Children.Add(new TextBlock { Text = $"{h.DateText} • {h.Action}: {h.Details}", FontSize = 11.5, Foreground = Ui.Br("BrushDeepest"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 2) });
                Body.Children.Add(new Border { Background = Brushes.White, BorderBrush = Ui.Br("BrushBorder"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 0, 0, 8), Child = hsp });
            }
        }

        if (canManage)
        {
            Footer.Children.Add(Ui.Btn("Edit Program", (_, _) =>
            {
                if (new ProgramDialog(ProgramService.GetById(p.ProgramID)).ShowDialog() == true)
                {
                    onChanged?.Invoke();
                    DialogResult = true;
                }
            }, "SecondaryButton", new Thickness(0, 0, 8, 0)));
        }
        Footer.Children.Add(Ui.Btn("Close", (_, _) => DialogResult = false, "PrimaryButton"));
    }

    void AddDetail(string k, string v)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.Children.Add(new TextBlock { Text = k, FontWeight = FontWeights.SemiBold, Foreground = Ui.Br("BrushMutedText"), FontSize = 12.5 });
        var tv = new TextBlock { Text = v, Foreground = Ui.Br("BrushDeepest"), FontWeight = FontWeights.SemiBold, FontSize = 13, TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(tv, 1);
        g.Children.Add(tv);
        Body.Children.Add(g);
    }
}

public sealed class VerifyDocumentDialog : ModalDialog
{
    public VerifyDocumentDialog() : base("Verify Document Seal", "Enter the NDFMS-XXXXXXXX seal printed on a Donation Receipt or Disbursement Voucher PDF.", 480)
    {
        var codeBox = AddTextField("Authenticity Seal Code * (e.g. NDFMS-A1B2C3D4)");
        var resultHost = new ContentControl { Margin = new Thickness(0, 4, 0, 10) };
        Body.Children.Add(resultHost);

        Footer.Children.Add(Ui.Btn("Close", (_, _) => DialogResult = false, "OutlineButton", new Thickness(0, 0, 8, 0)));
        Footer.Children.Add(Ui.Btn("Verify Seal", (_, _) =>
        {
            ClearError();
            try
            {
                var res = SmartService.VerifyDocumentCode(codeBox.Text);
                resultHost.Content = Analytics.InsightBanner(
                    res.Found ? $"Verified Authentic: {res.DocType} ({res.RefNo})" : "Verification Failed",
                    res.Found ? $"{res.OrgName} • {res.AmountText} • {res.Status} ({res.DateText})\n{res.Details}" : res.Details,
                    warn: !res.Found || res.Status == "Voided");
            }
            catch (BusinessException ex) { ShowError(ex.Message); }
        }, "PrimaryButton"));
    }
}

public sealed class SyncConflictDialog : ModalDialog
{
    public SyncConflictDialog() : base("Sync Conflict Comparison", "Side-by-side resolution details from the latest synchronization.", 580)
    {
        var list = SyncService.LastConflicts();
        if (list.Count == 0)
        {
            Body.Children.Add(new TextBlock { Text = "No sync conflicts were recorded in the latest synchronization.", FontSize = 13, Foreground = Ui.Br("BrushMutedText") });
        }
        else
        {
            foreach (var c in list)
            {
                Body.Children.Add(Analytics.InsightBanner($"{c.TableName} ({c.RecordKey}) — {c.Resolution}",
                    $"Local: {c.LocalSummary}   |   Cloud: {c.CloudSummary}", warn: true));
            }
        }
        Footer.Children.Add(Ui.Btn("Close", (_, _) => DialogResult = true, "PrimaryButton"));
    }
}

// =====================================================================================
//  POPUP ALERTS CENTER, ONLINE/OFFLINE CLOUD STATUS, & ACCESSIBILITY STUDIO
// =====================================================================================
public sealed class NotificationsDialog : ModalDialog
{
    public string? SelectedTargetMenu { get; private set; }
    public string? SelectedFilterHint { get; private set; }

    public NotificationsDialog() : base("Alerts & Action Center",
        $"Priority notifications and direct shortcuts for {Session.RoleName}.", 590)
    {
        var items = SmartService.GetNotifications();
        if (items.Count == 0)
        {
            Body.Children.Add(Analytics.InsightBanner("All Caught Up",
                "There are no urgent alerts or pending items requiring your action right now."));
        }
        else
        {
            foreach (var item in items)
            {
                Brush accent = item.Severity switch
                {
                    "Urgent" => Ui.Br("BrushCoral"),
                    "Warn" => Ui.Br("BrushGold"),
                    "Success" => Ui.Br("BrushEmerald"),
                    _ => Ui.Br("BrushTeal")
                };

                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var barIndicator = new Border
                {
                    Width = 4,
                    CornerRadius = new CornerRadius(2),
                    Background = accent,
                    Margin = new Thickness(0, 2, 12, 2)
                };
                g.Children.Add(barIndicator);

                var txt = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                var tagRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 3) };
                tagRow.Children.Add(new Border
                {
                    Background = accent,
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(6, 1, 6, 1),
                    Margin = new Thickness(0, 0, 8, 0),
                    Child = new TextBlock { Text = item.Severity.ToUpperInvariant(), Foreground = Brushes.White, FontSize = 9.5, FontWeight = FontWeights.Bold }
                });
                tagRow.Children.Add(new TextBlock { Text = item.Title, FontSize = 13.5, FontWeight = FontWeights.Bold, Foreground = Ui.Br("BrushDeepest"), VerticalAlignment = VerticalAlignment.Center });
                txt.Children.Add(tagRow);
                txt.Children.Add(new TextBlock { Text = item.Detail, FontSize = 12.5, Foreground = Ui.Br("BrushDeepest"), TextWrapping = TextWrapping.Wrap });
                System.Windows.Controls.Grid.SetColumn(txt, 1);
                g.Children.Add(txt);

                var btnGo = Ui.Btn($"{item.ActionLabel} →", (_, _) =>
                {
                    SelectedTargetMenu = item.TargetMenu;
                    SelectedFilterHint = item.FilterHint;
                    DialogResult = true;
                }, item.Severity == "Urgent" ? "PrimaryButton" : "SecondaryButton");
                btnGo.VerticalAlignment = VerticalAlignment.Center;
                System.Windows.Controls.Grid.SetColumn(btnGo, 3);
                g.Children.Add(btnGo);

                var notifCard = new Border
                {
                    Background = Ui.Br("KpiGreenGradient"),
                    BorderBrush = Ui.Br("BrushKpiGreenBorder"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(12, 11, 14, 11),
                    Margin = new Thickness(0, 0, 0, 10),
                    Child = g
                };
                notifCard.MouseEnter += (_, _) => notifCard.BorderBrush = accent;
                notifCard.MouseLeave += (_, _) => notifCard.BorderBrush = Ui.Br("BrushKpiGreenBorder");
                Body.Children.Add(notifCard);
            }
        }

        Footer.Children.Add(Ui.Btn("Close", (_, _) => DialogResult = false, "OutlineButton"));
    }
}

public sealed class CloudStatusDialog : ModalDialog
{
    public CloudStatusDialog(Action? onSynced = null)
        : base("Online / Offline Storage Status", "Live database storage mode and automatic synchronization monitor.", 530)
    {
        var bannerHost = new ContentControl();
        var detailsHost = new StackPanel { Margin = new Thickness(0, 4, 0, 6) };
        Body.Children.Add(bannerHost);
        Body.Children.Add(detailsHost);

        void Render(ConnectivityService.CloudStatus cs)
        {
            bannerHost.Content = new Border
            {
                Background = cs.IsOnline ? Ui.Br("BrushMint") : Ui.Br("BrushGoldSoft"),
                BorderBrush = cs.IsOnline ? Ui.Br("BrushEmerald") : Ui.Br("BrushGold"),
                BorderThickness = new Thickness(1.2),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(14, 12, 14, 12),
                Margin = new Thickness(0, 0, 0, 12),
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = cs.StatusLabel, FontSize = 15, FontWeight = FontWeights.Bold, Foreground = cs.IsOnline ? Ui.Br("BrushForest") : Ui.Br("BrushWarning") },
                        new TextBlock { Text = cs.DetailText, FontSize = 12.5, Foreground = Ui.Br("BrushDeepest"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) }
                    }
                }
            };

            detailsHost.Children.Clear();
            void AddRow(string k, string v)
            {
                var g = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(165) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.Children.Add(new TextBlock { Text = k, FontWeight = FontWeights.SemiBold, Foreground = Ui.Br("BrushMutedText"), FontSize = 12.5 });
                var tv = new TextBlock { Text = v, FontWeight = FontWeights.SemiBold, Foreground = Ui.Br("BrushDeepest"), FontSize = 13, TextWrapping = TextWrapping.Wrap };
                System.Windows.Controls.Grid.SetColumn(tv, 1);
                g.Children.Add(tv);
                detailsHost.Children.Add(g);
            }

            AddRow("Where Data Saves Now", cs.IsOnline ? "Local PC + Cloud Database (Auto-Sync Active)" : "Local PC Offline Store (Safe Queue)");
            AddRow("Cloud Endpoint", ConnectivityService.SafeHostName());
            AddRow("Pending Changes", cs.PendingCount == 0 ? "0 — All records synced" : $"{cs.PendingCount} record(s) queued");
            AddRow("Last Checked", cs.LastChecked is DateTime lc ? lc.ToString("MMM dd, yyyy h:mm:ss tt") : "Not yet checked");
            AddRow("Last Cloud Sync", cs.LastSynced is DateTime ls ? ls.ToString("MMM dd, yyyy h:mm:ss tt") : "Pending");
            if (!cs.IsOnline && !string.IsNullOrWhiteSpace(cs.LastError))
                AddRow("Last Network Note", cs.LastError);
        }

        Render(ConnectivityService.Current);

        var btnTest = Ui.Btn("Test Connection", async (_, _) =>
        {
            ClearError();
            try
            {
                var cs = await ConnectivityService.ProbeAsync(autoSyncPending: false);
                Render(cs);
                Ui.Toast(cs.IsOnline ? "Cloud connection verified." : "Still offline — local data remains safe.", !cs.IsOnline);
            }
            catch (Exception ex) { ShowError(Ui.FriendlyError(ex)); }
        }, "OutlineButton", new Thickness(0, 0, 8, 0));

        var btnSyncNow = Ui.Btn("Sync Pending Now", async (_, _) =>
        {
            ClearError();
            try
            {
                SyncService.SyncOutcome? res = null;
                await Ui.RunBusyAsync("Synchronizing...", () => Task.Run(() => res = SyncService.SyncNow(allowSystemAuto: true)));
                Render(ConnectivityService.Current);
                onSynced?.Invoke();
                if (res != null)
                    Ui.Toast(res.Success ? $"Synced: {res.Pushed} pushed, {res.Pulled} pulled." : res.Message, !res.Success);
            }
            catch (Exception ex) { ShowError(Ui.FriendlyError(ex)); }
        }, "PrimaryButton", new Thickness(0, 0, 8, 0));

        Footer.Children.Add(Ui.Btn("Close", (_, _) => DialogResult = true, "OutlineButton", new Thickness(0, 0, 8, 0)));
        Footer.Children.Add(btnTest);
        Footer.Children.Add(btnSyncNow);
    }
}

public sealed class AccessibilityDialog : ModalDialog
{
    public AccessibilityDialog(Action? onApplied = null)
        : base("Accessibility & Display Settings", "Customize text size, contrast, palette, motion, and keyboard focus.", 530)
    {
        Body.Children.Add(new TextBlock { Text = "Text & Row Scale", Style = (Style)Application.Current.FindResource("FieldLabel") });
        var scaleRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        string[] labels = ["Compact (90%)", "Standard (100%)", "Large (115%)", "Extra Large (130%)"];
        var radios = new RadioButton[labels.Length];
        int currentScale = AppPrefs.TextScaleIndex;
        for (int i = 0; i < labels.Length; i++)
        {
            radios[i] = new RadioButton
            {
                Content = labels[i],
                IsChecked = i == currentScale,
                FontSize = 13,
                Margin = new Thickness(0, 0, 14, 6)
            };
            scaleRow.Children.Add(radios[i]);
        }
        Body.Children.Add(scaleRow);

        CheckBox AddOpt(string title, string desc, bool initial)
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 13, Foreground = Ui.Br("BrushDeepest") });
            sp.Children.Add(new TextBlock { Text = desc, FontSize = 11.5, Foreground = Ui.Br("BrushMutedText"), TextWrapping = TextWrapping.Wrap });
            var cb = new CheckBox { IsChecked = initial, Content = sp, Margin = new Thickness(0, 0, 0, 10) };
            Body.Children.Add(cb);
            return cb;
        }

        var chkContrast = AddOpt("High Contrast Text & Borders", "Darkens text and borders for sharper visual separation.", AppPrefs.HighContrast);
        var chkColorblind = AddOpt("Colorblind-Safe Chart Palette", "Switches dashboard chart series to an Okabe-Ito colorblind-safe palette.", AppPrefs.ColorblindSafe);
        var chkFont = AddOpt("Readable Sans Font (Verdana)", "Uses wider letter spacing and tall x-height characters across screens.", AppPrefs.ReadableFont);
        var chkFocus = AddOpt("Bold Keyboard Focus Rings", "Draws thicker high-visibility teal outlines when navigating via Tab.", AppPrefs.BoldFocusRings);
        var chkMotion = AddOpt("Reduced Motion", "Disables slide, fade, and chart bar animations across all views.", AppPrefs.ReducedMotion);

        Body.Children.Add(Analytics.InsightBanner("Keyboard Shortcuts",
            "Ctrl+F Focus Search  •  F5 Refresh  •  Esc Close Modal or Drawer  •  Tab / Enter Navigate Controls"));

        Footer.Children.Add(Ui.Btn("Reset Defaults", (_, _) =>
        {
            radios[1].IsChecked = true;
            chkContrast.IsChecked = false;
            chkColorblind.IsChecked = false;
            chkFont.IsChecked = false;
            chkFocus.IsChecked = false;
            chkMotion.IsChecked = false;
        }, "OutlineButton", new Thickness(0, 0, 8, 0)));

        Footer.Children.Add(Ui.Btn("Cancel", (_, _) => DialogResult = false, "OutlineButton", new Thickness(0, 0, 8, 0)));
        Footer.Children.Add(Ui.Btn("Apply Settings", (_, _) =>
        {
            int idx = Array.FindIndex(radios, r => r.IsChecked == true);
            AppPrefs.SaveAccessibility(idx < 0 ? 1 : idx, chkContrast.IsChecked == true, chkMotion.IsChecked == true,
                chkColorblind.IsChecked == true, chkFont.IsChecked == true, chkFocus.IsChecked == true);
            Ui.ApplyAccessibility();
            onApplied?.Invoke();
            DialogResult = true;
        }, "PrimaryButton"));
    }
}

public sealed class RecoveryResetDialog : ModalDialog
{
    public RecoveryResetDialog(string? prefillUser = null)
        : base("Reset Password with Recovery Token", "Enter the time-limited token issued by your Administrator or Super Admin.", 460)
    {
        var userBox = AddTextField("Username *", prefillUser ?? "");
        var tokenBox = AddTextField("Recovery Token * (e.g. REC-A1B2C3D4E5)");
        var newPw = AddPasswordField("New Password *");
        var confPw = AddPasswordField("Confirm New Password *");

        AddSaveCancel("Reset Password", () =>
        {
            var ctrl = new AuthController();
            var res = ctrl.ResetWithRecoveryToken(userBox.Text, tokenBox.Text, newPw.Password, confPw.Password);
            if (!res.Ok) throw new BusinessException(res.Message);
        });
    }
}

public sealed class OrgSuspensionDialog : ModalDialog
{
    public OrgSuspensionDialog(int orgId, string targetStatus)
        : base($"Set Organization Status: {targetStatus}", "Review impact preview before changing organization operational status.", 520)
    {
        var ctrl = new AdminController();
        var prev = ctrl.GetSuspensionPreview(orgId);
        if (!prev.Ok || prev.Data == null)
        {
            ShowError(prev.Message);
        }
        else
        {
            var p = prev.Data;
            Body.Children.Add(Analytics.InsightBanner($"Impact Preview — {p.OrgName}",
                $"Current Status: {p.CurrentStatus}\n• Active User Accounts Affected: {p.ActiveUsers}\n• Open Expense Requests: {p.OpenRequests}\n• Pending Sync Queue Operations: {p.PendingSyncOps}\n\n{p.PreservationNotice}", warn: true));
        }

        var reason = AddTextField($"Reason for setting status to '{targetStatus}' *", "", multiline: true);
        AddSaveCancel($"Confirm {targetStatus}", () =>
        {
            var res = ctrl.SetOrganizationStatus(orgId, targetStatus, reason.Text);
            if (!res.Ok) throw new BusinessException(res.Message);
        });
    }
}

public sealed class UserActivityDialog : ModalDialog
{
    public UserActivityDialog(int userId)
        : base("Account Activity & Recovery", "Recent logins, lifecycle audit events, and recovery token management.", 720)
    {
        var ctrl = new AdminController();
        var res = ctrl.GetUserActivity(userId);
        if (!res.Ok || res.Data == null)
        {
            ShowError(res.Message);
            Footer.Children.Add(Ui.Btn("Close", (_, _) => DialogResult = false, "PrimaryButton"));
            return;
        }

        var d = res.Data;
        Body.Children.Add(Analytics.InsightBanner($"{d.User.FullName} (@{d.User.UserName})",
            $"Role: {d.User.RoleName} • Org: {d.User.OrgName} • Status: {d.User.Status} • Created: {Fmt.DateTime(d.CreatedAt)} • Activated: {(d.ActivatedAt is DateTime act ? Fmt.DateTime(act) : "Pending / Legacy")} • Last Login: {d.User.LastLoginText}"));

        Body.Children.Add(new TextBlock { Text = "Recent Sign-In Events", Style = (Style)Application.Current.FindResource("FieldLabel") });
        var loginGrid = Ui.Grid();
        loginGrid.MaxHeight = 165;
        loginGrid.AutoGenerateColumns = false;
        loginGrid.IsReadOnly = true;
        loginGrid.ItemsSource = d.Logins;
        loginGrid.Columns.Add(new DataGridTextColumn { Header = "Date", Binding = new Binding("DateText") { Mode = BindingMode.OneWay }, Width = 145 });
        loginGrid.Columns.Add(new DataGridTextColumn { Header = "Outcome", Binding = new Binding("Outcome") { Mode = BindingMode.OneWay }, Width = 90 });
        loginGrid.Columns.Add(new DataGridTextColumn { Header = "Details", Binding = new Binding("Details") { Mode = BindingMode.OneWay }, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        Body.Children.Add(loginGrid);

        Body.Children.Add(new TextBlock { Text = "Account Lifecycle & Audit Events", Style = (Style)Application.Current.FindResource("FieldLabel"), Margin = new Thickness(0, 10, 0, 4) });
        var auditGrid = Ui.Grid();
        auditGrid.MaxHeight = 150;
        auditGrid.AutoGenerateColumns = false;
        auditGrid.IsReadOnly = true;
        auditGrid.ItemsSource = d.RecentChanges;
        auditGrid.Columns.Add(new DataGridTextColumn { Header = "Date", Binding = new Binding("DateText") { Mode = BindingMode.OneWay }, Width = 145 });
        auditGrid.Columns.Add(new DataGridTextColumn { Header = "Actor", Binding = new Binding("User") { Mode = BindingMode.OneWay }, Width = 120 });
        auditGrid.Columns.Add(new DataGridTextColumn { Header = "Action", Binding = new Binding("Action") { Mode = BindingMode.OneWay }, Width = 80 });
        auditGrid.Columns.Add(new DataGridTextColumn { Header = "Details", Binding = new Binding("Details") { Mode = BindingMode.OneWay }, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        Body.Children.Add(auditGrid);

        Footer.Children.Add(Ui.Btn("Issue Recovery Token", (_, _) =>
        {
            var tokRes = new AuthController().GenerateRecoveryToken(userId);
            if (!tokRes.Ok) ShowError(tokRes.Message);
            else Ui.Info($"One-time Password Recovery Token for @{d.User.UserName}:\n\n{tokRes.Data.Token}\n\nValid until {Fmt.DateTime(tokRes.Data.ExpiresAt)}. Provide this securely to the user.", "Recovery Token Issued");
        }, "SecondaryButton", new Thickness(0, 0, 8, 0)));
        Footer.Children.Add(Ui.Btn("Close", (_, _) => DialogResult = true, "PrimaryButton"));
    }
}

public sealed class DonorProfileDialog : ModalDialog
{
    public DonorProfileDialog(int donorId, Action? onChanged = null)
        : base("Donor Contribution Profile", "Lifetime cash contribution history, program breakdown, and duplicate management.", 760)
    {
        var ctrl = new FinanceController();
        var profRes = ctrl.GetDonorProfile(donorId);
        if (!profRes.Ok || profRes.Data == null)
        {
            ShowError(profRes.Message);
            Footer.Children.Add(Ui.Btn("Close", (_, _) => DialogResult = false, "PrimaryButton"));
            return;
        }

        var prof = profRes.Data;
        var s = prof.Summary;
        Body.Children.Add(Analytics.InsightBanner($"{s.DonorName} ({s.DonorType})",
            $"Contact: {s.ContactNo} • Email: {s.Email} • Status: {s.Status}\nLifetime Total: {s.TotalDonatedText} across {s.DonationCount} recorded gift(s) • Restricted: {Fmt.Peso(prof.RestrictedTotal)} • General: {Fmt.Peso(prof.GeneralTotal)} • Voided: {prof.VoidedCount}"));

        Body.Children.Add(new TextBlock { Text = "Gift Timeline", Style = (Style)Application.Current.FindResource("FieldLabel") });
        var giftGrid = Ui.Grid();
        giftGrid.MaxHeight = 200;
        giftGrid.AutoGenerateColumns = false;
        giftGrid.IsReadOnly = true;
        giftGrid.ItemsSource = prof.Gifts;
        giftGrid.Columns.Add(new DataGridTextColumn { Header = "Date", Binding = new Binding("DateText") { Mode = BindingMode.OneWay }, Width = 96 });
        giftGrid.Columns.Add(new DataGridTextColumn { Header = "Ref No.", Binding = new Binding("ReferenceNo") { Mode = BindingMode.OneWay }, Width = 112 });
        giftGrid.Columns.Add(new DataGridTextColumn { Header = "Class", Binding = new Binding("Classification") { Mode = BindingMode.OneWay }, Width = 88 });
        giftGrid.Columns.Add(new DataGridTextColumn { Header = "Program", Binding = new Binding("DesignatedProgramName") { Mode = BindingMode.OneWay }, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        giftGrid.Columns.Add(new DataGridTextColumn { Header = "Amount", Binding = new Binding("AmountText") { Mode = BindingMode.OneWay }, Width = 115 });
        giftGrid.Columns.Add(new DataGridTextColumn { Header = "Status", Binding = new Binding("Status") { Mode = BindingMode.OneWay }, Width = 85 });
        Body.Children.Add(giftGrid);

        if (!s.IsAnonymous && Session.RoleID == Roles.FinanceOfficer)
        {
            var dupRes = ctrl.FindDuplicateDonors(s.DonorName, s.ContactNo, s.Email, s.DonorID);
            if (dupRes.Ok && dupRes.Data != null && dupRes.Data.Count > 0)
            {
                Body.Children.Add(new TextBlock { Text = "Potential Duplicate Profiles Detected", Style = (Style)Application.Current.FindResource("FieldLabel"), Margin = new Thickness(0, 10, 0, 4) });
                var dupCb = new ComboBox { Style = (Style)Application.Current.FindResource("ModernComboBox"), ItemsSource = dupRes.Data, DisplayMemberPath = "DonorName", SelectedIndex = 0, Margin = new Thickness(0, 0, 0, 6) };
                Body.Children.Add(dupCb);
                var mergeBtn = Ui.Btn("Merge Selected Duplicate into This Donor", (_, _) =>
                {
                    if (dupCb.SelectedItem is not DonorService.DonorRow dup) return;
                    var rp = new ReasonPromptDialog("Merge Duplicate Donor",
                        $"All donations from '{dup.DonorName}' will move to '{s.DonorName}' and the duplicate will be set Inactive.",
                        "Merge Donor",
                        reason =>
                        {
                            var mr = ctrl.MergeDonors(s.DonorID, dup.DonorID, reason);
                            if (!mr.Ok) throw new BusinessException(mr.Message);
                            Ui.Toast(mr.Message);
                            onChanged?.Invoke();
                            DialogResult = true;
                        });
                    rp.ShowDialog();
                }, "SecondaryButton");
                Body.Children.Add(mergeBtn);
            }
        }

        if (Rbac.Can(Session.RoleID, Permission.ExportReports))
        {
            Footer.Children.Add(Ui.Btn("Export PDF Statement", (_, _) =>
            {
                var dlg = new SaveFileDialog { Filter = "PDF Document (*.pdf)|*.pdf", FileName = $"Donor_Statement_{s.DonorName.Replace(" ", "_")}.pdf" };
                if (dlg.ShowDialog() == true)
                {
                    PdfExporter.ExportTable(dlg.FileName, Session.OrgName, $"Donor Contribution Statement — {s.DonorName}",
                        $"Generated {Fmt.DateTime(DateTime.Now)} • Lifetime Total: {s.TotalDonatedText}",
                        ["Date", "Ref No.", "Class", "Program", "Amount", "Status"],
                        [0.14, 0.16, 0.13, 0.30, 0.16, 0.11],
                        prof.Gifts.Select(g => new[] { g.DateText, g.ReferenceNo, g.Classification, g.DesignatedProgramName, g.AmountText, g.Status }).ToList(),
                        $"Total Recorded: {s.TotalDonatedText} (Restricted {Fmt.Peso(prof.RestrictedTotal)}, General {Fmt.Peso(prof.GeneralTotal)})");
                    Audit.LogExport("Donor Statement", "PDF", s.DonorName);
                    Ui.Toast("Donor statement PDF exported.");
                }
            }, "SecondaryButton", new Thickness(0, 0, 8, 0)));
        }
        Footer.Children.Add(Ui.Btn("Close", (_, _) => DialogResult = true, "PrimaryButton"));
    }
}

public sealed class CorrectDonationDialog : ModalDialog
{
    public CorrectDonationDialog(DonationService.DonationRow existing)
        : base($"Correct Donation — {existing.ReferenceNo}", "Void the original recorded donation and issue a clean corrected entry.", 520)
    {
        Body.Children.Add(Analytics.InsightBanner("Controlled Audit Correction",
            $"Original: {existing.ReferenceNo} • {existing.DonorName} • {existing.AmountText} ({existing.Classification}). The original entry will be marked Voided while a new sequential reference is created.", warn: true));

        var voidReason = AddTextField("Correction / Void Reason *");
        var amtBox = AddTextField("Corrected Amount (PHP) *", existing.Amount.ToString("0.00"), numericOnly: true);
        Body.Children.Add(new TextBlock { Text = "Corrected Date *", Style = (Style)Application.Current.FindResource("FieldLabel") });
        var datePick = new DatePicker { SelectedDate = existing.DonationDate, Height = 38, Margin = new Thickness(0, 0, 0, 10) };
        Body.Children.Add(datePick);

        var clsCb = AddComboField("Classification *");
        clsCb.ItemsSource = new[] { "Restricted", "General" };
        clsCb.SelectedItem = existing.Classification;

        var progCb = AddComboField("Designated Program (if Restricted)");
        var progs = ProgramService.ListWithBalances().Where(p => p.Status == "Active").ToList();
        progCb.ItemsSource = progs;
        progCb.DisplayMemberPath = "ProgramName";
        if (existing.DesignatedProgramID is int pid)
            progCb.SelectedItem = progs.FirstOrDefault(p => p.ProgramID == pid);
        else if (progs.Count > 0) progCb.SelectedIndex = 0;

        void ToggleProg() => progCb.IsEnabled = clsCb.SelectedItem?.ToString() == "Restricted";
        clsCb.SelectionChanged += (_, _) => ToggleProg();
        ToggleProg();

        var remarks = AddTextField("Corrected Remarks", existing.Remarks);

        AddSaveCancel("Void & Record Corrected Entry", () =>
        {
            if (!decimal.TryParse(amtBox.Text.Replace(",", ""), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var amt))
                throw new BusinessException("Enter a valid corrected Peso amount.");
            var cls = clsCb.SelectedItem?.ToString() ?? "General";
            int? destPid = cls == "Restricted" ? (progCb.SelectedItem as ProgramService.ProgramRow)?.ProgramID : null;
            var res = new FinanceController().CorrectDonation(existing.DonationID, voidReason.Text, existing.DonorID, amt,
                datePick.SelectedDate ?? DateTime.Today, cls, destPid, remarks.Text);
            if (!res.Ok) throw new BusinessException(res.Message);
        });
    }
}

public sealed class LiquidationDialog : ModalDialog
{
    public LiquidationDialog(ExpenseService.RequestRow req, LiquidationService.LiquidationRow? existing = null)
        : base($"Expense Liquidation — {req.RequestNo}", $"{req.ProgramName} • Disbursed Cash: {Fmt.Peso(req.DisbursedAmount)}", 540)
    {
        var ctrl = new LiquidationController();
        decimal disbursed = existing?.DisbursedAmount ?? req.DisbursedAmount;
        AddTextField("Disbursed Request", $"{req.RequestNo} — {req.CategoryName} ({Fmt.Peso(disbursed)} released)", readOnly: true);

        var spentBox = AddTextField("Actual Amount Spent (PHP) *", (existing?.ActualSpent ?? disbursed).ToString("0.00"), numericOnly: true);
        var unusedTxt = new TextBlock { FontWeight = FontWeights.Bold, FontSize = 13, Foreground = Ui.Br("BrushForest"), Margin = new Thickness(0, -4, 0, 10) };
        Body.Children.Add(unusedTxt);

        var returnMethodCb = AddComboField("Unused Funds Handling");
        returnMethodCb.ItemsSource = new[] { "Returned to Fund", "None" };
        returnMethodCb.SelectedItem = existing?.ReturnMethod ?? "Returned to Fund";

        var breakdownBox = AddTextField("Expense Breakdown & Receipt Summary *", existing?.ExpenseBreakdown ?? "", multiline: true);
        var settlementBox = AddTextField("Return / Settlement Notes", existing?.SettlementNotes ?? "");

        string? receiptName = existing?.ReceiptName;
        string? receiptPath = existing?.ReceiptPath;
        var attLabel = new TextBlock { Text = string.IsNullOrEmpty(receiptName) ? "No receipt attached (optional)" : $"Attached: {receiptName}", FontSize = 12, Foreground = Ui.Br("BrushMutedText"), Margin = new Thickness(0, 0, 0, 6) };
        var attBtn = Ui.Btn("Attach Supporting Receipt...", (_, _) =>
        {
            var dlg = new OpenFileDialog { Filter = "Supporting Documents (*.pdf;*.png;*.jpg;*.jpeg)|*.pdf;*.png;*.jpg;*.jpeg" };
            if (dlg.ShowDialog() == true)
            {
                var saved = AttachmentStore.SaveAttachment(dlg.FileName);
                receiptName = saved.DisplayName;
                receiptPath = saved.StoredPath;
                attLabel.Text = $"Attached: {receiptName}";
            }
        }, "SecondaryButton", new Thickness(0, 0, 0, 10));
        Body.Children.Add(attLabel);
        Body.Children.Add(attBtn);

        void UpdateUnused()
        {
            decimal.TryParse(spentBox.Text.Replace(",", ""), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var s);
            var u = Math.Max(0m, disbursed - s);
            unusedTxt.Text = $"Unused / Unspent Cash: {Fmt.Peso(u)}";
            returnMethodCb.IsEnabled = u > 0;
            if (u == 0) returnMethodCb.SelectedItem = "None";
            else if (returnMethodCb.SelectedItem?.ToString() == "None") returnMethodCb.SelectedItem = "Returned to Fund";
        }
        spentBox.TextChanged += (_, _) => UpdateUnused();
        UpdateUnused();

        Footer.Children.Add(Ui.Btn("Cancel", (_, _) => DialogResult = false, "OutlineButton", new Thickness(0, 0, 8, 0)));
        Footer.Children.Add(Ui.Btn("Save Draft", (_, _) => SaveLiquidation(saveAsDraft: true), "SecondaryButton", new Thickness(0, 0, 8, 0)));
        Footer.Children.Add(Ui.Btn("Submit Liquidation", (_, _) => SaveLiquidation(saveAsDraft: false), "PrimaryButton"));

        void SaveLiquidation(bool saveAsDraft)
        {
            ClearError();
            if (!decimal.TryParse(spentBox.Text.Replace(",", ""), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var actual))
            {
                ShowError("Enter a valid Peso amount spent.");
                return;
            }
            var res = ctrl.Submit(req.RequestID, actual, breakdownBox.Text, returnMethodCb.SelectedItem?.ToString() ?? "Returned to Fund",
                settlementBox.Text, receiptName, receiptPath, saveAsDraft);
            if (!res.Ok) ShowError(res.Message);
            else DialogResult = true;
        }
    }
}

public sealed class LiquidationReviewDialog : ModalDialog
{
    public LiquidationReviewDialog(LiquidationService.LiquidationRow row)
        : base($"Review Liquidation — {row.LiquidationNo}", $"{row.RequestNo} • {row.ProgramName}", 520)
    {
        Body.Children.Add(Analytics.InsightBanner("Liquidation Parity Summary",
            $"Submitted By: {row.SubmittedByName} ({row.DateText})\nDisbursed: {row.DisbursedText}  |  Actual Spent: {row.ActualText}  |  Unused Returned: {row.UnusedText} ({row.ReturnMethod})\n\nSummary: {row.ExpenseBreakdown}\nSettlement: {(string.IsNullOrEmpty(row.SettlementNotes) ? "-" : row.SettlementNotes)}"));

        if (!string.IsNullOrEmpty(row.ReceiptPath))
        {
            Body.Children.Add(Ui.Btn($"Open Receipt ({row.ReceiptName})", (_, _) =>
            {
                try { AttachmentStore.OpenAttachment(row.ReceiptPath); }
                catch (Exception ex) { ShowError(Ui.FriendlyError(ex)); }
            }, "SecondaryButton", new Thickness(0, 0, 0, 10)));
        }

        var notes = AddTextField("Finance Verification / Revision Remarks", "", multiline: true);
        var ctrl = new LiquidationController();

        Footer.Children.Add(Ui.Btn("Cancel", (_, _) => DialogResult = false, "OutlineButton", new Thickness(0, 0, 8, 0)));
        Footer.Children.Add(Ui.Btn("Return for Revision", (_, _) =>
        {
            ClearError();
            var res = ctrl.Review(row.LiquidationID, verify: false, notes.Text, row.UpdatedAt);
            if (!res.Ok) ShowError(res.Message);
            else DialogResult = true;
        }, "DangerButton", new Thickness(0, 0, 8, 0)));
        Footer.Children.Add(Ui.Btn("Verify Liquidation", (_, _) =>
        {
            ClearError();
            var res = ctrl.Review(row.LiquidationID, verify: true, notes.Text, row.UpdatedAt);
            if (!res.Ok) ShowError(res.Message);
            else DialogResult = true;
        }, "PrimaryButton"));
    }
}

public sealed class RestorePreviewDialog : ModalDialog
{
    public RestorePreviewDialog(SyncService.RestorePreviewInfo info)
        : base("Database Restore Preview", "Inspect verified contents before replacing your live local database.", 540)
    {
        Body.Children.Add(Analytics.InsightBanner(info.Valid ? "Verified Backup Ready" : "Backup Verification Failed",
            $"{info.VerificationSummary}\n\nFile: {info.FileName} ({info.FileSizeText})\nModified: {info.CreatedText}\nSHA-256: {info.Sha256}", warn: !info.Valid));

        Body.Children.Add(Analytics.InsightBanner("Record Inventory Inside Backup",
            $"Organizations: {info.Organizations}  •  Users: {info.Users}  •  Donations: {info.Donations}\nExpense Requests: {info.Requests}  •  Liquidations: {info.Liquidations}"));

        if (info.PendingLocalSyncCount > 0)
        {
            Body.Children.Add(Analytics.InsightBanner("Unsynchronized Local Changes Warning",
                $"Warning: Your current workspace has {info.PendingLocalSyncCount} unsynchronized local change(s). Restoring will replace them (an automatic pre-restore safety snapshot will be saved).", warn: true));
        }

        Footer.Children.Add(Ui.Btn("Cancel", (_, _) => DialogResult = false, "OutlineButton", new Thickness(0, 0, 8, 0)));
        if (info.Valid)
            Footer.Children.Add(Ui.Btn("Confirm Full Restore", (_, _) => DialogResult = true, "PrimaryButton"));
    }
}
