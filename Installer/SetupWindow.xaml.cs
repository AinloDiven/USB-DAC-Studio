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
                    TxtTitleBar.Text = "卸载 USB DAC Studio";
                    Title = "卸载 USB DAC Studio";
                    TxtUninstallDir.Text = "安装目录：" + _uninstallTargetDir;
                    ShowPage(PageUninstall);
                }
                else
                {
                    string existing = InstallerEngine.GetExistingInstallDir();
                    if (!string.IsNullOrEmpty(existing)) TxtInstallDir.Text = existing;
                    if (InstallerEngine.HasBundledDrivers())
                    {
                        TxtWelcomeSubtitle.Text = "包含 WinUI 3 控制面板、WHCP 合规 USB 音频驱动包及 ASIO 独占支持";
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
            res["AccentBrush"] = new SolidColorBrush(accent);
            res["AccentHoverBrush"] = new SolidColorBrush(accentHover);
            res["AccentTextBrush"] = new SolidColorBrush(dark ? Color.FromRgb(0x08, 0x14, 0x1E) : Colors.White);

            if (dark)
            {
                res["AppBackgroundBrush"] = new SolidColorBrush(micaOk ? Color.FromArgb(0x01, 0x20, 0x20, 0x20) : Color.FromRgb(0x20, 0x20, 0x20));
                res["CardBackgroundBrush"] = new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
                res["CardBorderBrush"] = new SolidColorBrush(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
                res["ControlFillBrush"] = new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
                res["ControlFillHoverBrush"] = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
                res["ControlFillPressedBrush"] = new SolidColorBrush(Color.FromArgb(0x0E, 0xFF, 0xFF, 0xFF));
                res["ControlBorderBrush"] = new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
                res["PopupBackgroundBrush"] = new SolidColorBrush(Color.FromRgb(0x2C, 0x2C, 0x2C));
                res["TextPrimaryBrush"] = new SolidColorBrush(Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF));
                res["TextSecondaryBrush"] = new SolidColorBrush(Color.FromArgb(0xA8, 0xFF, 0xFF, 0xFF));
            }
            else
            {
                res["AppBackgroundBrush"] = new SolidColorBrush(micaOk ? Color.FromArgb(0x01, 0xF3, 0xF3, 0xF3) : Color.FromRgb(0xF3, 0xF3, 0xF3));
                res["CardBackgroundBrush"] = new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF));
                res["CardBorderBrush"] = new SolidColorBrush(Color.FromArgb(0x18, 0x00, 0x00, 0x00));
                res["ControlFillBrush"] = new SolidColorBrush(Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF));
                res["ControlFillHoverBrush"] = new SolidColorBrush(Color.FromArgb(0xE8, 0xFF, 0xFF, 0xFF));
                res["ControlFillPressedBrush"] = new SolidColorBrush(Color.FromArgb(0x10, 0x00, 0x00, 0x00));
                res["ControlBorderBrush"] = new SolidColorBrush(Color.FromArgb(0x20, 0x00, 0x00, 0x00));
                res["PopupBackgroundBrush"] = new SolidColorBrush(Color.FromRgb(0xFC, 0xFC, 0xFC));
                res["TextPrimaryBrush"] = new SolidColorBrush(Color.FromRgb(0x1A, 0x1A, 0x1A));
                res["TextSecondaryBrush"] = new SolidColorBrush(Color.FromRgb(0x5C, 0x5C, 0x5C));
            }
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
                dlg.Description = "选择 USB DAC Studio 安装目录";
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
            TxtProgressTitle.Text = "正在安装 USB DAC Studio...";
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
            TxtProgressTitle.Text = "正在卸载 USB DAC Studio...";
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
                    TxtCompleteTitle.Text = "卸载已完成";
                    TxtCompleteSummary.Text = "已移除 USB DAC Studio 及相关注册项。";
                    ChkLaunchAfter.Visibility = Visibility.Collapsed;
                    CardRebootNotice.Visibility = res.DriverInstalled ? Visibility.Visible : Visibility.Collapsed;
                    TxtRebootHeadline.Text = "建议重启电脑";
                    TxtRebootDetail.Text = "驱动已从系统移除，重启后可彻底释放旧音频设备状态。";
                    BtnRebootNow.Visibility = res.DriverInstalled ? Visibility.Visible : Visibility.Collapsed;
                    BtnFinishLater.Content = res.DriverInstalled ? "稍后重启" : "完成";
                }
                else
                {
                    TxtCompleteTitle.Text = "安装已完成";
                    TxtCompleteSummary.Text = res.DriverInstalled
                        ? "USB DAC Studio、合规驱动包及 ASIO 独占组件均已安装就绪。"
                        : "USB DAC Studio 已安装就绪，并已绑定 ASIO 控制面板入口。";
                    ChkLaunchAfter.Visibility = Visibility.Visible;

                    bool showReboot = res.DriverInstalled || res.RebootRequiredByOs;
                    CardRebootNotice.Visibility = showReboot ? Visibility.Visible : Visibility.Collapsed;
                    BtnRebootNow.Visibility = showReboot ? Visibility.Visible : Visibility.Collapsed;
                    BtnFinishLater.Content = showReboot ? "稍后手动重启" : "完成";

                    if (res.RebootRequiredByOs)
                    {
                        TxtRebootHeadline.Text = "系统需要重启以完成驱动加载";
                        TxtRebootDetail.Text = "Windows 驱动安装返回需要重启标记，建议立即重启电脑使 USB 音频驱动与 ASIO 生效。";
                    }
                    else
                    {
                        TxtRebootHeadline.Text = "建议重启电脑使驱动完全生效";
                        TxtRebootDetail.Text = "已完成合规音频驱动部署，重启系统后可确保驱动服务与独占通道稳定工作。";
                    }
                }
            }
            else
            {
                BadgeCompleteIcon.Background = new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0x6B, 0x6B));
                PathCompleteIcon.Data = Geometry.Parse("M18,18 L36,36 M36,18 L18,36");
                PathCompleteIcon.Stroke = (Brush)FindResource("DangerBrush");
                TxtCompleteTitle.Text = isUninstall ? "卸载未完成" : "安装失败";
                TxtCompleteSummary.Text = res.ErrorMessage ?? "发生未知错误。";
                CardRebootNotice.Visibility = Visibility.Collapsed;
                ChkLaunchAfter.Visibility = Visibility.Collapsed;
                BtnRebootNow.Visibility = Visibility.Collapsed;
                BtnFinishLater.Content = "关闭";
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
