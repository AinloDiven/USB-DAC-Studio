using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using BravoHDModernCPL.Services;
using Forms = System.Windows.Forms;

namespace UsbDacStudioSetup
{
    public partial class SetupWindow : Window
    {
        private readonly bool _uninstallMode;
        private bool _isBusy = false;
        private InstallResult _lastResult;
        private string _uninstallTargetDir;

        public SetupWindow(bool uninstallMode)
        {
            InitializeComponent();
            _uninstallMode = uninstallMode;

            SourceInitialized += (s, e) => ApplySystemTheme();
            Loaded += (s, e) =>
            {
                ApplySystemTheme();
                if (_uninstallMode)
                {
                    _uninstallTargetDir = InstallerEngine.GetExistingInstallDir();
                    TxtTitleBar.Text = Loc.Get("I_UninstallTitle");
                    Title = Loc.Get("I_UninstallTitle");
                    TxtUninstallDir.Text = Loc.Format("I_InstallDirFmt", _uninstallTargetDir);
                    ShowPage(PageUninstall);
                }
                else
                {
                    string existing = InstallerEngine.GetExistingInstallDir();
                    if (!string.IsNullOrEmpty(existing)) TxtInstallDir.Text = existing;
                    if (InstallerEngine.HasBundledDrivers())
                    {
                        TxtWelcomeSubtitle.Text = Loc.Get("I_SubtitleWithDrivers");
                    }
                    ShowPage(PageWelcome);
                }
            };
        }

        private void ApplySystemTheme()
        {
            bool dark = DwmHelper.IsSystemDarkTheme();
            bool micaOk = DwmHelper.ApplyWin11Mica(this, dark);
            var accent = DwmHelper.GetSystemAccentColor(dark);
            Color accentHover = dark
                ? Color.FromRgb((byte)Math.Min(255, accent.R + 24), (byte)Math.Min(255, accent.G + 24), (byte)Math.Min(255, accent.B + 24))
                : Color.FromRgb((byte)Math.Max(0, accent.R - 18), (byte)Math.Max(0, accent.G - 18), (byte)Math.Max(0, accent.B - 18));

            var res = Application.Current.Resources;
            SetFrozenBrush(res, "AccentBrush", accent);
            SetFrozenBrush(res, "AccentHoverBrush", accentHover);
            SetFrozenBrush(res, "AccentTextBrush", dark ? Color.FromRgb(0x08, 0x14, 0x1E) : Colors.White);

            if (dark)
            {
                SetFrozenBrush(res, "AppBackgroundBrush", micaOk ? Color.FromArgb(0x01, 0x20, 0x20, 0x20) : Color.FromRgb(0x20, 0x20, 0x20));
                SetFrozenBrush(res, "CardBackgroundBrush", Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
                SetFrozenBrush(res, "CardBorderBrush", Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
                SetFrozenBrush(res, "ControlFillBrush", Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
                SetFrozenBrush(res, "ControlFillHoverBrush", Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
                SetFrozenBrush(res, "ControlFillPressedBrush", Color.FromArgb(0x0E, 0xFF, 0xFF, 0xFF));
                SetFrozenBrush(res, "ControlBorderBrush", Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
                SetFrozenBrush(res, "PopupBackgroundBrush", Color.FromRgb(0x2C, 0x2C, 0x2C));
                SetFrozenBrush(res, "TextPrimaryBrush", Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF));
                SetFrozenBrush(res, "TextSecondaryBrush", Color.FromArgb(0xA8, 0xFF, 0xFF, 0xFF));
            }
            else
            {
                SetFrozenBrush(res, "AppBackgroundBrush", micaOk ? Color.FromArgb(0x01, 0xF3, 0xF3, 0xF3) : Color.FromRgb(0xF3, 0xF3, 0xF3));
                SetFrozenBrush(res, "CardBackgroundBrush", Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF));
                SetFrozenBrush(res, "CardBorderBrush", Color.FromArgb(0x18, 0x00, 0x00, 0x00));
                SetFrozenBrush(res, "ControlFillBrush", Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF));
                SetFrozenBrush(res, "ControlFillHoverBrush", Color.FromArgb(0xE8, 0xFF, 0xFF, 0xFF));
                SetFrozenBrush(res, "ControlFillPressedBrush", Color.FromArgb(0x10, 0x00, 0x00, 0x00));
                SetFrozenBrush(res, "ControlBorderBrush", Color.FromArgb(0x20, 0x00, 0x00, 0x00));
                SetFrozenBrush(res, "PopupBackgroundBrush", Color.FromRgb(0xFC, 0xFC, 0xFC));
                SetFrozenBrush(res, "TextPrimaryBrush", Color.FromRgb(0x1A, 0x1A, 0x1A));
                SetFrozenBrush(res, "TextSecondaryBrush", Color.FromRgb(0x5C, 0x5C, 0x5C));
            }
        }

        private static void SetFrozenBrush(ResourceDictionary res, string key, Color color)
        {
            var b = new SolidColorBrush(color);
            b.Freeze();
            res[key] = b;
        }

        private void ShowPage(UIElement target)
        {
            PageWelcome.Visibility = target == PageWelcome ? Visibility.Visible : Visibility.Collapsed;
            PageProgress.Visibility = target == PageProgress ? Visibility.Visible : Visibility.Collapsed;
            PageComplete.Visibility = target == PageComplete ? Visibility.Visible : Visibility.Collapsed;
            PageUninstall.Visibility = target == PageUninstall ? Visibility.Visible : Visibility.Collapsed;
        }

        private void BtnBrowse_Click(object sender, RoutedEventArgs e)
        {
            using (var dlg = new Forms.FolderBrowserDialog())
            {
                dlg.Description = Loc.Get("I_BrowseDesc");
                dlg.SelectedPath = TxtInstallDir.Text;
                if (dlg.ShowDialog() == Forms.DialogResult.OK && !string.IsNullOrEmpty(dlg.SelectedPath))
                {
                    string selected = dlg.SelectedPath;
                    if (!selected.EndsWith("USB DAC Studio", StringComparison.OrdinalIgnoreCase))
                        selected = Path.Combine(selected, "USB DAC Studio");
                    TxtInstallDir.Text = selected;
                }
            }
        }

        private async void BtnStartInstall_Click(object sender, RoutedEventArgs e)
        {
            string dir = (TxtInstallDir.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(dir)) return;

            var opts = new InstallOptions
            {
                InstallDir = dir,
                CreateDesktopShortcut = ChkDesktopShortcut.IsChecked == true,
                AutoStart = ChkAutoStart.IsChecked == true
            };

            _isBusy = true;
            BtnCloseCaption.IsEnabled = false;
            TxtProgressTitle.Text = Loc.Get("I_InstallingTitle");
            ProgressBarMain.Value = 0;
            TxtProgressPct.Text = "0%";
            ShowPage(PageProgress);

            _lastResult = await Task.Run(() => InstallerEngine.RunInstall(opts, (pct, msg) =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    ProgressBarMain.Value = pct;
                    TxtProgressPct.Text = pct + "%";
                    TxtProgressStep.Text = msg;
                }));
            }));

            _isBusy = false;
            BtnCloseCaption.IsEnabled = true;
            PresentCompletion(_lastResult, isUninstall: false);
        }

        private async void BtnStartUninstall_Click(object sender, RoutedEventArgs e)
        {
            bool removeDrivers = ChkUninstallDrivers.IsChecked == true;
            _isBusy = true;
            BtnCloseCaption.IsEnabled = false;
            TxtProgressTitle.Text = Loc.Get("I_UninstallingTitle");
            ProgressBarMain.Value = 0;
            TxtProgressPct.Text = "0%";
            ShowPage(PageProgress);

            _lastResult = await Task.Run(() => InstallerEngine.RunUninstall(_uninstallTargetDir, removeDrivers, (pct, msg) =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    ProgressBarMain.Value = pct;
                    TxtProgressPct.Text = pct + "%";
                    TxtProgressStep.Text = msg;
                }));
            }));

            _isBusy = false;
            BtnCloseCaption.IsEnabled = true;
            PresentCompletion(_lastResult, isUninstall: true);
        }

        private void PresentCompletion(InstallResult res, bool isUninstall)
        {
            if (res.Success)
            {
                BadgeCompleteIcon.Background = new SolidColorBrush(Color.FromArgb(0x22, 0x6C, 0xCB, 0x5F));
                PathCompleteIcon.Data = Geometry.Parse("M16,28 L24,36 L39,19");
                PathCompleteIcon.Stroke = (Brush)FindResource("SuccessBrush");

                if (isUninstall)
                {
                    TxtCompleteTitle.Text = Loc.Get("I_UninstallCompleteTitle");
                    TxtCompleteSummary.Text = Loc.Get("I_UninstallCompleteSummary");
                    ChkLaunchAfter.Visibility = Visibility.Collapsed;
                    CardRebootNotice.Visibility = res.DriverInstalled ? Visibility.Visible : Visibility.Collapsed;
                    TxtRebootHeadline.Text = Loc.Get("I_RebootUninstTitle");
                    TxtRebootDetail.Text = Loc.Get("I_RebootUninstDetail");
                    BtnRebootNow.Visibility = res.DriverInstalled ? Visibility.Visible : Visibility.Collapsed;
                    BtnFinishLater.Content = Loc.Get(res.DriverInstalled ? "I_BtnRebootLater" : "I_BtnFinish");
                }
                else
                {
                    TxtCompleteTitle.Text = Loc.Get("I_InstallCompleteTitle");
                    TxtCompleteSummary.Text = Loc.Get(res.DriverInstalled ? "I_InstallCompleteWithDrv" : "I_InstallCompleteNoDrv");
                    ChkLaunchAfter.Visibility = Visibility.Visible;

                    bool showReboot = res.DriverInstalled || res.RebootRequiredByOs;
                    CardRebootNotice.Visibility = showReboot ? Visibility.Visible : Visibility.Collapsed;
                    BtnRebootNow.Visibility = showReboot ? Visibility.Visible : Visibility.Collapsed;
                    BtnFinishLater.Content = Loc.Get(showReboot ? "I_BtnRebootLater" : "I_BtnFinish");

                    if (res.RebootRequiredByOs)
                    {
                        TxtRebootHeadline.Text = Loc.Get("I_RebootRequiredTitle");
                        TxtRebootDetail.Text = Loc.Get("I_RebootRequiredDetail");
                    }
                    else
                    {
                        TxtRebootHeadline.Text = Loc.Get("I_RebootRecommendTitle");
                        TxtRebootDetail.Text = Loc.Get("I_RebootRecommendDetail");
                    }
                }
            }
            else
            {
                BadgeCompleteIcon.Background = new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0x6B, 0x6B));
                PathCompleteIcon.Data = Geometry.Parse("M18,18 L36,36 M36,18 L18,36");
                PathCompleteIcon.Stroke = (Brush)FindResource("DangerBrush");
                TxtCompleteTitle.Text = Loc.Get(isUninstall ? "I_UninstallFailedTitle" : "I_InstallFailedTitle");
                TxtCompleteSummary.Text = res.ErrorMessage ?? Loc.Get("I_UnknownError");
                CardRebootNotice.Visibility = Visibility.Collapsed;
                ChkLaunchAfter.Visibility = Visibility.Collapsed;
                BtnRebootNow.Visibility = Visibility.Collapsed;
                BtnFinishLater.Content = Loc.Get("I_BtnClose");
            }

            ShowPage(PageComplete);
        }

        private void BtnRebootNow_Click(object sender, RoutedEventArgs e)
        {
            DialogRebootOverlay.Visibility = Visibility.Visible;
        }

        private void BtnCancelRebootDialog_Click(object sender, RoutedEventArgs e)
        {
            DialogRebootOverlay.Visibility = Visibility.Collapsed;
        }

        private void BtnConfirmReboot_Click(object sender, RoutedEventArgs e)
        {
            InstallerEngine.TriggerSystemReboot();
            Close();
        }

        private void BtnFinishLater_Click(object sender, RoutedEventArgs e)
        {
            if (!_uninstallMode && _lastResult != null && _lastResult.Success &&
                ChkLaunchAfter.IsChecked == true && !string.IsNullOrEmpty(_lastResult.InstalledExePath) &&
                File.Exists(_lastResult.InstalledExePath))
            {
                try { Process.Start(_lastResult.InstalledExePath); } catch { }
            }
            Close();
        }

        private void BtnMinimize_Click(object sender, RoutedEventArgs e) { WindowState = WindowState.Minimized; }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            if (!_isBusy) Close();
        }
    }
}
