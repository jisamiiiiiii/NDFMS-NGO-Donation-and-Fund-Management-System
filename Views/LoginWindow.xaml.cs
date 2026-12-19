using NDFMS.Services;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace NDFMS.Views;

public partial class LoginWindow : Window
{
    bool _showPassword;
    bool _showRegPassword;
    bool _regUserEdited;
    bool _regUserUpdating;

    public LoginWindow()
    {
        InitializeComponent();
        Ui.ApplyAccessibility();
        SetMode(isSignIn: true, animate: false);
        LoadRegisterOrgs();

        ChkRememberUser.IsChecked = AppPrefs.RememberUser;
        if (AppPrefs.RememberUser && !string.IsNullOrWhiteSpace(AppPrefs.LastUserName))
            TxtLoginUser.Text = AppPrefs.LastUserName;

        TxtRegFullName.TextChanged += (_, _) =>
        {
            if (_regUserEdited || TxtRegFullName.Text.Trim().Length < 3) return;
            try
            {
                _regUserUpdating = true;
                TxtRegUser.Text = RegisterService.SuggestUserName(TxtRegFullName.Text);
            }
            catch { }
            finally { _regUserUpdating = false; }
        };

        Loaded += (_, _) =>
        {
            if (Ui.ShouldAnimate)
            {
                AuthCard.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)));
                CardSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(260))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
            }
            if (string.IsNullOrWhiteSpace(TxtLoginUser.Text)) TxtLoginUser.Focus();
            else TxtLoginPass.Focus();
        };
    }

    void SetMode(bool isSignIn, bool animate = true)
    {
        SignInPanel.Visibility = isSignIn ? Visibility.Visible : Visibility.Collapsed;
        RegisterPanel.Visibility = isSignIn ? Visibility.Collapsed : Visibility.Visible;

        TabSignInBtn.Background = isSignIn ? (Brush)FindResource("BrushEmerald") : Brushes.Transparent;
        TabSignInBtn.Foreground = isSignIn ? Brushes.White : (Brush)FindResource("BrushForest");

        TabRegisterBtn.Background = isSignIn ? Brushes.Transparent : (Brush)FindResource("BrushEmerald");
        TabRegisterBtn.Foreground = isSignIn ? (Brush)FindResource("BrushForest") : Brushes.White;

        double targetW = isSignIn ? 448 : 540;
        if (animate && Ui.ShouldAnimate)
            AuthCard.BeginAnimation(WidthProperty, new DoubleAnimation(targetW, TimeSpan.FromMilliseconds(200)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        else
            AuthCard.Width = targetW;

        HideBanner();
        if (!isSignIn) LoadRegisterOrgs();

        if (animate && Ui.ShouldAnimate)
        {
            var target = isSignIn ? SignInPanel : RegisterPanel;
            target.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
            if (target.RenderTransform is TranslateTransform tt)
                tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }
    }

    void LoadRegisterOrgs()
    {
        try
        {
            var orgs = RegisterService.ActiveOrganizations();
            CmbRegOrg.ItemsSource = orgs;
            if (orgs.Count > 0) CmbRegOrg.SelectedIndex = 0;
        }
        catch { }
    }

    void ShowBanner(string message, bool isError)
    {
        BannerBorder.Visibility = Visibility.Visible;
        BannerBorder.Background = isError ? (Brush)FindResource("BrushDangerSoft") : (Brush)FindResource("BrushMint");
        BannerBorder.BorderBrush = isError ? (Brush)FindResource("BrushDanger") : (Brush)FindResource("BrushEmerald");
        BannerText.Foreground = isError ? (Brush)FindResource("BrushDanger") : (Brush)FindResource("BrushDeepest");
        BannerText.Text = message;
    }

    void HideBanner() => BannerBorder.Visibility = Visibility.Collapsed;

    void TabSignIn_Click(object sender, RoutedEventArgs e) => SetMode(true);
    void TabRegister_Click(object sender, RoutedEventArgs e) => SetMode(false);

    void CheckCapsLock(object sender, RoutedEventArgs e)
    {
        TxtCapsWarning.Visibility = Keyboard.IsKeyToggled(Key.CapsLock) ? Visibility.Visible : Visibility.Collapsed;
    }

    void BtnTogglePw_Click(object sender, RoutedEventArgs e)
    {
        _showPassword = !_showPassword;
        if (_showPassword)
        {
            TxtLoginPassPlain.Text = TxtLoginPass.Password;
            TxtLoginPass.Visibility = Visibility.Collapsed;
            TxtLoginPassPlain.Visibility = Visibility.Visible;
            TxtLoginPassPlain.Focus();
            TxtLoginPassPlain.CaretIndex = TxtLoginPassPlain.Text.Length;
        }
        else
        {
            TxtLoginPass.Password = TxtLoginPassPlain.Text;
            TxtLoginPassPlain.Visibility = Visibility.Collapsed;
            TxtLoginPass.Visibility = Visibility.Visible;
            TxtLoginPass.Focus();
        }
    }

    void BtnToggleRegPw_Click(object sender, RoutedEventArgs e)
    {
        _showRegPassword = !_showRegPassword;
        if (_showRegPassword)
        {
            TxtRegPassPlain.Text = TxtRegPass.Password;
            TxtRegPass.Visibility = Visibility.Collapsed;
            TxtRegPassPlain.Visibility = Visibility.Visible;
        }
        else
        {
            TxtRegPass.Password = TxtRegPassPlain.Text;
            TxtRegPassPlain.Visibility = Visibility.Collapsed;
            TxtRegPass.Visibility = Visibility.Visible;
        }
    }

    void CmbRegType_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RegNewNgoFields == null || RegExistingNgoFields == null) return;
        bool isNewNgo = CmbRegType.SelectedIndex == 0;
        RegNewNgoFields.Visibility = isNewNgo ? Visibility.Visible : Visibility.Collapsed;
        RegExistingNgoFields.Visibility = isNewNgo ? Visibility.Collapsed : Visibility.Visible;
    }

    void CmbRegRole_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TxtRegRoleHint == null || CmbRegRole.SelectedItem is not ComboBoxItem item) return;
        string roleTag = item.Tag?.ToString() ?? "3";
        TxtRegRoleHint.Text = roleTag switch
        {
            "3" => "Manages donors, cash donations, allocations, disbursements, and reports. Requires Admin approval before first login.",
            "4" => "Reviews, approves, or rejects expense requests. Requires Admin approval before first login.",
            _ => "Submits and tracks expense requests for assigned programs. Requires Admin approval before first login."
        };
    }

    void TxtRegUser_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_regUserUpdating)
            _regUserEdited = !string.IsNullOrWhiteSpace(TxtRegUser.Text);
        var u = TxtRegUser.Text.Trim();
        if (u.Length == 0) { TxtRegUserAvail.Text = ""; return; }
        if (u.Length < 4)
        {
            TxtRegUserAvail.Text = "Min 4 chars";
            TxtRegUserAvail.Foreground = (Brush)FindResource("BrushMutedText");
            return;
        }
        try
        {
            bool avail = RegisterService.IsUserNameAvailable(u);
            TxtRegUserAvail.Text = avail ? "Available" : "Already taken";
            TxtRegUserAvail.Foreground = avail ? (Brush)FindResource("BrushEmerald") : (Brush)FindResource("BrushDanger");
        }
        catch { TxtRegUserAvail.Text = ""; }
    }

    string CurrentRegPassword => _showRegPassword ? TxtRegPassPlain.Text : TxtRegPass.Password;

    void RegPass_Changed(object sender, RoutedEventArgs e) => UpdatePasswordStrength();
    void RegPassPlain_Changed(object sender, TextChangedEventArgs e) => UpdatePasswordStrength();

    void UpdatePasswordStrength()
    {
        var pw = CurrentRegPassword;
        var conf = TxtRegConfirm.Password;

        int score = 0;
        if (pw.Length >= 8) score++;
        if (pw.Any(char.IsLetter) && pw.Any(char.IsDigit)) score++;
        if (pw.Length >= 10 && pw.Any(c => !char.IsLetterOrDigit(c))) score++;

        if (pw.Length == 0)
        {
            PwStrengthBar.Width = 0;
            TxtPwStrength.Text = "Use 8+ chars with letters & numbers";
            TxtPwStrength.Foreground = (Brush)FindResource("BrushMutedText");
        }
        else if (score <= 1)
        {
            PwStrengthBar.Width = 72;
            PwStrengthBar.Background = (Brush)FindResource("BrushDanger");
            TxtPwStrength.Text = "Weak — needs 8+ chars, letters & numbers";
            TxtPwStrength.Foreground = (Brush)FindResource("BrushDanger");
        }
        else if (score == 2)
        {
            PwStrengthBar.Width = 148;
            PwStrengthBar.Background = (Brush)FindResource("BrushWarning");
            TxtPwStrength.Text = "Good — meets requirements";
            TxtPwStrength.Foreground = (Brush)FindResource("BrushWarning");
        }
        else
        {
            PwStrengthBar.Width = 228;
            PwStrengthBar.Background = (Brush)FindResource("BrushEmerald");
            TxtPwStrength.Text = "Strong password";
            TxtPwStrength.Foreground = (Brush)FindResource("BrushEmerald");
        }

        if (conf.Length == 0) { TxtPwMatch.Text = ""; }
        else if (pw == conf)
        {
            TxtPwMatch.Text = "Passwords match";
            TxtPwMatch.Foreground = (Brush)FindResource("BrushEmerald");
        }
        else
        {
            TxtPwMatch.Text = "Passwords do not match";
            TxtPwMatch.Foreground = (Brush)FindResource("BrushDanger");
        }
    }

    void LoginInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) AttemptLogin();
    }

    void BtnLogin_Click(object sender, RoutedEventArgs e) => AttemptLogin();

    void BtnRecoveryReset_Click(object sender, RoutedEventArgs e)
    {
        HideBanner();
        if (new RecoveryResetDialog(TxtLoginUser.Text.Trim()).ShowDialog() == true)
            ShowBanner("Password recovered successfully via verification token. You may now sign in.", isError: false);
    }

    void AttemptLogin()
    {
        HideBanner();
        try
        {
            string pw = _showPassword ? TxtLoginPassPlain.Text : TxtLoginPass.Password;
            AuthService.Login(TxtLoginUser.Text, pw);
            AppPrefs.SetLoginUser(TxtLoginUser.Text, ChkRememberUser.IsChecked == true);
            var main = new MainWindow();
            Application.Current.MainWindow = main;
            main.Show();
            Close();
        }
        catch (Exception ex)
        {
            ShowBanner(Ui.FriendlyError(ex), isError: true);
        }
    }

    void BtnRegister_Click(object sender, RoutedEventArgs e)
    {
        HideBanner();
        try
        {
            string createdUser = TxtRegUser.Text.Trim();
            string pw = CurrentRegPassword;
            bool isStaff = CmbRegType.SelectedIndex != 0;

            if (!isStaff)
            {
                RegisterService.RegisterNewNgo(
                    TxtRegOrgName.Text, TxtRegOrgAddr.Text, TxtRegOrgContact.Text,
                    TxtRegFullName.Text, createdUser, pw, TxtRegConfirm.Password);
            }
            else
            {
                if (CmbRegOrg.SelectedItem is not RegisterService.OrgOption org)
                    throw new BusinessException("Please select an organization.");
                var roleItem = CmbRegRole.SelectedItem as ComboBoxItem;
                int roleId = int.Parse(roleItem?.Tag?.ToString() ?? "5");
                RegisterService.RegisterStaff(
                    org.OrgID, roleId, TxtRegFullName.Text, createdUser, pw, TxtRegConfirm.Password);
            }

            SetMode(true);
            TxtLoginUser.Text = createdUser;
            TxtLoginPass.Password = "";
            TxtLoginPassPlain.Text = "";
            ShowBanner(
                isStaff
                    ? $"Account '{createdUser}' created and pending Administrator activation."
                    : $"Organization & account '{createdUser}' created. You may now log in.",
                isError: false);
        }
        catch (Exception ex)
        {
            ShowBanner(Ui.FriendlyError(ex), isError: true);
        }
    }
}
