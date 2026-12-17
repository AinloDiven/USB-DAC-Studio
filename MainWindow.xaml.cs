using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using BravoHDModernCPL.Services;
using Forms = System.Windows.Forms;

namespace BravoHDModernCPL
{
    public partial class MainWindow : Window
    {
        private const int WM_SETTINGCHANGE = 0x001A;
        private const int WM_DEVICECHANGE = 0x0219;
        private const int WM_DWMCOLORIZATIONCOLORCHANGED = 0x0320;
        private const int DBT_DEVNODES_CHANGED = 0x0007;

        private readonly string _appBaseDir = AppDomain.CurrentDomain.BaseDirectory;
        private readonly InfRegistryService _infRegistry;
        private readonly BravoAsioService _asioService = new BravoAsioService();
        private readonly CoreAudioService _audioService = new CoreAudioService();
        private readonly DispatcherTimer _pollTimer = new DispatcherTimer();
        private readonly DispatcherTimer _usbDebounceTimer = new DispatcherTimer();

        private Forms.NotifyIcon _trayIcon;
        private System.Drawing.Icon _currentTrayDrawingIcon;
        private string _lastTrayStateKey = string.Empty;

        private List<AudioDeviceInfo> _devices = new List<AudioDeviceInfo>();
        private AudioDeviceInfo _selectedDevice;

        private bool _suppressUiEvents = false;
        private bool _isRealExit = false;
        private bool _isAsioRunning = false;
        private bool? _lastAppliedDark = null;
        private Color _lastAppliedAccent = Colors.Transparent;
        private HwndSource _hwndSource;

        private readonly Dictionary<int, ToggleButton> _asioBitButtons = new Dictionary<int, ToggleButton>();
        private readonly Dictionary<int, ToggleButton> _asioBufButtons = new Dictionary<int, ToggleButton>();
        private readonly Dictionary<int, ToggleButton> _wdmBitButtons = new Dictionary<int, ToggleButton>();
        private readonly Dictionary<int, ToggleButton> _wdmRateButtons = new Dictionary<int, ToggleButton>();

        private static readonly int[] AsioBitOptions = { 16, 24, 32 };
        private static readonly int[] AsioBufferOptions = { 3, 5, 7, 10, 15, 20, 30, 50, 100 };
        private static readonly Geometry GeoVolOn = CreateFrozenGeo("M2,6 L5,6 L9,2.5 L9,13.5 L5,10 L2,10 Z M11.5,5.5 A3.5,3.5 0 0 1 11.5,10.5");
        private static readonly Geometry GeoVolMute = CreateFrozenGeo("M2,6 L5,6 L9,2.5 L9,13.5 L5,10 L2,10 Z M11,5.5 L15,9.5 M15,5.5 L11,9.5");

        private static Geometry CreateFrozenGeo(string data)
        {
            var g = Geometry.Parse(data);
            g.Freeze();
            return g;
        }

        public MainWindow(bool startMinimized)
        {
            InitializeComponent();
            _infRegistry = new InfRegistryService(_appBaseDir);

            BuildAsioPillButtons();
            SetupTrayIcon();

            SourceInitialized += MainWindow_SourceInitialized;
            Loaded += (s, e) =>
            {
                ApplySystemTheme();
                ChkAutoStart.IsChecked = AppSettingsService.IsAutoStartEnabled();
                ChkCloseToTray.IsChecked = AppSettingsService.GetCloseToTray();
                RenderInfPacksAndAsioList();
                RefreshDevices();
                PollLiveState();
            };

            Closing += MainWindow_Closing;

            _usbDebounceTimer.Interval = TimeSpan.FromMilliseconds(650);
            _usbDebounceTimer.Tick += (s, e) =>
            {
                _usbDebounceTimer.Stop();
                RefreshDevices();
                PollLiveState();
            };

            _pollTimer.Interval = TimeSpan.FromMilliseconds(startMinimized ? 1000 : 500);
            _pollTimer.Tick += (s, e) => PollLiveState();
            _pollTimer.Start();

            IsVisibleChanged += (s, e) =>
            {
                _pollTimer.Interval = TimeSpan.FromMilliseconds(IsVisible ? 500 : 1000);
                if (IsVisible) PollLiveState();
            };

            if (startMinimized)
            {
                // Ensure HWND + WM_DEVICECHANGE hook exist even before the window is ever shown
                EnsureWndProcHook();
                ChkCloseToTray.IsChecked = AppSettingsService.GetCloseToTray();
                RefreshDevices();
                PollLiveState();
            }
        }

        private void MainWindow_SourceInitialized(object sender, EventArgs e)
        {
            ApplySystemTheme();
            EnsureWndProcHook();
        }

        private void EnsureWndProcHook()
        {
            if (_hwndSource != null) return;
            IntPtr hwnd = new WindowInteropHelper(this).EnsureHandle();
            _hwndSource = HwndSource.FromHwnd(hwnd);
            if (_hwndSource != null)
            {
                _hwndSource.AddHook(WndProc);
            }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_DEVICECHANGE && wParam.ToInt32() == DBT_DEVNODES_CHANGED)
            {
                // Auto-detect USB DAC plug/unplug immediately
                _usbDebounceTimer.Stop();
                _usbDebounceTimer.Start();
            }
            else if (msg == WM_SETTINGCHANGE || msg == WM_DWMCOLORIZATIONCOLORCHANGED)
            {
                // Follow Windows dark/light mode and accent color live
                Dispatcher.BeginInvoke(new Action(ApplySystemTheme));
            }
            return IntPtr.Zero;
        }

        private void BuildAsioPillButtons()
        {
            foreach (int bits in AsioBitOptions)
            {
                var btn = new ToggleButton
                {
                    Style = (Style)FindResource("PillToggleStyle"),
                    Content = bits + " bit",
                    Tag = bits,
                    MinWidth = 88
                };
                btn.Click += AsioBitBtn_Click;
                _asioBitButtons[bits] = btn;
                PanelAsioBits.Children.Add(btn);
            }

            foreach (int ms in AsioBufferOptions)
            {
                var btn = new ToggleButton
                {
                    Style = (Style)FindResource("PillToggleStyle"),
                    Content = ms + " ms",
                    Tag = ms,
                    MinWidth = 72
                };
                btn.Click += AsioBufBtn_Click;
                _asioBufButtons[ms] = btn;
                PanelAsioBuffers.Children.Add(btn);
            }
        }

        private void ApplySystemTheme()
        {
            bool dark = DwmHelper.IsSystemDarkTheme();
            var accent = DwmHelper.GetSystemAccentColor(dark);
            if (_lastAppliedDark.HasValue && _lastAppliedDark.Value == dark && _lastAppliedAccent == accent)
                return;

            _lastAppliedDark = dark;
            _lastAppliedAccent = accent;
            bool micaOk = DwmHelper.ApplyWin11Mica(this, dark);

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
                SetFrozenBrush(res, "CardBackgroundSecondaryBrush", Color.FromArgb(0x0C, 0xFF, 0xFF, 0xFF));
                SetFrozenBrush(res, "CardBorderBrush", Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
                SetFrozenBrush(res, "ControlFillBrush", Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
                SetFrozenBrush(res, "ControlFillHoverBrush", Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
                SetFrozenBrush(res, "ControlFillPressedBrush", Color.FromArgb(0x0E, 0xFF, 0xFF, 0xFF));
                SetFrozenBrush(res, "ControlBorderBrush", Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
                SetFrozenBrush(res, "TextPrimaryBrush", Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF));
                SetFrozenBrush(res, "TextSecondaryBrush", Color.FromArgb(0xA8, 0xFF, 0xFF, 0xFF));
                SetFrozenBrush(res, "TextTertiaryBrush", Color.FromArgb(0x72, 0xFF, 0xFF, 0xFF));
                SetFrozenBrush(res, "NavSelectedBgBrush", Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
                SetFrozenBrush(res, "PopupBackgroundBrush", Color.FromRgb(0x2C, 0x2C, 0x2C));
            }
            else
            {
                SetFrozenBrush(res, "AppBackgroundBrush", micaOk ? Color.FromArgb(0x01, 0xF3, 0xF3, 0xF3) : Color.FromRgb(0xF3, 0xF3, 0xF3));
                SetFrozenBrush(res, "CardBackgroundBrush", Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF));
                SetFrozenBrush(res, "CardBackgroundSecondaryBrush", Color.FromArgb(0x88, 0xFF, 0xFF, 0xFF));
                SetFrozenBrush(res, "CardBorderBrush", Color.FromArgb(0x18, 0x00, 0x00, 0x00));
                SetFrozenBrush(res, "ControlFillBrush", Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF));
                SetFrozenBrush(res, "ControlFillHoverBrush", Color.FromArgb(0xE8, 0xFF, 0xFF, 0xFF));
                SetFrozenBrush(res, "ControlFillPressedBrush", Color.FromArgb(0x10, 0x00, 0x00, 0x00));
                SetFrozenBrush(res, "ControlBorderBrush", Color.FromArgb(0x20, 0x00, 0x00, 0x00));
                SetFrozenBrush(res, "TextPrimaryBrush", Color.FromRgb(0x1A, 0x1A, 0x1A));
                SetFrozenBrush(res, "TextSecondaryBrush", Color.FromRgb(0x5C, 0x5C, 0x5C));
                SetFrozenBrush(res, "TextTertiaryBrush", Color.FromRgb(0x88, 0x88, 0x88));
                SetFrozenBrush(res, "NavSelectedBgBrush", Color.FromArgb(0x12, 0x00, 0x00, 0x00));
                SetFrozenBrush(res, "PopupBackgroundBrush", Color.FromRgb(0xFC, 0xFC, 0xFC));
            }
        }

        private static void SetFrozenBrush(ResourceDictionary res, string key, Color color)
        {
            var b = new SolidColorBrush(color);
            b.Freeze();
            res[key] = b;
        }

        private void RefreshDevices()
        {
            _suppressUiEvents = true;
            try
            {
                _audioService.InvalidateVolumeCache();
                _asioService.RefreshRegistrationCache();
                _infRegistry.Reload(_appBaseDir);
                string prevId = _selectedDevice != null ? _selectedDevice.Id : null;

                var connectedPnpDacs = _infRegistry.DetectConnectedDacs();
                _devices = _audioService.EnumerateManagedRenderDevices(connectedPnpDacs);
                CmbDevices.ItemsSource = _devices;

                if (_devices.Count > 0)
                {
                    _selectedDevice = _devices.FirstOrDefault(d => d.Id == prevId) ?? _devices[0];
                    CmbDevices.SelectedItem = _selectedDevice;
                }
                else
                {
                    _selectedDevice = null;
                }

                UpdateDevicePanels();
            }
            finally
            {
                _suppressUiEvents = false;
            }
        }

        private void UpdateDevicePanels()
        {
            if (_selectedDevice == null)
            {
                // Strict empty state: ZERO fabricated numbers or controls
                PanelDeviceEmpty.Visibility = Visibility.Visible;
                PanelDeviceLive.Visibility = Visibility.Collapsed;
                PanelAsioEmpty.Visibility = Visibility.Visible;
                PanelAsioLive.Visibility = Visibility.Collapsed;

                TxtEmptyHint.Text = Loc.Get("S_EmptyDeviceHint");

                NavStatusDevice.Text = Loc.Get("S_NavNoDevice");
                NavStatusSub.Text = Loc.Get("S_NavConnectHint");
                NavStatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "TextTertiaryBrush");
                return;
            }

            PanelDeviceEmpty.Visibility = Visibility.Collapsed;
            PanelDeviceLive.Visibility = Visibility.Visible;
            PanelAsioEmpty.Visibility = Visibility.Collapsed;
            PanelAsioLive.Visibility = Visibility.Visible;

            var hw = _selectedDevice.HardwareInfo;
            NavStatusDevice.Text = _selectedDevice.FriendlyName;
            TxtLiveDriverBadge.Text = (hw != null && !string.IsNullOrEmpty(hw.ServiceName))
                ? hw.ServiceName + (string.IsNullOrEmpty(hw.DriverVersion) ? "" : " · " + hw.DriverVersion)
                : "USB Audio";

            TxtLiveHardwareMeta.Text = hw != null
                ? Loc.Format("S_HwMetaFmt",
                    string.IsNullOrEmpty(hw.VidPid) ? "--" : hw.VidPid,
                    string.IsNullOrEmpty(hw.DriverProvider) ? "--" : hw.DriverProvider,
                    string.IsNullOrEmpty(hw.MatchedInfPack) ? Loc.Get("S_DriverPackExternal") : hw.MatchedInfPack)
                : _selectedDevice.InterfaceName;

            // Volume from live hardware
            _suppressUiEvents = true;
            int pct = (int)Math.Round(_selectedDevice.VolumeScalar * 100.0);
            SliderVolume.Value = pct;
            TxtVolumePercent.Text = pct + "%";
            TxtVolumeDb.Text = string.Format("{0:0.0} dB", _selectedDevice.VolumeDb);
            UpdateMuteIcon(_selectedDevice.IsMuted);
            _suppressUiEvents = false;

            // Rebuild Bit Depth & Sample Rate buttons strictly from hardware-supported capabilities
            PanelWdmBits.Children.Clear();
            PanelWdmRates.Children.Clear();
            _wdmBitButtons.Clear();
            _wdmRateButtons.Clear();

            foreach (int bits in _selectedDevice.SupportedBits)
            {
                var btn = new ToggleButton
                {
                    Style = (Style)FindResource("PillToggleStyle"),
                    Content = bits + " bit",
                    Tag = bits,
                    MinWidth = 88
                };
                btn.Click += WdmBitBtn_Click;
                _wdmBitButtons[bits] = btn;
                PanelWdmBits.Children.Add(btn);
            }

            foreach (int rate in _selectedDevice.SupportedRates)
            {
                string label = rate % 1000 == 0
                    ? string.Format("{0} kHz", rate / 1000)
                    : string.Format("{0:0.0} kHz", rate / 1000.0);
                var btn = new ToggleButton
                {
                    Style = (Style)FindResource("PillToggleStyle"),
                    Content = label,
                    Tag = rate,
                    MinWidth = 92
                };
                btn.Click += WdmRateBtn_Click;
                _wdmRateButtons[rate] = btn;
                PanelWdmRates.Children.Add(btn);
            }

            SyncFormatButtonsState();
            UpdateHeroWdmDisplay();
        }

        private void SyncFormatButtonsState()
        {
            if (_selectedDevice == null) return;

            BadgeFormatLock.Visibility = _isAsioRunning ? Visibility.Visible : Visibility.Collapsed;
            TxtFormatSubtitle.Text = Loc.Get(_isAsioRunning ? "S_FormatSubtitleLocked" : "S_FormatSubtitleNormal");

            foreach (var kv in _wdmBitButtons)
            {
                kv.Value.IsEnabled = !_isAsioRunning;
                kv.Value.IsChecked = (_selectedDevice.CurrentBits == kv.Key);
            }

            foreach (var kv in _wdmRateButtons)
            {
                bool comboSupported = _selectedDevice.AcceptedContainerBits.ContainsKey(kv.Key + "_" + _selectedDevice.CurrentBits);
                kv.Value.IsEnabled = !_isAsioRunning && comboSupported;
                kv.Value.IsChecked = (_selectedDevice.CurrentSampleRate == kv.Key);
            }
        }

        private void UpdateHeroWdmDisplay()
        {
            if (_selectedDevice == null) return;
            TxtHeroModeLabel.Text = "SYSTEM PCM";
            TxtHeroModeLabel.Foreground = (Brush)FindResource("AccentBrush");
            int r = _selectedDevice.CurrentSampleRate;
            TxtHeroRate.Text = r > 0
                ? (r % 1000 == 0 ? string.Format("{0} kHz", r / 1000) : string.Format("{0:0.0} kHz", r / 1000.0))
                : "--";
            TxtHeroBits.Text = (_selectedDevice.CurrentBits > 0 && _selectedDevice.CurrentChannels > 0)
                ? string.Format("{0} bit · {1} Ch", _selectedDevice.CurrentBits, _selectedDevice.CurrentChannels)
                : "--";
        }

        private void PollLiveState()
        {
            if (_selectedDevice == null)
            {
                UpdateTrayStatus(TrayPlaybackState.Idle, Loc.Get("S_TrayNoDevice"));
                return;
            }

            var snap = _asioService.ReadLiveSnapshot();
            bool running = snap.LiveSharedMemoryOpen && snap.State == BravoAsioState.Running;
            bool active = snap.LiveSharedMemoryOpen && snap.State >= BravoAsioState.Loaded;

            // Compute real playback state for tray icon (Idle=#2D333B, Playing=#1D3B2D, HighRes/DSD=#5E282C)
            TrayPlaybackState trayState = TrayPlaybackState.Idle;
            string trayTip = "USB DAC Studio · " + _selectedDevice.FriendlyName;
            if (running)
            {
                bool isHighRes = snap.IsDsdMode || snap.ActiveSampleRate >= 88200;
                trayState = isHighRes ? TrayPlaybackState.HighResPlaying : TrayPlaybackState.Playing;
                trayTip = "USB DAC Studio · ASIO " + (snap.IsDsdMode ? snap.FormatBadge : (snap.ActiveSampleRate / 1000.0).ToString("0.#") + " kHz");
            }
            else if (_audioService.IsEndpointPlayingAudio(_selectedDevice.Id))
            {
                bool isHighRes = _selectedDevice.CurrentSampleRate >= 88200;
                trayState = isHighRes ? TrayPlaybackState.HighResPlaying : TrayPlaybackState.Playing;
                trayTip = Loc.Format("S_TrayPlayingFmt", _selectedDevice.CurrentSampleRate / 1000.0);
            }

            // When minimized to tray, only update tray icon & skip all UI/volume work
            if (!IsVisible)
            {
                UpdateTrayStatus(trayState, trayTip);
                return;
            }

            if (running != _isAsioRunning)
            {
                _isAsioRunning = running;
                SyncFormatButtonsState();
            }

            // Only show BRAVO-HD parameter card if BRAVO-HD ASIO is actually registered on this PC
            CardBravoAsioParams.Visibility = snap.IsAsioDriverRegistered ? Visibility.Visible : Visibility.Collapsed;

            TxtAsioState.Text = snap.LiveSharedMemoryOpen ? snap.StateDisplayName : "UNLOAD";
            TxtAsioDevName.Text = !string.IsNullOrEmpty(snap.DeviceName) ? snap.DeviceName : "--";
            NavStatusSub.Text = running
                ? Loc.Format("S_NavAsioRunningFmt", snap.FormatBadge)
                : Loc.Format("S_NavConnectedFmt", TxtHeroRate.Text);

            DotAsioState.Fill = running
                ? (Brush)FindResource("SuccessBrush")
                : (active ? (Brush)FindResource("AccentBrush") : (Brush)FindResource("TextTertiaryBrush"));

            NavStatusDot.Fill = running
                ? (snap.IsDsdMode ? (Brush)FindResource("DsdGoldBrush") : (Brush)FindResource("SuccessBrush"))
                : (Brush)FindResource("SuccessBrush");

            // Indicators light up ONLY when live ASIO is actually RUNNING
            SetFormatIndicator(IndPCM, TxtIndPCM, running && snap.FormatBadge == "PCM", false);
            SetFormatIndicator(IndDSD64, TxtIndDSD64, running && snap.FormatBadge == "DSD64", true);
            SetFormatIndicator(IndDSD128, TxtIndDSD128, running && snap.FormatBadge == "DSD128", true);
            SetFormatIndicator(IndDSD256, TxtIndDSD256, running && snap.FormatBadge == "DSD256", true);
            SetFormatIndicator(IndDSD512, TxtIndDSD512, running && snap.FormatBadge == "DSD512", true);

            if (running && snap.ActiveSampleRate > 0)
            {
                string rateStr = snap.ActiveSampleRate % 1000 == 0
                    ? string.Format("{0} kHz", snap.ActiveSampleRate / 1000)
                    : string.Format("{0:0.0} kHz", snap.ActiveSampleRate / 1000.0);

                TxtAsioStreamSpec.Text = snap.IsDsdMode
                    ? snap.FormatBadge + " (Native)"
                    : string.Format("{0} bit · {1}", snap.ActiveBits, rateStr);
                TxtAsioLatency.Text = snap.ActiveLatencyMs > 0
                    ? string.Format("{0:0.1} ms", snap.ActiveLatencyMs)
                    : "--";
                TxtAsioTelemetryLine.Text = Loc.Format("S_AsioTelemetryLiveFmt", TxtAsioStreamSpec.Text, TxtAsioLatency.Text);

                TxtHeroModeLabel.Text = snap.IsDsdMode ? "ASIO NATIVE DSD" : "ASIO ACTIVE";
                TxtHeroModeLabel.Foreground = (Brush)FindResource(snap.IsDsdMode ? "DsdGoldBrush" : "SuccessBrush");
                TxtHeroRate.Text = snap.IsDsdMode ? snap.FormatBadge : rateStr;
                TxtHeroBits.Text = snap.IsDsdMode
                    ? Loc.Format("S_HeroLatencyDsdFmt", TxtAsioLatency.Text)
                    : Loc.Format("S_HeroLatencyPcmFmt", snap.ActiveBits, TxtAsioLatency.Text);
            }
            else
            {
                TxtAsioStreamSpec.Text = "--";
                TxtAsioLatency.Text = "--";
                TxtAsioTelemetryLine.Text = snap.IsAsioDriverRegistered
                    ? (active ? Loc.Format("S_AsioTelemetryLoadedFmt", snap.StateDisplayName) : Loc.Get("S_AsioTelemetryIdle"))
                    : Loc.Get("S_AsioTelemetryUnregistered");

                UpdateHeroWdmDisplay();
            }

            // Update ASIO preference buttons strictly from live shared memory / real registry values
            foreach (var kv in _asioBitButtons)
            {
                if (snap.LiveSharedMemoryOpen && snap.SupportedBitsMask != 0)
                {
                    int bitIndex = kv.Key == 16 ? 1 : (kv.Key == 24 ? 2 : 3);
                    kv.Value.IsEnabled = ((snap.SupportedBitsMask >> bitIndex) & 1) == 1;
                }
                else
                {
                    kv.Value.IsEnabled = snap.IsAsioDriverRegistered;
                }
                kv.Value.IsChecked = snap.PreferredBits.HasValue && snap.PreferredBits.Value == kv.Key;
            }
            for (int i = 0; i < AsioBufferOptions.Length; i++)
            {
                int ms = AsioBufferOptions[i];
                var btn = _asioBufButtons[ms];
                if (snap.LiveSharedMemoryOpen && snap.SupportedBufferMask != 0)
                    btn.IsEnabled = ((snap.SupportedBufferMask >> i) & 1) == 1;
                else
                    btn.IsEnabled = snap.IsAsioDriverRegistered;
                btn.IsChecked = snap.PreferredBufferMs.HasValue && snap.PreferredBufferMs.Value == ms;
            }

            // Live sync real hardware endpoint volume
            if (!SliderVolume.IsMouseCaptureWithin)
            {
                float scalar, db;
                bool muted;
                if (_audioService.GetVolume(_selectedDevice.Id, out scalar, out db, out muted))
                {
                    _suppressUiEvents = true;
                    _selectedDevice.VolumeScalar = scalar;
                    _selectedDevice.VolumeDb = db;
                    _selectedDevice.IsMuted = muted;
                    int pct = (int)Math.Round(scalar * 100.0);
                    if (Math.Abs(SliderVolume.Value - pct) >= 1) SliderVolume.Value = pct;
                    TxtVolumePercent.Text = pct + "%";
                    TxtVolumeDb.Text = string.Format("{0:0.0} dB", db);
                    UpdateMuteIcon(muted);
                    _suppressUiEvents = false;
                }
            }

            UpdateTrayStatus(trayState, trayTip);
        }

        private void RenderInfPacksAndAsioList()
        {
            PanelInfPacks.Children.Clear();
            if (_infRegistry.LoadedPacks.Count == 0)
            {
                var emptyTb = new TextBlock { Text = Loc.Get("S_NoInfPacks"), FontSize = 12 };
                emptyTb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                PanelInfPacks.Children.Add(emptyTb);
            }
            else
            {
                foreach (var pack in _infRegistry.LoadedPacks)
                {
                    var row = new Border
                    {
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(6),
                        Padding = new Thickness(12, 8, 12, 8),
                        Margin = new Thickness(0, 0, 0, 6)
                    };
                    row.SetResourceReference(Border.BackgroundProperty, "CardBackgroundSecondaryBrush");
                    row.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");

                    var sp = new StackPanel();
                    sp.Children.Add(new TextBlock
                    {
                        Text = string.Format("{0}  ·  {1}", pack.FolderName, Path.GetFileName(pack.InfPath)),
                        FontSize = 13,
                        FontWeight = FontWeights.SemiBold
                    });
                    var metaTb = new TextBlock
                    {
                        Text = Loc.Format("S_InfPackMetaFmt",
                            pack.ServiceNames.Count > 0 ? string.Join(", ", pack.ServiceNames) : "--",
                            pack.VidPids.Count,
                            string.IsNullOrEmpty(pack.DriverVersion) ? "--" : pack.DriverVersion),
                        FontSize = 11,
                        Margin = new Thickness(0, 2, 0, 0)
                    };
                    metaTb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                    sp.Children.Add(metaTb);
                    row.Child = sp;
                    PanelInfPacks.Children.Add(row);
                }
            }

            PanelRegisteredAsio.Children.Clear();
            var asioDrivers = BravoAsioService.EnumerateRegisteredAsioDrivers();
            if (asioDrivers.Count == 0)
            {
                var emptyAsio = new TextBlock { Text = Loc.Get("S_NoAsioDrivers"), FontSize = 12 };
                emptyAsio.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                PanelRegisteredAsio.Children.Add(emptyAsio);
            }
            else
            {
                foreach (var drv in asioDrivers)
                {
                    var row = new Border
                    {
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(6),
                        Padding = new Thickness(12, 8, 12, 8),
                        Margin = new Thickness(0, 0, 0, 6)
                    };
                    row.SetResourceReference(Border.BackgroundProperty, "CardBackgroundSecondaryBrush");
                    row.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");

                    var sp = new StackPanel();
                    sp.Children.Add(new TextBlock
                    {
                        Text = drv.Name + Loc.Get(drv.Exists ? "S_AsioStatusReady" : "S_AsioStatusMissing"),
                        FontSize = 13,
                        FontWeight = FontWeights.SemiBold
                    });
                    var pathTb = new TextBlock
                    {
                        Text = string.IsNullOrEmpty(drv.DllPath) ? drv.Clsid : drv.DllPath,
                        FontSize = 11,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        Margin = new Thickness(0, 2, 0, 0)
                    };
                    pathTb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                    sp.Children.Add(pathTb);
                    row.Child = sp;
                    PanelRegisteredAsio.Children.Add(row);
                }
            }
        }

        private void UpdateMuteIcon(bool muted)
        {
            Geometry target = muted ? GeoVolMute : GeoVolOn;
            if (!ReferenceEquals(PathMuteIcon.Data, target))
                PathMuteIcon.Data = target;
        }

        private void SetFormatIndicator(Border border, TextBlock label, bool isActive, bool isGold)
        {
            if (isActive)
            {
                var brush = (Brush)FindResource(isGold ? "DsdGoldBrush" : "AccentBrush");
                border.Background = brush;
                border.BorderBrush = brush;
                label.Foreground = (Brush)FindResource("AccentTextBrush");
            }
            else
            {
                border.Background = (Brush)FindResource("ControlFillBrush");
                border.BorderBrush = (Brush)FindResource("ControlBorderBrush");
                label.Foreground = (Brush)FindResource("TextSecondaryBrush");
            }
        }

        #region UI Events

        private void Nav_Checked(object sender, RoutedEventArgs e)
        {
            if (PageDevice == null || PageAsio == null || PageSettings == null) return;
            PageDevice.Visibility = NavDevice.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PageAsio.Visibility = NavAsio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PageSettings.Visibility = NavSettings.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }

        private void CmbDevices_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressUiEvents) return;
            _selectedDevice = CmbDevices.SelectedItem as AudioDeviceInfo;
            UpdateDevicePanels();
        }

        private void WdmBitBtn_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as ToggleButton;
            if (_selectedDevice == null || btn == null || !(btn.Tag is int)) return;
            int bits = (int)btn.Tag;
            if (bits == _selectedDevice.CurrentBits)
            {
                btn.IsChecked = true;
                return;
            }
            int targetRate = _selectedDevice.CurrentSampleRate > 0 ? _selectedDevice.CurrentSampleRate : 48000;
            if (!_selectedDevice.AcceptedContainerBits.ContainsKey(targetRate + "_" + bits))
            {
                int fallback = _selectedDevice.SupportedRates.FirstOrDefault(r => _selectedDevice.AcceptedContainerBits.ContainsKey(r + "_" + bits));
                if (fallback > 0) targetRate = fallback;
            }
            ApplyWdmFormat(targetRate, bits);
        }

        private void WdmRateBtn_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as ToggleButton;
            if (_selectedDevice == null || btn == null || !(btn.Tag is int)) return;
            int rate = (int)btn.Tag;
            if (rate == _selectedDevice.CurrentSampleRate)
            {
                btn.IsChecked = true;
                return;
            }
            int targetBits = _selectedDevice.CurrentBits > 0 ? _selectedDevice.CurrentBits : 24;
            ApplyWdmFormat(rate, targetBits);
        }

        private void ApplyWdmFormat(int rate, int bits)
        {
            if (_selectedDevice == null) return;
            int containerBits;
            if (!_selectedDevice.AcceptedContainerBits.TryGetValue(rate + "_" + bits, out containerBits))
                containerBits = bits;

            string err;
            if (_audioService.SetDeviceFormat(_selectedDevice.Id, rate, bits, containerBits, out err))
            {
                TxtFormatFeedback.Text = Loc.Format("S_FormatSwitchedFmt", bits, rate);
                TxtFormatFeedback.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
                TxtFormatFeedback.Visibility = Visibility.Visible;
                RefreshDevices();
            }
            else
            {
                TxtFormatFeedback.Text = err ?? Loc.Get("S_FormatSwitchFailed");
                TxtFormatFeedback.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
                TxtFormatFeedback.Visibility = Visibility.Visible;
                SyncFormatButtonsState();
            }
        }

        private void SliderVolume_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_suppressUiEvents || _selectedDevice == null) return;
            _audioService.SetVolume(_selectedDevice.Id, (float)(e.NewValue / 100.0));
            TxtVolumePercent.Text = ((int)Math.Round(e.NewValue)) + "%";
            float s, db;
            bool m;
            if (_audioService.GetVolume(_selectedDevice.Id, out s, out db, out m))
                TxtVolumeDb.Text = string.Format("{0:0.0} dB", db);
        }

        private void BtnVolPreset_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            if (_selectedDevice == null || btn == null || btn.Tag == null) return;
            int pct;
            if (int.TryParse(btn.Tag.ToString(), out pct))
            {
                _audioService.SetVolume(_selectedDevice.Id, pct / 100f);
                SliderVolume.Value = pct;
            }
        }

        private void BtnMute_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedDevice == null) return;
            bool next = !_selectedDevice.IsMuted;
            _audioService.SetMute(_selectedDevice.Id, next);
            _selectedDevice.IsMuted = next;
            UpdateMuteIcon(next);
        }

        private void BtnOpenWinSound_Click(object sender, RoutedEventArgs e)
        {
            try { Process.Start("mmsys.cpl"); } catch { }
        }

        private void AsioBitBtn_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as ToggleButton;
            if (btn != null && btn.Tag is int)
            {
                _asioService.SetPreferredBits((int)btn.Tag);
                PollLiveState();
            }
        }

        private void AsioBufBtn_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as ToggleButton;
            if (btn != null && btn.Tag is int)
            {
                _asioService.SetPreferredBufferMs((int)btn.Tag);
                PollLiveState();
            }
        }

        private void BtnAsioReset_Click(object sender, RoutedEventArgs e)
        {
            _asioService.SetPreferredBits(32);
            _asioService.SetPreferredBufferMs(50);
            PollLiveState();
        }

        private void BtnOpenDriversFolder_Click(object sender, RoutedEventArgs e)
        {
            string dir = Path.Combine(_appBaseDir, "drivers");
            if (!Directory.Exists(dir))
            {
                try { Directory.CreateDirectory(dir); } catch { }
            }
            string target = Directory.Exists(dir) ? dir : _appBaseDir;
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = "\"" + target.TrimEnd('\\') + "\"",
                    UseShellExecute = false
                });
            }
            catch { }
        }

        private void ChkAutoStart_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            var mainMod = Process.GetCurrentProcess().MainModule;
            string exePath = mainMod != null ? mainMod.FileName : Path.Combine(_appBaseDir, "BravoHDACPLUI.exe");
            AppSettingsService.SetAutoStart(ChkAutoStart.IsChecked == true, exePath);
        }

        private void ChkCloseToTray_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            AppSettingsService.SetCloseToTray(ChkCloseToTray.IsChecked == true);
        }

        private void BtnRefreshAll_Click(object sender, RoutedEventArgs e)
        {
            RefreshDevices();
            RenderInfPacksAndAsioList();
            PollLiveState();
        }

        private void BtnMinimize_Click(object sender, RoutedEventArgs e) { WindowState = WindowState.Minimized; }

        private void BtnClose_Click(object sender, RoutedEventArgs e) { Close(); }

        #endregion

        #region System Tray & Lifecycle

        private void SetupTrayIcon()
        {
            _currentTrayDrawingIcon = TrayIconHelper.CreateTrayIcon(TrayPlaybackState.Idle);
            _trayIcon = new Forms.NotifyIcon
            {
                Icon = _currentTrayDrawingIcon,
                Text = "USB DAC Studio",
                Visible = true
            };

            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add(Loc.Get("S_TrayOpen"), null, (s, e) => ShowAndActivate());
            menu.Items.Add(Loc.Get("S_TrayRescan"), null, (s, e) => Dispatcher.BeginInvoke(new Action(RefreshDevices)));
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add(Loc.Get("S_TrayExit"), null, (s, e) => ExitApplication());

            _trayIcon.ContextMenuStrip = menu;
            _trayIcon.MouseClick += (s, e) =>
            {
                if (e.Button == Forms.MouseButtons.Left) ShowAndActivate();
            };
        }

        private void UpdateTrayStatus(TrayPlaybackState state, string tip)
        {
            if (_trayIcon == null) return;
            string safeTip = (tip ?? "USB DAC Studio");
            if (safeTip.Length > 63) safeTip = safeTip.Substring(0, 63);

            string key = ((int)state).ToString();
            if (key != _lastTrayStateKey)
            {
                _lastTrayStateKey = key;
                var oldIcon = _currentTrayDrawingIcon;
                _currentTrayDrawingIcon = TrayIconHelper.CreateTrayIcon(state);
                _trayIcon.Icon = _currentTrayDrawingIcon;
                if (oldIcon != null) oldIcon.Dispose();
            }

            if (_trayIcon.Text != safeTip)
                _trayIcon.Text = safeTip;
        }

        public void ShowAndActivate()
        {
            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            Topmost = true;
            Topmost = false;
            Focus();
        }

        private void MainWindow_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (!_isRealExit && ChkCloseToTray.IsChecked == true)
            {
                e.Cancel = true;
                Hide();
                return;
            }

            _pollTimer.Stop();
            _usbDebounceTimer.Stop();
            if (_hwndSource != null)
            {
                _hwndSource.RemoveHook(WndProc);
                _hwndSource = null;
            }
            _audioService.Dispose();
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }
            if (_currentTrayDrawingIcon != null) _currentTrayDrawingIcon.Dispose();
            Application.Current.Shutdown();
        }

        private void ExitApplication()
        {
            _isRealExit = true;
            Close();
        }

        #endregion
    }
}
