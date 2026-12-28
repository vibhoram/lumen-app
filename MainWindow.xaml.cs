// D-Island - Copyright 2026 h7 (ibuildrigs) and contributors.
// Licensed under the D-Island License 1.0; see LICENSE.txt and NOTICE.txt.

using System.Diagnostics;
using System.Globalization;
using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using DIsland.Interop;
using DIsland.Services;
using Microsoft.Win32;

namespace DIsland;

public partial class MainWindow : Window
{
    // Design-space width of the root; the window is this times the Size setting. The root's height
    // starts at 300 (XAML) and grows if the expanded content needs more (UpdateWindowHeight).
    private const double BaseWidth = 620; // wide enough that bubbles beside a wide pill (alarm, notification) never run off the window edge

    private const double IslandTopMargin = 8;
    private const double ExpandedWidth = 420;
    private const double IslandExpandedRadius = 32;
    private const double NotchCompactRadius = 14;
    private const double NotchExpandedRadius = 26;
    private const double NotchShoulder = 8;
    private const double BaseStiffness = 420;
    private const int LeavePollMs = 50;

    private static readonly Color DefaultMediaAccent = Color.FromRgb(0x30, 0xD1, 0x58);

    private readonly AppSettings _settings;
    private readonly StateController _state = new();
    private readonly TimerService _timer = new();
    private readonly MediaService _media = new();
    private readonly VolumeService _volume = new();
    private readonly BrightnessService _brightness = new();
    private readonly VolumeKeyHook _volumeKeys = new();
    private readonly MouseShakeService _shake = new();
    private readonly Hotkey _assistHotkey = new(2);
    private readonly Hotkey _pasteHotkey = new(3);
    private string? _assistHotkeyText, _pasteHotkeyText;
    private readonly List<(Hotkey Hook, string Page)> _pageHotkeys = new();
    private int _nextPageHotkeyId = 100;
    private AssistantPanel _assistant = null!;
    private bool _assistFit;
    private PetWidget _pet = null!;
    private bool _petWasPlaying;
    private FocusSession _focusSession = null!;
    private readonly ClipboardHistory _clipHistory = new();
    private ClipboardPanel _clipPanel = null!;
    private readonly BatteryService _battery = new();
    private readonly WallpaperEngineService _wallpaper = new();
    private readonly DeviceService _devices = new();
    private readonly KeyboardWatcher _keyboard = new();
    private readonly FocusService _focus = new();
    private readonly ClipboardWatcher _clipboard = new();
    private readonly PrivacyService _privacy = new();
    private readonly StopwatchService _stopwatch = new();
    private readonly AlarmService _alarms;
    private readonly StatusService _status = new();
    private System.Media.SoundPlayer? _alarmSound;
    private readonly ShelfService _shelf = new();
    private readonly NotesService _notes = new();
    private readonly NotificationService _notifications = new();
    private readonly CalendarService _calendar;
    private readonly WeatherService _weather;
    private string? _weatherKey;
    private readonly Hotkey _toggleHotkey = new(1);
    private string? _toggleHotkeyText;
    private ClipboardEvent? _lastCopy;
    private readonly WindowEventWatcher _windows;
    private readonly BackgroundDetector _background;

    // Liquid Glass: the island excludes itself from capture, then blurs a live copy of the screen behind it.
    private const double MaxGlassBlur = 40;
    private readonly ScreenCapture _capture = new();
    private readonly DispatcherTimer _glassTimer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    private WriteableBitmap? _glassBitmap;
    private readonly BlurEffect _blur = new() { Radius = 14, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance };
    private readonly LiquidGlassEffect _refraction = new();
    private bool _excludedFromCapture;
    private bool _captureUnsupported;

    // Short grace period so a brief pause between tracks doesn't flap the wallpaper's audio.
    private readonly DispatcherTimer _wallpaperUnmuteTimer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private bool _wallpaperMutedByUs;

    private readonly Spring _width = new(150);
    private readonly Spring _height = new(34);
    private readonly Spring _radius = new(17);
    // 0 = Dynamic Island, 1 = notch: switching shape morphs between the two instead of jumping.
    private readonly Spring _notch = new(0);
    private readonly Stopwatch _frameClock = Stopwatch.StartNew();
    private double _lastFrameTime;
    private double _lastAppliedFrame;
    private bool _animating;

    private readonly FrameworkElement[] _views;
    private FrameworkElement? _currentView;

    private readonly DispatcherTimer _clockTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _hoverTimer = new();
    private readonly DispatcherTimer _leavePoll = new() { Interval = TimeSpan.FromMilliseconds(LeavePollMs) };
    private readonly DispatcherTimer _progressTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private int _msOutside;
    /// <summary>After a global hotkey / tray command opens the island, leave-poll ignores the cursor until this time.</summary>
    private DateTime _hotkeyHoldUntil;
    private long _lastKey = Environment.TickCount64;
    private DateTime _collapsedAt;
    private bool _hoverSuppressed;
    private bool _equalizerRunning;
    private bool _osdDimmed;
    private Artwork? _shownArt;
    private string? _shownArtAppId;
    private WallpaperTheme? _shownWallpaperTheme;

    private readonly SolidColorBrush _pillBrush = new(Colors.Black);
    private readonly DropShadowEffect _shadow = new() { BlurRadius = 22, ShadowDepth = 3, Direction = 270, Color = Colors.Black };
    private Color? _accent;

    public MainWindow(AppSettings settings)
    {
        StartupMark("window constructor");
        _settings = settings;
        _notch.Reset(IsNotch ? 1 : 0);
        _weather = new WeatherService(settings);
        _calendar = new CalendarService(settings);
        _alarms = new AlarmService(settings);
        InitializeComponent();
        _assistant = new AssistantPanel(_settings);
        AssistantPage.Children.Add(_assistant);
        _assistant.BeginTypingRequested += BeginTyping;
        _assistant.EndTypingRequested += () => EndTyping(restoreFocus: true);
        _assistant.OpenSettingsRequested += () => SettingsRequested?.Invoke(null);
        _assistant.ScreenRequested = CaptureScreenAsync;
        WireClara();
        WireContext();
        WireMonitors();
        WireBar();
        WireTouchGlow();
        ActivityBubble.IsVisibleChanged += (_, _) => UpdateBubbleRings();
        ActivityBubble.SizeChanged += (_, _) => UpdateBubbleRings();
        ActivityStrand.SizeChanged += (_, _) => UpdateGpuShape();
        WireMusic();
        WireMediaVolumeChip();
        WireDock();
        ArtBanner.IsVisibleChanged += (_, _) => { ApplyTabSelection(); };
        _pet = new PetWidget { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed };
        Root.Children.Add(_pet);
        ApplyPetSettings();
        _lyricsPanel = new LyricsPanel();
        LyricsPage.Children.Add(_lyricsPanel);
        _lyricsPanel.SeekRequested += time => _media.Seek(time);
        _lyricsInline = new LyricsPanel(viewHeight: 190, header: false);
        LyricsInlineHost.Child = _lyricsInline;
        _lyricsInline.SeekRequested += time => _media.Seek(time);
        _focusSession = new FocusSession(_settings, _timer);
        WirePet();
        WireSnooze();
        WireTray();
        WireMenu();
        WireCarry();
        ApplyMusicLayout();
        FocusPage.Children.Add(new FocusPanel(_focusSession, _settings, _timer));
        WireVitals();
        // Buttons lift and swell on hover; clip the pages a few pixels outside their box so no edge of a button is cut off
        // (the clip is still needed while pages slide past each other).
        PageHost.SizeChanged += (_, e) => PageHost.Clip = new RectangleGeometry(new Rect(-8, -8, e.NewSize.Width + 16, e.NewSize.Height + 16));
        WireAlarmRow();
        _clipPanel = new ClipboardPanel(_clipHistory);
        ClipboardPage.Children.Add(_clipPanel);
        _clipPanel.BeginTypingRequested += BeginTyping;
        _clipPanel.EndTypingRequested += () => EndTyping(restoreFocus: true);
        _clipPanel.AskClaraRequested += AskClaraAbout;
        SettingsWindow._clipboardHistoryClear = () => _clipHistory.Clear(keepPinned: false);
        // The chat grows and shrinks (attachment, long answers, multi-line input): re-fit the island.
        SizeChangedEventHandler refit = (_, _) =>
        {
            if (_assistFit) return;
            _assistFit = true;
            Dispatcher.BeginInvoke(() =>
            {
                _assistFit = false;
                if (_state.IsExpanded && _page is ExpandedPage.Assistant or ExpandedPage.Clipboard) Render();
            }, DispatcherPriority.Background);
        };
        AssistantPage.SizeChanged += refit;
        ClipboardPage.SizeChanged += refit;
        _windows = new WindowEventWatcher(TimeSpan.FromMilliseconds(30));
        _background = new BackgroundDetector(GetIslandScreenRect, _windows);
        _windows.Changed += () =>
        {
            KeepOnTop(); // cheap check; only acts if something now covers the island
            UpdateWinUiBehind();
            if (_gpuActive) _gpuBlur?.SyncWindows();
        };

        _views = new FrameworkElement[]
        {
            ClockView, MediaView, TimerView, StopwatchView, OsdView, BatteryView, TimerDoneView, InfoView, NotificationView,
            ExpandedView,
        };
        foreach (var view in _views)
        {
            view.Opacity = 0;
            view.IsHitTestVisible = false;
            view.RenderTransform = new ScaleTransform(1, 1);
            view.RenderTransformOrigin = view == ExpandedView ? new Point(0.5, 0) : new Point(0.5, 0.5);
        }
        PillShape.Fill = _pillBrush;

        _state.Changed += Render;
        _settings.Changed += ApplySettings;

        _timer.Tick += OnTimerTick;
        _timer.StateChanged += OnTimerStateChanged;
        _timer.Finished += OnTimerFinished;
        _media.Changed += OnMediaChanged;
        _media.TimelineChanged += () =>
        {
            if (!_state.IsExpanded) return;
            var showProgress = _media.Current is { Duration.Ticks: > 0 };
            if (showProgress != (ProgressRow.Visibility == Visibility.Visible)) Render(); // row appears/disappears
            else UpdateProgress();
        };
        _volume.Changed += OnVolumeChanged;
        _brightness.Changed += ShowBrightness;
        _volumeKeys.VolumeKey += OnVolumeKey;
        // Shake: if an alert (notification, code...) is showing, it goes away and the pill stays; otherwise hide / show the pill.
        // Don't hide while the cursor is over Settings — scrolling there was false-firing Magic Shake and burying the island.
        _shake.Shaken += () =>
        {
            _pet.React(PetEvent.Shake);
            if (CarryVisible) HideCarry();
            else if (!IslandHidden && _state.Transient is not null) _state.DismissTransient();
            else if (!IslandHidden && SettingsIsVisible() && CursorOverSettings()) return; // shaking over Settings = scrolling there
            else SetIslandHidden(!IslandHidden);
        };
        _hitTestTimer.Tick += (_, _) => HitTestTick();
        PreviewKeyDown += (_, _) => _lastKey = Environment.TickCount64;
        _battery.Alert += OnBatteryAlert;
        _devices.Changed += OnDeviceChanged;
        _keyboard.LockToggled += OnLockToggled;
        _keyboard.PasteShortcut += OnPasteShortcut;
        _focus.Changed += OnFocusChanged;
        _clipboard.Copied += OnCopied;
        _privacy.Changed += OnPrivacyChanged;
        _toggleHotkey.Pressed += () => SetIslandHidden(!IslandHidden);
        _keyboard.ShortcutPressed += () => SetIslandHidden(!IslandHidden); // same shortcut, when another app owns it
        _keyboard.AssistShortcutPressed += OnAssistHotkey;
        _keyboard.QuickPasteShortcutPressed += OnPasteHotkey;
        _weather.Changed += () =>
        {
            UpdateWeather();
            UpdateClock(); // the idle pill may show the temperature
            UpdateIdleWeatherBubble();
            BuildHomeGlance(); // Home glance was stuck on "—" until something else refreshed it
        };
        _wallpaper.Changed += OnWallpaperChanged;
        _background.Changed += ApplyTheme;
        _wallpaperUnmuteTimer.Tick += (_, _) =>
        {
            _wallpaperUnmuteTimer.Stop();
            ReleaseWallpaperMute();
        };

        _clockTimer.Tick += (_, _) =>
        {
            UpdateClock();
            // Relative times ("in 5 min", "3m") on an open page.
            if (!_state.IsExpanded || _animating) return;
            if (_page == ExpandedPage.Home) UpdateNextUp();
            else if (_page == ExpandedPage.Calendar) BuildCalendar();
            else if (_page == ExpandedPage.Notifications) BuildNotificationList();
        };
        _hoverTimer.Tick += (_, _) =>
        {
            _hoverTimer.Stop();
            if (_peeking || _hoverSuppressed || _state.IsExpanded) return;
            // Bubbles/pet don't open the island — keep trying while still over chrome until the pill is under the cursor.
            if (!IsCursorOverPill())
            {
                if (NativeMethods.GetCursorPos(out var c) && OverInteractiveChrome(c.X, c.Y))
                    _hoverTimer.Start();
                return;
            }
            // Alarm / notification action pills: don't expand out from under the buttons.
            // Only skip when that alert is actually what's on the pill (a stuck flag used to block hover forever).
            if (_state.CurrentView is IslandView.TimerDone or IslandView.Notification) return;
            // The Copied pill is a button (open path / link / terminal): hovering it must not swallow it.
            if (_state.CurrentView == IslandView.Info && _infoAction is not null) return;
            SetExpanded(true);
        };
        _leavePoll.Tick += OnLeavePoll;
        _progressTimer.Tick += (_, _) => UpdateProgress();

        Root.MouseEnter += OnRootMouseEnter;
        Root.MouseLeave += OnRootMouseLeave;
        Root.MouseLeftButtonUp += OnRootMouseLeftButtonUp;
        Root.PreviewMouseWheel += OnRootPreviewMouseWheel;
        WheelScrolling.Attach(AppsPage, pixelsPerNotch: 36);
        WheelScrolling.Attach(ShelfScroller, pixelsPerNotch: 36);
        WheelScrolling.Attach(NotificationsScroller, pixelsPerNotch: 36);
        WheelScrolling.Attach(CalendarScroller, pixelsPerNotch: 36);
        InitShelf();
        InitNotes();
        InitEnergySaver();
        _stopwatch.Tick += OnStopwatchTick;
        _stopwatch.StateChanged += OnStopwatchStateChanged;
        _alarms.Ring += OnAlarmRing;
        _status.Changed += OnStatusChanged;
        _state.Changed += UpdateSecondActivity;
        _state.Changed += () =>
        {
            // The alarm rings while its alert is up: clicked away or timed out stops the sound.
            if (_alarmSound is not null && _state.Transient != IslandView.TimerDone) StopAlarmSound();
            if (_state.Transient != IslandView.TimerDone) HideAlarmActions();
        };
        _notifications.Arrived += OnNotificationArrived;
        _notifications.Changed += BuildNotificationList;
        _calendar.Changed += () => { BuildCalendar(); UpdateNextUp(); };
        _calendar.Reminder += OnCalendarReminder;
        Root.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            OpenSettings();
        };

        _glassTimer.Tick += (_, _) => CaptureGlass();
        InitMotionArtwork();
        LocationChanged += (_, _) => SyncGpuBounds();
        SizeChanged += (_, _) => SyncGpuBounds();
        // DPI change: glass clip was built with the old scale — looks like a hard seam until expand/collapse rebuilds it.
        DpiChanged += (_, _) => Dispatcher.InvokeAsync(RefreshGlassHost, DispatcherPriority.Loaded);

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Loaded += (_, _) => Reposition();
        DpiChanged += (_, _) => Dispatcher.InvokeAsync(Reposition);
        Closed += OnClosed;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        // waking from sleep: a friendly "welcome back" that fits the time of day
        SystemEvents.PowerModeChanged += (_, e) =>
        {
            if (e.Mode != PowerModes.Resume) return;
            Dispatcher.InvokeAsync(async () =>
            {
                await Task.Delay(1800); // let Windows settle
                var hour = DateTime.Now.Hour;
                var hello = hour switch { < 5 => "Still up?", < 12 => "Good morning", < 17 => "Welcome back", < 21 => "Good evening", _ => "Welcome back" };
                ShowInfo(TransientPriority.Device, 300, "", hello, DateTime.Now.ToString("h:mm tt"), seconds: 2.4);
                _pet.React(PetEvent.Click);
            });
        };

        ApplySettings();
    }

    /// <summary>The gear button or a right-click on the island asked for the settings window.</summary>
    /// <summary>Opens Settings; optional section name (e.g. "Weather") scrolls there with a pulse highlight.</summary>
    public event Action<string?>? SettingsRequested;

    /// <summary>Hidden with the shortcut or the tray menu: nothing shows, alerts included.</summary>
    public bool IslandHidden { get; private set; }

    // Hiding: the island shrinks into the top edge and fades; the window hides once the springs settle
    // (OnRendering). Showing again mid-way just grows it back.
    private bool _hideAnimating;

    public void SetIslandHidden(bool hidden)
    {
        if (hidden == IslandHidden) return;
        if (hidden)
        {
            _hoverTimer.Stop();
            EndTyping(restoreFocus: true);
            SetExpanded(false);
            _state.DismissTransient();
            IslandHidden = true; // Render() is skipped from here on
            Root.IsHitTestVisible = false;
            UpdateEqualizer(); // stops the bars' meter loop while nothing can be seen
            if (!IsVisible)
            {
                FinishHide();
                return;
            }
            _hideAnimating = true;
            FadeRoot(0, 160);
            AnimateTo(0, 0, 0);
        }
        else
        {
            IslandHidden = false;
            if (_hideAnimating)
            {
                _hideAnimating = false; // still on screen: grow back from wherever it is
            }
            else
            {
                // Grow out of the top edge, like it went.
                _width.Reset(0);
                _height.Reset(0);
                _radius.Reset(0);
                ApplyGeometry();
                Show();
                _gpuActive = false; // make UpdateGlass show the blur window again
                UpdateGlass();
                KeepOnTop(force: true);
            }
            Root.IsHitTestVisible = true;
            FadeRoot(1, 200);
            Render(); // whatever changed while hidden
            UpdateEqualizer();
            _hitTestTimer.Start(); // resume empty-chrome click-through polling
        }
    }

    private void FinishHide()
    {
        _hideAnimating = false;
        _hitTestTimer.Stop();
        ApplyPassThrough(false);
        if (_peeking) SetPeek(false);
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero) NativeMethods.SetWindowRgn(hwnd, IntPtr.Zero, true);
        _gpuBlur?.SetVisible(false);
        Hide();
    }

    private void FadeRoot(double opacity, double ms)
    {
        var fade = new DoubleAnimation(opacity, TimeSpan.FromMilliseconds(ms / SpeedFactor))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Timeline.SetDesiredFrameRate(fade, FrameRateCap);
        Root.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>(Re)registers the hide/show shortcut when its setting changes.</summary>
    private void UpdateToggleHotkey()
    {
        if (new WindowInteropHelper(this).Handle == IntPtr.Zero) return; // registered once the window exists
        if (_settings.ToggleHotkey == _toggleHotkeyText) return;
        _toggleHotkeyText = _settings.ToggleHotkey;
        var text = _settings.ToggleHotkey;
        var problem = _toggleHotkey.Set(text);

        // Another app registered the same combination first (RegisterHotKey is first come, first
        // served; graphics, keyboard and overlay utilities often take Ctrl+Alt shortcuts). Recognise it
        // from raw keyboard input instead, so it still works on those PCs.
        _keyboard.Shortcut = _toggleHotkey.TakenByAnotherApp && Hotkey.TryParse(text, out var modifiers, out var key)
            ? (modifiers, KeyInterop.VirtualKeyFromKey(key))
            : null;
        _keyboard.Update();
        RefreshHotkeyProblem(problem);
    }

    private bool IsNotch => _settings.Mode == IslandMode.Notch;
    private bool IsGlass => _settings.Material == IslandMaterial.LiquidGlass;
    /// <summary>How far the shape is between island (0) and notch (1), mid-morph after a shape change.</summary>
    private double NotchAmount => Math.Clamp(_notch.Value, 0, 1);
    private double PillTop => IslandTopMargin * MorphLower(NotchAmount);

    // The island → notch morph, in three overlapping-free phases (reversed for notch → island):
    // slide up to the screen edge, then square off the top corners, then flare the shoulders. The GPU
    // blur's clip is a single rounded rectangle; squaring the corners only once the shape touches the
    // edge lets that clip follow it exactly (its square top hangs above the window, out of sight).
    private static double MorphLower(double t) => Math.Max(0, 1 - t / 0.4);
    private static double MorphSquare(double t) => Math.Clamp((t - 0.4) / 0.3, 0, 1);
    private static double MorphFlare(double t) => Math.Clamp((t - 0.7) / 0.3, 0, 1);
    private double SpeedFactor => Math.Clamp(_settings.AnimationSpeed, 0.25, 4);
    private double Scale => Math.Clamp(_settings.IslandScale, 0.5, 2);
    private double Roundness => Math.Clamp(_settings.CornerRoundness, 0, 1);

    // ---------------------------------------------------------------- settings

    private void ApplySettings()
    {
        if (!_settings.ClockDefaultsV2) { _settings.ClockDefaultsV2 = true; _settings.ClockLook = ClockLook.Outline; _settings.ClockFont = "Bahnschrift Light"; _settings.Save(); }
        _clipHistory.KeepHours = _settings.ClipboardKeepHours;
        _clipHistory.PurgeExpired();
        // Scaling stiffness by speed² and damping by speed keeps the same curve shape, just faster.
        var stiffness = BaseStiffness * SpeedFactor * SpeedFactor;
        var dampingRatio = 1.0 - 0.55 * Math.Clamp(_settings.Bounciness, 0, 1);
        var damping = 2 * dampingRatio * Math.Sqrt(stiffness);
        foreach (var spring in new[] { _width, _height, _radius })
        {
            spring.Stiffness = stiffness;
            spring.Damping = damping;
        }
        // The shape morph never bounces (critically damped): past either end it would just clamp.
        _notch.Stiffness = stiffness;
        _notch.Damping = 2 * Math.Sqrt(stiffness);
        _notch.Target = IsNotch ? 1 : 0;
        if (!IsLoaded || IslandHidden) _notch.Snap(); // nothing on screen to morph

        _hoverTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, _settings.HoverDelayMs));
        _volumeKeys.Enabled = _settings.HideVolumeFlyout;
        ApplyMusicSettings();
        ApplyPetSettings();
        UpdateShortcuts();
        if (IsLoaded) BuildHomeGlance();
        _shake.Sensitivity = _settings.ShakeSensitivity;
        _shake.Enabled = _settings.MagicShake;

        Root.LayoutTransform = Math.Abs(Scale - 1) < 0.001 ? Transform.Identity : new ScaleTransform(Scale, Scale);
        Width = BaseWidth * Scale;
        Reposition(); // the width just changed (scale, DPI): keep the island centred on its screen
        UpdateWindowHeight();
        FontFamily = new FontFamily($"{_settings.FontFamily}, Segoe UI Emoji, Segoe UI");

        UpdateViewMargins();

        if (_settings.AdaptiveBackground) { if (IsLoaded) _background.Start(); }
        else _background.Stop();

        if (!_settings.DeviceAlerts) _devices.Stop();
        else if (IsLoaded) _devices.Start();
        if (!_settings.FocusAlerts) _focus.Stop();
        else if (IsLoaded) _focus.Start();
        if (!_settings.PrivacyIndicator) _privacy.Stop();
        else if (IsLoaded) _privacy.Start();
        if (IsLoaded) UpdatePrivacyIndicators();
        UpdateWeatherService();
        UpdateNotificationAndCalendarServices();
        _pageNavKey = null; // navigation style may have changed
        if (IsLoaded) BuildPageNav();
        UpdateToggleHotkey();
        _keyboard.LockKeysEnabled = _settings.LockKeyAlerts;
        _keyboard.PasteEnabled = _settings.PasteAlerts;
        _keyboard.Update();
        _clipboard.Enabled = _settings.CopyAlerts || _settings.ClipboardHistoryEnabled;
        _clipboard.ReadText = _settings.ClipboardPreview;
        _clipboard.Update();

        BuildQuickApps();
        UpdateClock();
        UpdateEqualizer(); // real waveform setting
        _alarms.Reschedule();
        if (_settings.StatusAlerts) { if (IsLoaded) _status.Start(); }
        else _status.Dispose();
        if (IsLoaded) UpdateWinUiBehind(); // material / engine may have changed
        ApplyTheme();
        UpdateWallpaperMute();
        UpdateMotionArtwork(_media.Current);
        if (IsLoaded) UpdateSecondActivity(); // ActivityChrome / ShowSecondActivity

        Reposition();
        if (IsLoaded) Render();
        ApplyGeometry();
    }

    // ---------------------------------------------------------------- window setup

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var style = NativeMethods.GetExStyle(hwnd);
        style |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
        style &= ~NativeMethods.WS_EX_APPWINDOW;
        NativeMethods.SetExStyle(hwnd, style);
        // Hardware rendering measured ~40% cheaper in CPU than software for this window's animations.
        if (HwndSource.FromHwnd(hwnd) is { } source)
        {
            source.AddHook(WndProc);
            _keyboard.Attach(source);
            _assistHotkey.Attach(source);
            _assistHotkey.Pressed += OnAssistHotkey;
            _pasteHotkey.Attach(source);
            _pasteHotkey.Pressed += OnPasteHotkey;
            _clipboard.Attach(source);
            _toggleHotkey.Attach(source);
            UpdateToggleHotkey();
            UpdateShortcuts(); // registers Clara / paste + raw-input fallbacks when another app owns them
        }
    }

    // Instance hook: empty chrome around the pill must not eat clicks (layered alpha alone is not enough —
    // shadows/soft edges leave A>0 that Win32 hits while WPF has nothing interactive).
    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_MOUSEACTIVATE)
        {
            handled = true;
            return new IntPtr(NativeMethods.MA_NOACTIVATE);
        }

        // Belt-and-suspenders with HitTestTick's WS_EX_TRANSPARENT: empty chrome must not eat clicks.
        if (msg == NativeMethods.WM_NCHITTEST && !_passThrough && !IslandHidden)
        {
            var sx = (short)(lParam.ToInt64() & 0xFFFF);
            var sy = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
            if (!OverInteractiveChrome(sx, sy))
            {
                handled = true;
                return new IntPtr(NativeMethods.HTTRANSPARENT);
            }
        }

        return IntPtr.Zero;
    }

    /// <summary>True when the screen point is over something the user can click: pill, bubbles, pet, tray.</summary>
    private bool OverInteractiveChrome(int sx, int sy)
    {
        if (!IsLoaded || PresentationSource.FromVisual(Root) is null) return false;
        // Screen-space AABB from PointToScreen (respects LayoutTransform / DPI). Avoid PointFromScreen
        // local maths that can disagree with the painted pill and leave a false "over chrome" band.
        var w = _width.Value;
        var h = _height.Value;
        if (w > 1 && h > 1)
        {
            var x = (BaseWidth - w) / 2;
            var topLeft = Root.PointToScreen(new Point(x, PillTop));
            var bottomRight = Root.PointToScreen(new Point(x + w, PillTop + h));
            const double slop = 2;
            if (sx >= topLeft.X - slop && sx <= bottomRight.X + slop
                && sy >= topLeft.Y - slop && sy <= bottomRight.Y + slop)
                return true;
        }
        return OverIslandParts(sx, sy);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        StartupMark("loaded");
        KeepOnTop(force: true);
        UpdateWinUiBehind();
        Reposition();
        ApplyTheme();
        UpdateClock();
        _clockTimer.Start();
        _hitTestTimer.Start(); // empty-chrome click-through (must poll; see HitTestTick)
        SetEqualizerRunning(false);
        Render();

        // What the island shows straight away (volume / battery alerts, wallpaper theme, glass).
        _volume.Start();
        SyncMediaVolumeUi(_volume.Level, _volume.Muted);
        _battery.Start();
        _wallpaper.Start();
        _alarms.Start();
        if (_settings.AdaptiveBackground) _background.Start();
        BuildShelf();
        BuildNotificationList();
        BuildCalendar();
        UpdatePageVisibility();
        StartupMark("core services + first render");
        _ = StartSecondaryServicesAsync();
#if DEBUG
        if (Environment.GetEnvironmentVariable("DISLAND_SNAPSHOT") is { Length: > 0 } snapshotPath)
            _ = SaveSnapshotAsync(snapshotPath);
        if (Environment.GetEnvironmentVariable("DISLAND_ANIM_FRAMES") is { Length: > 0 } framesFolder)
            _ = RecordAnimationFramesAsync(framesFolder);
        if (Environment.GetEnvironmentVariable("DISLAND_MOTION_TEST") is { Length: > 0 } motionTest)
        {
            // Debug aid: "artist|album|output.txt" → look up motion artwork and report the result.
            var parts = motionTest.Split('|');
            _ = Task.Run(async () =>
            {
                string result;
                try
                {
                    using var motion = new MotionArtworkService();
                    var sw = Stopwatch.StartNew();
                    var file = await motion.GetAsync(parts[0], parts[1], "", CancellationToken.None);
                    result = file is null ? $"none ({sw.ElapsedMilliseconds} ms)"
                        : $"{file} {new System.IO.FileInfo(file).Length / 1024} KB ({sw.ElapsedMilliseconds} ms)";
                }
                catch (Exception ex)
                {
                    result = ex.ToString();
                }
                System.IO.File.WriteAllText(parts[2], result);
            });
        }
        if (Environment.GetEnvironmentVariable("DISLAND_MOTION_PLAY") is { Length: > 0 } motionFile)
        {
            // Debug aid: play a cached motion-art file in the expanded island's banner.
            _leavePoll.Tick += (_, _) => _msOutside = 0;
            _debugForceBanner = true;
            SetExpanded(true);
            MotionBanner.Source = new Uri(motionFile);
            MotionBanner.Play();
        }
        if (Environment.GetEnvironmentVariable("DISLAND_PET_SWITCH") is { Length: > 0 } petSwitch)
        {
            // Debug aid: "Dog,Wolf" switches the pet through those species a second after start (tests rebuilding).
            _ = Dispatcher.InvokeAsync(async () =>
            {
                await Task.Delay(1000);
                foreach (var name in petSwitch.Split(','))
                    if (Enum.TryParse<PetKind>(name, true, out var kind)) { _pet.Kind = kind; await Task.Delay(400); }
            });
        }
        if (Environment.GetEnvironmentVariable("DISLAND_ACTIVITIES") is { Length: > 0 } activities)
        {
            // Debug aid: "timer,stopwatch" starts those activities (to see the second-activity bubble).
            if (activities.Contains("timer")) _timer.Start(TimeSpan.FromMinutes(5));
            if (activities.Contains("stopwatch")) _stopwatch.Start();
        }
        if (Environment.GetEnvironmentVariable("DISLAND_ICS") is { Length: > 0 } ics)
        {
            // Debug aid: use this iCal link for this run only (in memory, never saved by this hook).
            _settings.CalendarIcsUrls = new List<string> { ics };
            UpdateNotificationAndCalendarServices();
        }
        if (Environment.GetEnvironmentVariable("DISLAND_NAV") is { Length: > 0 } nav
            && Enum.TryParse<PageNavigation>(nav, true, out var navigation))
        {
            // Debug aid: navigation style for this run only (not saved).
            _settings.PageNavigation = navigation;
            _pageNavKey = null;
        }
        if (Environment.GetEnvironmentVariable("DISLAND_EXPAND") is { Length: > 0 } expand)
        {
            // Debug aid: open the island and keep it open (for snapshots of the expanded view);
            // a page name ("Apps") opens that page.
            _leavePoll.Tick += (_, _) => _msOutside = 0;
            SetExpanded(true);
            if (Enum.TryParse<ExpandedPage>(expand, true, out var page)) ShowPage(page, animate: false);
            if (Environment.GetEnvironmentVariable("DISLAND_ASSIST_DEMO") == "1") _assistant.DebugDemo();
            if (Environment.GetEnvironmentVariable("DISLAND_LYRICS_DEMO") == "1")
            {
                _lyricsPanel.DebugDemo();
                var demo = LyricsPanel.DemoLines();
                _lyricLines = demo;
                _lyricsInline.SetState(LyricsState.Ready, demo);
                _lyricsOpen = true;
                UpdateLyricsUi();
                _lyricsInline.Update(TimeSpan.FromSeconds(16));
            }
        }
#if DEBUG
        if (Environment.GetEnvironmentVariable("DISLAND_LENS_DUMP") is { Length: > 0 } lensPng)
        {
            // Debug aid: after 5 s write the lens ring composited over the captured screen to a PNG, plus a log line.
            _ = Task.Delay(5000).ContinueWith(_ => Dispatcher.Invoke(() =>
            {
                var info = _gpuBlur is null ? "no gpu backdrop" : _gpuBlur.LensDebug(lensPng);
                System.IO.File.WriteAllText(lensPng + ".txt", info + $" lensFailed={_lensFailed}");
            }));
        }
#endif
        if (Environment.GetEnvironmentVariable("DISLAND_DEVICE") is { Length: > 0 } deviceName)
        {
            // Debug aid: "name" or "-name" fakes a device connecting / disconnecting after 1 s.
            _ = Task.Delay(1000).ContinueWith(_ => OnDeviceChanged(new DeviceEvent(deviceName.TrimStart('-'),
                    DeviceKind.Headphones, !deviceName.StartsWith('-'))),
                TaskScheduler.FromCurrentSynchronizationContext());
        }
        if (Environment.GetEnvironmentVariable("DISLAND_BENCH") is { Length: > 0 })
        {
            // Debug aid: expand/collapse continuously so animation cost can be measured.
            var bench = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            bench.Tick += (_, _) => SetExpanded(!_state.IsExpanded);
            _leavePoll.Tick += (_, _) => _msOutside = 0; // don't auto-collapse during the benchmark
            bench.Start();
        }
        if (Environment.GetEnvironmentVariable("DISLAND_STATS") is { Length: > 0 } statsPath)
        {
            // Debug aid: managed heap numbers after startup settles.
            _ = Task.Delay(10000).ContinueWith(_ =>
            {
                var before = GC.GetTotalMemory(false);
                var after = GC.GetTotalMemory(true);
                var info = GC.GetGCMemoryInfo();
                System.IO.File.WriteAllText(statsPath,
                    $"managed before GC {before / 1048576.0:N1} MB, after full GC {after / 1048576.0:N1} MB, " +
                    $"GC committed {info.TotalCommittedBytes / 1048576.0:N1} MB, gen0/1/2 collections " +
                    $"{GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}");
            }, TaskScheduler.Default);
        }
#endif
        StartupMark("before media");
        await _media.StartAsync();
        StartupMark("media started");
        InitUpdates();
    }

    // ---------------------------------------------------------------- updates

    private void InitUpdates()
    {
        if (App.Updates is not { } updates) return;

        // "D-Island updated" in the island and the What's New window, once, on the first start after an
        // update (automatic, or a newer installer run by hand; not on a fresh install).
        var current = UpdateService.CurrentVersion;
        var updatedFrom = Version.TryParse(_settings.LastRunVersion, out var last) && last < current ? last : null;
#if DEBUG
        // Debug aid: DISLAND_WHATSNEW=<version> shows it as if updated from that version.
        if (Version.TryParse(Environment.GetEnvironmentVariable("DISLAND_WHATSNEW"), out var debugFrom)) updatedFrom = debugFrom;
#endif
        if (updatedFrom is not null)
        {
            _ = ShowWhatsNewSoonAsync(updatedFrom);
            _ = Task.Delay(3000).ContinueWith(_ => ShowInfo(TransientPriority.Calendar, 300, "", "Lumen updated",
                    $"Version {current}", detailBrush: (Brush)FindResource("Green"), seconds: 5),
                TaskScheduler.FromCurrentSynchronizationContext());
        }
        if (_settings.LastRunVersion != current.ToString())
        {
            _settings.LastRunVersion = current.ToString();
            _settings.Save();
        }

        updates.ReadyToInstall += OnUpdateReady;
        updates.Available += info => ShowInfo(TransientPriority.Device, 320, "", "Update available",
            $"Version {info.Version}", detailBrush: (Brush)FindResource("Green"), seconds: 5);
        updates.Start();
    }

    private async Task ShowWhatsNewSoonAsync(Version updatedFrom)
    {
        await Task.Delay(2500); // let the island settle first
        try
        {
            (Application.Current as App)?.ShowWhatsNew(updatedFrom);
        }
        catch (Exception ex)
        {
            App.LogError(ex); // never silently: this window is the only sign an update happened
        }
    }

    /// <summary>
    /// A verified update is ready. Install at a quiet moment only: not while a timer, stopwatch or alarm is
    /// running, the island is open, or an alert is showing. The updater asks again every 10 minutes.
    /// </summary>
    private void OnUpdateReady(UpdateInfo info)
    {
        var waitingFor = _timer.IsActive ? "a timer is running"
            : _stopwatch.IsActive ? "the stopwatch is running"
            : _alarmSound is not null ? "an alarm is ringing"
            : _state.IsExpanded || _typing ? "the island is open"
            : _state.Transient is not null || _animating ? "an alert is showing"
            : null;
        if (App.Updates is { } updates && updates.WaitingFor != waitingFor)
        {
            updates.WaitingFor = waitingFor;
#if DEBUG
            if (Environment.GetEnvironmentVariable("DISLAND_UPDATE_LOG") is { Length: > 0 } log)
                System.IO.File.AppendAllText(log, $"{DateTime.Now:HH:mm:ss.fff} install {(waitingFor is null ? "now" : "waits: " + waitingFor)}\n");
#endif
        }
        if (waitingFor is not null) return; // asked again in 15 s
        ShowInfo(TransientPriority.TimerDone, 320, "", "Updating Lumen", $"to {info.Version}",
            detailBrush: (Brush)FindResource("Green"), seconds: 4);
        _ = Task.Delay(2500).ContinueWith(_ => App.Updates?.Install(), TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Debug: DISLAND_STARTUP_LOG=&lt;txt&gt; records wall time and this process's CPU time per startup phase.</summary>
    [Conditional("DEBUG")]
    private static void StartupMark(string phase)
    {
        if (Environment.GetEnvironmentVariable("DISLAND_STARTUP_LOG") is not { Length: > 0 } path) return;
        using var self = Process.GetCurrentProcess();
        System.IO.File.AppendAllText(path,
            $"{(DateTime.Now - self.StartTime).TotalMilliseconds,6:0} ms wall  {self.TotalProcessorTime.TotalMilliseconds,6:0} ms CPU  {phase}\n");
    }

    /// <summary>
    /// Everything that isn't needed for the first frame starts a moment later and one after another,
    /// so the island appears quickly instead of competing with a burst of device enumeration, COM
    /// setup, network requests and WinRT activation at startup.
    /// </summary>
    private async Task StartSecondaryServicesAsync()
    {
        await Task.Delay(1200);
        if (!IsLoaded) return;
        async Task Next(Action start, string name = "")
        {
#if DEBUG
            // Debug aid: DISLAND_SKIP=brightness,devices,… leaves services out (to measure each one's startup cost).
            if (name.Length > 0 && (Environment.GetEnvironmentVariable("DISLAND_SKIP") ?? "").Contains(name)) return;
#endif
            start();
            await Dispatcher.Yield(DispatcherPriority.Background); // let input and rendering run in between
        }
        StartupMark("secondary services: begin");
        await Next(() =>
        {
            if (_settings.PrivacyIndicator) _privacy.Start();
            UpdatePrivacyIndicators();
        }, "privacy");
        StartupMark("privacy");
        await Next(() => { if (_settings.FocusAlerts) _focus.Start(); }, "focus");
        StartupMark("focus");
        await Next(() => { if (_settings.StatusAlerts) _status.Start(); }, "status");
        StartupMark("status");
        await Next(() => { if (_settings.DeviceAlerts) _devices.Start(); }, "devices");
        StartupMark("devices");
        await Next(UpdateNotificationAndCalendarServices, "notifications");
        StartupMark("notifications + calendar");
        await Next(UpdateWeatherService, "weather");
        StartupMark("weather");
        await Next(() => _ = Task.Run(_brightness.Start), "brightness"); // WMI, on a worker thread
        await Task.Delay(3000);
        StartupMark("+3 s (async work settled)");
    }

#if DEBUG
    private bool _debugForceBanner;

    /// <summary>
    /// Debug aid: renders the island's own visual tree to a PNG. Liquid Glass excludes the window from
    /// screen capture, so ordinary screenshots can't show it.
    /// </summary>
    private async Task SaveSnapshotAsync(string path)
    {
        var delay = int.TryParse(Environment.GetEnvironmentVariable("DISLAND_SNAPSHOT_DELAY"), out var ms) ? ms : 3000;
        await Task.Delay(delay);
        SaveSnapshot(path);
    }

    /// <summary>
    /// Debug aid: DISLAND_ANIM_FRAMES=&lt;folder&gt; records the shape morph (island → notch → island) and
    /// hide → show as PNG frames every 40 ms. The shape change is in memory only (not saved).
    /// </summary>
    private async Task RecordAnimationFramesAsync(string folder)
    {
        System.IO.Directory.CreateDirectory(folder);
        await Task.Delay(3000);
        async Task Record(string name, Action start)
        {
            start();
            for (var i = 0; i < 14; i++)
            {
                SaveSnapshot(System.IO.Path.Combine(folder, $"{name}-{i:00}.png"));
                await Task.Delay(40);
            }
            await Task.Delay(800);
        }
        var original = _settings.Mode;
        var other = original == IslandMode.Notch ? IslandMode.DynamicIsland : IslandMode.Notch;
        await Record("1-morph", () => { _settings.Mode = other; ApplySettings(); });
        await Record("2-morph-back", () => { _settings.Mode = original; ApplySettings(); });
        await Record("3-hide", () => SetIslandHidden(true));
        await Record("4-show", () => SetIslandHidden(false));
    }

    private void SaveSnapshot(string path)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var bitmap = new RenderTargetBitmap((int)(Width * dpi.DpiScaleX), (int)(Height * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(Root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = System.IO.File.Create(path);
        encoder.Save(file);
    }
#endif

    private void OnClosed(object? sender, EventArgs e)
    {
        _settings.Changed -= ApplySettings;
        _wallpaperUnmuteTimer.Stop();
        ReleaseWallpaperMute(); // don't leave the wallpaper silenced after exit
        _wallpaper.Dispose();
        _background.Dispose();
        _volumeKeys.Dispose();
        _shake.Dispose();
        foreach (var (hook, _) in _pageHotkeys) hook.Dispose();
        _pageHotkeys.Clear();
        _assistHotkey.Dispose();
        _pasteHotkey.Dispose();
        _battery.Dispose();
        _devices.Dispose();
        _keyboard.Dispose();
        _focus.Dispose();
        _clipboard.Dispose();
        _privacy.Dispose();
        _weather.Dispose();
        _alarms.Dispose();
        _status.Dispose();
        _meterTimer.Stop();
        _meter.Dispose();
        _alarmSound?.Stop();
        _notifications.Dispose();
        _calendar.Dispose();
        _notes.Dispose(); // writes any unsaved typing
        _toggleHotkey.Dispose();
        _volume.Dispose();
        _brightness.Dispose();
        _media.Dispose();
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _clockTimer.Stop();
        _leavePoll.Stop();
        _progressTimer.Stop();
        if (_animating) CompositionTarget.Rendering -= OnRendering;
        _glassTimer.Stop();
        _capture.Dispose();
        _gpuBlur?.Dispose();
        _windows.Dispose();
        _motionCancel?.Cancel();
        MotionBanner.Close();
        _motionArt.Dispose();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) =>
        Dispatcher.InvokeAsync(Reposition);

    private void Reposition()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (!IsLoaded || hwnd == IntPtr.Zero)
        {
            // before the window exists: a rough placement (refined as soon as it is loaded)
            Left = (SystemParameters.PrimaryScreenWidth - Width) / 2;
            Top = _settings.TopOffset;
            return;
        }
        // Measure where the island's own centre line really is on screen (this already includes any DPI scaling), then move the
        // window so that line sits on the middle of the screen. Pure DIP maths put the pill off-centre on mixed-DPI setups.
        if (!NativeMethods.GetWindowRect(hwnd, out var rect)) return;
        var centre = Root.PointToScreen(new Point(BaseWidth / 2, 0)).X;
        var offset = centre - rect.Left;
        var area = CurrentScreen().Bounds;
        var targetLeft = (int)Math.Round(area.Left + area.Width / 2.0 - offset);
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleY;
        var targetTop = (int)Math.Round(area.Top + _settings.TopOffset * dpi);
        if (targetLeft == rect.Left && targetTop == rect.Top) return;
        NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, targetLeft, targetTop, 0, 0, NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
    }

    // ---------------------------------------------------------------- rendering

    private FrameworkElement? _barHiddenView;

    private void Render()
    {
        // Hidden (shortcut / tray): skip layout and animation entirely; catch up when shown.
        if (IslandHidden) return;
        FrameworkElement view;
        double width, height, radius;

        if (_state.IsExpanded)
        {
            UpdateExpandedSections();
            view = ExpandedView;
            width = ExpandedWidth;
            height = MeasureExpandedHeight();
            radius = IsNotch ? NotchExpandedRadius : IslandExpandedRadius;
        }
        else
        {
            view = ViewFor(_state.CurrentView);
            width = view.Width;
            height = view.Height;
            radius = IsNotch ? Math.Min(NotchCompactRadius, height / 2) : height / 2;
            if (BarIsIdle)
            {
                // Bar mode at rest: just a thin glass line
                width = BarWidth;
                height = BarHeight;
                radius = BarHeight / 2;
            }
        }
        // the resting view (clock, or music playing quietly) hides inside the thin line; clear any running fade
        // first, or it would hold the old value
        if (_barHiddenView is not null && (_barHiddenView != view || !BarIsIdle))
        {
            _barHiddenView.BeginAnimation(OpacityProperty, null);
            _barHiddenView.Opacity = 1;
            _barHiddenView = null;
        }
        if (BarIsIdle && !_state.IsExpanded)
        {
            view.BeginAnimation(OpacityProperty, null);
            view.Opacity = 0;
            _barHiddenView = view;
        }
        else if (view == ClockView && Math.Abs(ClockView.Opacity - 1) > 0.01)
        {
            ClockView.BeginAnimation(OpacityProperty, null);
            ClockView.Opacity = 1;
        }

        SwitchTo(view);
        AnimateTo(width, height, radius * Roundness);
        // the activity rings (timer, stopwatch, music) are only drawn while the island is collapsed: refresh them now, not on
        // the next one-second tick, or a ring appears half a second after its bubble
        UpdateBubbleRings();
    }

    private FrameworkElement ViewFor(IslandView view) => view switch
    {
        IslandView.Media => MediaView,
        IslandView.Timer => TimerView,
        IslandView.Stopwatch => StopwatchView,
        IslandView.Volume or IslandView.Brightness => OsdView,
        IslandView.Battery => BatteryView,
        IslandView.TimerDone => TimerDoneView,
        IslandView.Info => InfoView,
        IslandView.Notification => NotificationView,
        _ => ClockView,
    };

    private void UpdateExpandedSections()
    {
        var media = _media.Current;
        MediaSection.Visibility = media is not null ? Visibility.Visible : Visibility.Collapsed;
        if (!AvailablePages().Contains(_page)) ShowPage(ExpandedPage.Home, animate: false);
        UpdatePageVisibility();
        // Use the art we actually paint (_shownArt / online override), not only GSMTC's thumbnail —
        // browsers often have a null/icon Art while AutoAlbumArt already filled the banner.
        ArtBanner.Visibility = _page == ExpandedPage.Home && _settings.ShowArtBanner && media is not null
                               && (_shownArt is not null || media.Art is not null || _motionReady)
            ? Visibility.Visible
            : Visibility.Collapsed;
#if DEBUG
        if (_debugForceBanner) ArtBanner.Visibility = Visibility.Visible;
#endif
        ClockSection.Visibility = media is null ? Visibility.Visible : Visibility.Collapsed;
        ProgressRow.Visibility = media is { Duration.Ticks: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        ApplyClockMode();
        if (_stopwatch.IsActive) StopwatchTextLarge.Text = StopwatchService.Format(_stopwatch.Elapsed, tenths: true);
        UpdateProgress();
        UpdateNextUp();
    }

    // ---------------------------------------------------------------- expanded pages

    private enum ExpandedPage
    {
        Home,
        Notifications,
        Calendar,
        Todo,
        Notes,
        Assistant,
        Clipboard,
        Focus,
        Lyrics,
        Vitals,
        Shelf,
        Weather,
        Apps,
        Wallpaper,
    }

    private ExpandedPage _page = ExpandedPage.Home;
    private FrameworkElement? _leavingPage;
    private string? _pageNavKey;
    private int _wheelDelta;
    private long _lastWheelEvent;
    private int _lastWheelDeltaValue;
    private double _wheelSpeed;
    private long _lastWheelFlip;
    private bool _wheelGestureScrolled;
    private bool _wheelGestureFlipped;
    private double _wheelPeak;
    private bool _wheelMomentumFaded;

    private List<ExpandedPage> AvailablePages()
    {
        var pages = new List<ExpandedPage> { ExpandedPage.Home };
        if (_settings.LyricsPageEnabled) pages.Add(ExpandedPage.Lyrics);
        if (_settings.AssistantEnabled) pages.Add(ExpandedPage.Assistant);
        if (_settings.ClipboardPageEnabled) pages.Add(ExpandedPage.Clipboard);
        if (_settings.FocusEnabled) pages.Add(ExpandedPage.Focus);
        if (_settings.VitalsEnabled) pages.Add(ExpandedPage.Vitals);
        if (_settings.NotificationsEnabled) pages.Add(ExpandedPage.Notifications);
        if (_settings.CalendarEnabled) pages.Add(ExpandedPage.Calendar);
        if (_settings.TodoEnabled) pages.Add(ExpandedPage.Todo);
        if (_settings.NotesEnabled) pages.Add(ExpandedPage.Notes);
        if (_settings.ShelfEnabled) pages.Add(ExpandedPage.Shelf);
        if (_settings.WeatherEnabled) pages.Add(ExpandedPage.Weather);
        pages.Add(ExpandedPage.Apps);
        // The user's own order (Settings > Pages); Home always stays first.
        var order = _settings.PageOrder;
        if (order.Count > 0)
            pages = new List<ExpandedPage> { ExpandedPage.Home }
                .Concat(pages.Skip(1).OrderBy(p => { var i = order.IndexOf(p.ToString()); return i < 0 ? int.MaxValue : i; }))
                .ToList();
        // (the Wallpaper page was removed on purpose: it isn't wanted in this fork)
        return pages;
    }

    private FrameworkElement PageElement(ExpandedPage page) => page switch
    {
        ExpandedPage.Notifications => NotificationsPage,
        ExpandedPage.Calendar => CalendarPage,
        ExpandedPage.Todo => TodoPage,
        ExpandedPage.Notes => NotesPage,
        ExpandedPage.Assistant => AssistantPage,
        ExpandedPage.Clipboard => ClipboardPage,
        ExpandedPage.Focus => FocusPage,
        ExpandedPage.Lyrics => LyricsPage,
        ExpandedPage.Vitals => VitalsPage,
        ExpandedPage.Shelf => ShelfPage,
        ExpandedPage.Weather => WeatherPage,
        ExpandedPage.Apps => AppsPage,
        ExpandedPage.Wallpaper => WallpaperPage,
        _ => HomePage,
    };

    private static string PageGlyph(ExpandedPage page) => page switch
    {
        ExpandedPage.Notifications => "",
        ExpandedPage.Calendar => "",
        ExpandedPage.Todo => "", // checklist
        ExpandedPage.Notes => "", // quick note
        ExpandedPage.Assistant => "", // chat
        ExpandedPage.Clipboard => "", // paste
        ExpandedPage.Focus => "", // stopwatch
        ExpandedPage.Lyrics => "", // music note
        ExpandedPage.Vitals => "", // diagnostics
        ExpandedPage.Shelf => "",
        ExpandedPage.Weather => "",
        ExpandedPage.Apps => "",
        ExpandedPage.Wallpaper => "",
        _ => "",
    };

    private static string PageTitle(ExpandedPage page) => page switch
    {
        ExpandedPage.Notifications => "Notifications",
        ExpandedPage.Calendar => "Calendar",
        ExpandedPage.Todo => "To-Do",
        ExpandedPage.Notes => "Notes",
        ExpandedPage.Assistant => "Clara",
        ExpandedPage.Clipboard => "Clipboard",
        ExpandedPage.Focus => "Focus",
        ExpandedPage.Lyrics => "Lyrics",
        ExpandedPage.Vitals => "System",
        ExpandedPage.Shelf => "Shelf",
        ExpandedPage.Weather => "Weather",
        ExpandedPage.Apps => "Apps",
        ExpandedPage.Wallpaper => "Wallpaper",
        _ => "Home",
    };

    /// <summary>Only the current page (and one sliding out) is visible; the rest are collapsed.</summary>
    private void UpdatePageVisibility()
    {
        foreach (var page in Enum.GetValues<ExpandedPage>())
        {
            var element = PageElement(page);
            element.Visibility = page == _page || element == _leavingPage ? Visibility.Visible : Visibility.Collapsed;
        }
        BuildPageNav();
        if (_page == ExpandedPage.Lyrics) MusicTick();
    }

    /// <summary>Tabs (labels) or dots, per the setting. Buttons are rebuilt only when the page list changes; moving
    /// between pages just restyles them, so the dock-style hover effect keeps its state.</summary>
    private void BuildPageNav()
    {
        var pages = AvailablePages();
        var dots = _settings.PageNavigation == PageNavigation.Dots;
        var key = $"{dots}|{string.Join(',', pages)}";
        if (key != _pageNavKey)
        {
            _pageNavKey = key;
            PageTabs.Children.Clear();
            _tabs.Clear();
            // Dots sit centered; the nav row leaves room on the right for the gear, so balance it on the left.
            PageTabs.HorizontalAlignment = dots ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            PageTabs.Margin = dots ? new Thickness(34, 0, 0, 0) : new Thickness(-8, 0, 0, 0);
            PageTabs.Background = Brushes.Transparent; // the gaps between icons count as hover too
            foreach (var page in pages)
            {
                var button = new Button
                {
                    Style = (Style)FindResource("IconButton"),
                    ToolTip = PageTitle(page),
                    Tag = "NoHover", // the glass pill is the only outline; no hover circle
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    RenderTransform = new TransformGroup { Children = { new ScaleTransform(1, 1), new TranslateTransform() } },
                };
                TextBlock? glyph = null, label = null;
                Ellipse? dot = null;
                if (dots)
                {
                    dot = new Ellipse { Width = 6, Height = 6 };
                    button.Content = dot;
                }
                else
                {
                    glyph = new TextBlock { Style = (Style)FindResource("Glyph"), Text = PageGlyph(page), FontSize = 13 };
                    label = new TextBlock { Text = PageTitle(page), FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                    button.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { glyph, label } };
                }
                var target = page;
                button.Click += (_, _) => ShowPage(target, animate: true);
                if (page == ExpandedPage.Home) button.SizeChanged += (_, _) => UpdateHomeLens();
                PageTabs.Children.Add(button);
                _tabs.Add(new TabItemParts(page, button, glyph, label, dot));
            }
        }
        ApplyTabSelection();
    }

    private sealed record TabItemParts(ExpandedPage Page, Button Button, TextBlock? Glyph, TextBlock? Label, Ellipse? Dot);
    private readonly List<TabItemParts> _tabs = new();

    /// <summary>Highlights the current page's tab (and shows its label).</summary>
    private void ApplyTabSelection()
    {
        var dots = _settings.PageNavigation == PageNavigation.Dots;
        var secondary = (Brush)FindResource("Secondary");
        foreach (var tab in _tabs)
        {
            var selected = tab.Page == _page;
            tab.Button.ToolTip = selected ? null : PageTitle(tab.Page);
            tab.Button.Padding = dots ? new Thickness(5, 6, 5, 6) : new Thickness(7, 3, selected ? 9 : 7, 3);
            // the selected tab is a glass pill: light fill, thin rim lit from the top-left (same as the other buttons)
            // (drawn by TabLozenge, which glides from tab to tab; the Home lens may paint its own background on top)
            tab.Button.Background = Brushes.Transparent;
            tab.Button.BorderBrush = Brushes.Transparent;
            tab.Button.BorderThickness = new Thickness(0);
            if (tab.Dot is not null) tab.Dot.Fill = selected ? Brushes.White : new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF));
            if (tab.Glyph is not null) tab.Glyph.Foreground = selected ? Brushes.White : secondary;
            if (tab.Label is not null) tab.Label.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        }
        Dispatcher.InvokeAsync(() => { MoveTabLozenge(); UpdateHomeLens(); }, DispatcherPriority.Loaded);
    }

    private bool _lozengePlaced;
    private double _lozX, _lozW, _lozVx, _lozVw, _lozTargetX, _lozTargetW, _lozTop;
    private bool _lozSpringRunning;
    private DateTime _lozLast;

    private void StartLozengeSpring()
    {
        if (_lozSpringRunning) return;
        _lozSpringRunning = true;
        _lozLast = DateTime.UtcNow;
        CompositionTarget.Rendering += LozengeFrame;
    }

    private void LozengeFrame(object? sender, EventArgs e)
    {
        var now = DateTime.UtcNow;
        var dt = Math.Clamp((now - _lozLast).TotalSeconds, 0.001, 0.04);
        _lozLast = now;
        const double stiffness = 320, damping = 19; // damping ratio about 0.53: one clear overshoot, then settles
        const int steps = 4;
        var h = dt / steps;
        for (var i = 0; i < steps; i++)
        {
            _lozVx += (stiffness * (_lozTargetX - _lozX) - damping * _lozVx) * h;
            _lozX += _lozVx * h;
            _lozVw += (stiffness * (_lozTargetW - _lozW) - damping * _lozVw) * h;
            _lozW += _lozVw * h;
        }
        var done = Math.Abs(_lozTargetX - _lozX) < 0.05 && Math.Abs(_lozVx) < 0.6 && Math.Abs(_lozTargetW - _lozW) < 0.05 && Math.Abs(_lozVw) < 0.6;
        if (done) { _lozX = _lozTargetX; _lozW = _lozTargetW; }
        TabLozenge.Margin = new Thickness(_lozX, _lozTop, 0, 0);
        TabLozenge.Width = Math.Max(10, _lozW);
        if (_lensBrush is not null) SetLensViewbox(_lozX, _lozTop, Math.Max(10, _lozW), TabLozenge.Height);
        if (done)
        {
            CompositionTarget.Rendering -= LozengeFrame;
            _lozSpringRunning = false;
        }
    }

    /// <summary>Glides the glass pill to the selected tab with a soft spring; the first placement is instant.</summary>
    private void MoveTabLozenge()
    {
        var tab = _tabs.FirstOrDefault(t => t.Page == _page);
        if (tab is null || _settings.PageNavigation == PageNavigation.Dots || !tab.Button.IsLoaded || tab.Button.ActualWidth < 4)
        {
            TabLozenge.Visibility = Visibility.Collapsed;
            _lozengePlaced = false;
            return;
        }
        PageNav.UpdateLayout(); // label visibility changed the tab widths: measure the settled layout
        // Layout position only: the dock-style hover magnification moves/scales the buttons' render transforms.
        double x = PageTabs.Margin.Left;
        foreach (var t in _tabs)
        {
            if (t == tab) break;
            x += t.Button.ActualWidth + t.Button.Margin.Left + t.Button.Margin.Right;
        }
        x += tab.Button.Margin.Left;
        double w = tab.Button.ActualWidth, h = tab.Button.ActualHeight;
        var margin = new Thickness(x, Math.Max(0, (PageNav.ActualHeight - h) / 2), 0, 0);
        TabLozenge.Visibility = Visibility.Visible;
        TabLozenge.CornerRadius = new CornerRadius(h / 2);
        TabLozenge.Height = h;
        if (!_lozengePlaced || !_state.IsExpanded)
        {
            TabLozenge.BeginAnimation(FrameworkElement.MarginProperty, null);
            TabLozenge.BeginAnimation(FrameworkElement.WidthProperty, null);
            TabLozenge.Margin = margin;
            TabLozenge.Width = w;
            _lozX = _lozTargetX = margin.Left;
            _lozW = _lozTargetW = w;
            _lozVx = _lozVw = 0;
            _lozTop = margin.Top;
            _lozengePlaced = true;
            return;
        }
        // Real spring physics: the pill accelerates toward the new tab, so a long jump (Home to the last page) builds
        // speed, overshoots a little further, and settles back with a bounce; a short hop barely wobbles.
        TabLozenge.BeginAnimation(FrameworkElement.MarginProperty, null);
        TabLozenge.BeginAnimation(FrameworkElement.WidthProperty, null);
        _lozTargetX = margin.Left;
        _lozTargetW = w;
        _lozTop = margin.Top;
        StartLozengeSpring();
    }

    /// <summary>
    /// The Home tab sits right over the album-art banner, so it acts as a small glass bead: what is under it is shown
    /// magnified, which reads as the art being bent by the glass. Only while the banner is there; otherwise it stays plain glass.
    /// </summary>
    private VisualBrush? _lensBrush;
    private double _lensDx, _lensDy;

    private void UpdateHomeLens()
    {
        var active = _page == ExpandedPage.Home && _settings.PageNavigation != PageNavigation.Dots
                     && ArtBanner.Visibility == Visibility.Visible && ArtBanner.IsLoaded && TabLozenge.Visibility == Visibility.Visible;
        if (!active)
        {
            if (_lensBrush is not null || TabLozenge.Background is VisualBrush) { TabLozenge.Background = (Brush)FindResource("GlassFill"); TabLozenge.Child = null; }
            _lensBrush = null;
            return;
        }
        try
        {
            var origin = PageNav.TranslatePoint(new Point(0, 0), ArtBanner);
            _lensDx = origin.X;
            _lensDy = origin.Y;
            // painted inside the glass pill itself, so its edge and the bead can never disagree
            _lensBrush = new VisualBrush(ArtBanner) { Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.Absolute, Opacity = 1 };
            SetLensViewbox(TabLozenge.Margin.Left, TabLozenge.Margin.Top, TabLozenge.Width, TabLozenge.Height);
            TabLozenge.Background = _lensBrush;
            // a curved-glass highlight over the magnified art, so the bead reads as a lens even over dark or flat art
            TabLozenge.Child = new Border
            {
                CornerRadius = TabLozenge.CornerRadius, IsHitTestVisible = false,
                Background = new RadialGradientBrush(Color.FromArgb(0x48, 255, 255, 255), Color.FromArgb(0x00, 255, 255, 255)) { GradientOrigin = new Point(0.25, 0.2), Center = new Point(0.3, 0.3), RadiusX = 0.75, RadiusY = 1.1 },
            };
        }
        catch (InvalidOperationException) { /* not in the same visual tree yet; the next layout retries */ }
    }

    /// <summary>What the bead shows: the art under the pill, magnified; follows the pill while it springs.</summary>
    private void SetLensViewbox(double x, double y, double w, double h)
    {
        if (_lensBrush is null || w < 4 || h < 4) return;
        const double zoom = 2.6; // a strong magnification, so the art visibly bends inside the glass bead
        var cx = x + w / 2 + _lensDx;
        var cy = y + h / 2 + _lensDy;
        _lensBrush.Viewbox = new Rect(cx - w / zoom / 2, cy - h / zoom / 2, w / zoom, h / zoom);
    }

    /// <summary>Switches page, sliding in the direction of travel; the island resizes to the new page.</summary>
    private void ShowPage(ExpandedPage page, bool animate)
    {
        if (page == _page) return;
        EndTyping(restoreFocus: true); // the text box being typed in is leaving the screen
        var pages = AvailablePages();
        var direction = pages.IndexOf(page) >= pages.IndexOf(_page) ? 1 : -1;
        var from = PageElement(_page);
        var to = PageElement(page);
        _page = page;

        // A page still sliding out from an earlier switch is dropped at once.
        if (_leavingPage is { } stale && stale != to) FinishLeaving(stale);
        _leavingPage = null;

        to.Margin = new Thickness(0);
        to.IsHitTestVisible = true;
        if (animate && _state.IsExpanded)
        {
            // The outgoing page keeps drawing but takes no layout space (negative bottom margin), so
            // the island sizes to the incoming page while both are on screen.
            _leavingPage = from;
            from.Margin = new Thickness(0, 0, 0, -from.ActualHeight);
            from.IsHitTestVisible = false;
            SlidePage(from, 0, -36 * direction, 1, 0, 140, () =>
            {
                if (_leavingPage == from) FinishLeaving(from);
            });
            SlidePage(to, 36 * direction, 0, 0, 1, 220, null);
        }
        else
        {
            FinishLeaving(from);
            to.Opacity = 1;
            to.RenderTransform = Transform.Identity;
        }

        SuspendTextShadow();
        UpdateWallpaperThumb();
        UpdateMotionPlayback();
        if (_state.IsExpanded) Render(); // new height and banner
        else UpdatePageVisibility();
    }

    private void FinishLeaving(FrameworkElement page)
    {
        if (page == _leavingPage) _leavingPage = null;
        page.BeginAnimation(OpacityProperty, null);
        page.Opacity = 1;
        page.RenderTransform = Transform.Identity;
        page.Margin = new Thickness(0);
        if (page != PageElement(_page)) page.Visibility = Visibility.Collapsed;
    }

    private void SlidePage(FrameworkElement page, double fromX, double toX, double fromOpacity, double toOpacity,
        double ms, Action? completed)
    {
        var time = TimeSpan.FromMilliseconds(ms / SpeedFactor);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var slide = new TranslateTransform(fromX, 0);
        page.RenderTransform = slide;
        var move = new DoubleAnimation(fromX, toX, time) { EasingFunction = ease };
        var fade = new DoubleAnimation(fromOpacity, toOpacity, time) { EasingFunction = ease };
        Timeline.SetDesiredFrameRate(move, FrameRateCap);
        Timeline.SetDesiredFrameRate(fade, FrameRateCap);
        if (completed is not null) fade.Completed += (_, _) => completed();
        slide.BeginAnimation(TranslateTransform.XProperty, move);
        page.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>
    /// Mouse wheel / touchpad over the expanded island flips pages, unless the list under the cursor
    /// can still scroll that way (then it scrolls).
    /// <list type="bullet">
    /// <item>A gesture that scrolled a list never falls through into a flip when the list reaches its
    /// end; scrolling again (after a short pause) flips.</item>
    /// <item>Mouse wheel (whole notches): one page per notch.</item>
    /// <item>Touchpad (small deltas): one page per swipe. A new swipe is told apart from the previous
    /// swipe's momentum by a pause, a change of direction, or a jump in speed after the momentum has
    /// faded (momentum only decays), so quick successive swipes each flip, and one swipe flips once.</item>
    /// </list>
    /// (The first version allowed one flip per 400 ms stream of events, so quick flicks, and swipes
    /// started during momentum, merged into one gesture and "stopped switching".)
    /// </summary>
    private void OnRootPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_state.IsExpanded) return;
        var now = Environment.TickCount64;
        var delta = e.Delta;
        var mouse = delta % Mouse.MouseWheelDeltaForOneLine == 0;
        var gap = now - _lastWheelEvent;
        var speed = Math.Abs(delta);
        // A touchpad swipe ramps up fast at its start (8 → 30 → 60 → 90…); only once its momentum has
        // clearly faded (below 40% of the swipe's peak) can a speed-up mean a new swipe. Without that
        // check the ramp itself read as a second swipe and one swipe flipped two pages.
        var freshSwipe = !mouse && _wheelMomentumFaded && speed >= 30 && speed >= 2 * _wheelSpeed
                         && now - _lastWheelFlip > 250;
        var newGesture = gap > (mouse ? 300 : 220)
                         || Math.Sign(delta) != Math.Sign(_lastWheelDeltaValue)
                         || freshSwipe;
        _wheelSpeed = newGesture ? speed : 0.7 * _wheelSpeed + 0.3 * speed;
        _lastWheelEvent = now;
        _lastWheelDeltaValue = delta;
        if (newGesture)
        {
            _wheelGestureScrolled = false;
            _wheelGestureFlipped = false;
            _wheelDelta = 0;
            _wheelPeak = speed;
            _wheelMomentumFaded = false;
        }
        else
        {
            _wheelPeak = Math.Max(_wheelPeak, speed);
            if (_wheelSpeed < 0.4 * _wheelPeak) _wheelMomentumFaded = true;
        }

        for (var d = e.OriginalSource as DependencyObject; d is not null && d != Root; d = ParentOf(d))
        {
            if (d is FrameworkElement { Tag: "WheelOwner" }) return; // e.g. the alarm time: the wheel changes the value, not the page
            if (d is ScrollViewer { ScrollableHeight: > 0 } scroller
                && (delta < 0 ? scroller.VerticalOffset < scroller.ScrollableHeight - 0.5 : scroller.VerticalOffset > 0.5))
            {
                _wheelGestureScrolled = true; // reaching the end mid-gesture won't flip
                return; // let it scroll
            }
        }

        e.Handled = true;
        if (_wheelGestureScrolled) return;
        if (!mouse && _wheelGestureFlipped) return;      // touchpad: one page per swipe
        if (mouse && now - _lastWheelFlip < 100) return; // mouse: one page per notch, ignoring double-reported notches

        _wheelDelta += delta;
        if (Math.Abs(_wheelDelta) < Mouse.MouseWheelDeltaForOneLine) return;
        var step = _wheelDelta < 0 ? 1 : -1;
        _wheelDelta = 0;

        var pages = AvailablePages();
        if (pages.Count < 2) return;
        var current = pages.IndexOf(_page);
        var index = current < 0 ? 0 : ((current + step) % pages.Count + pages.Count) % pages.Count; // loops around
        _wheelGestureFlipped = true;
        _lastWheelFlip = now;
        ShowPage(pages[index], animate: true);
    }

    /// <summary>Visual parent; text inlines (Run, Span) aren't visuals, so they step up the logical tree.</summary>
    private static DependencyObject? ParentOf(DependencyObject d) =>
        d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);

    private double MeasureExpandedHeight()
    {
        // Content changed deep inside a page (e.g. forecast rows added) only invalidates that panel;
        // its ancestors keep a cached size until the next layout pass. Run it now, then measure.
        ExpandedView.UpdateLayout();
        ExpandedView.Measure(new Size(ExpandedWidth, double.PositiveInfinity));
        // Clara grows/shrinks with the chat (scroll caps long threads). No height floor — that left a hollow pill.
        return ExpandedView.DesiredSize.Height - PillTop;
    }

    private void SwitchTo(FrameworkElement target)
    {
        if (target == _currentView) return;
        var time = 1 / SpeedFactor;

        if (_currentView is { } previous)
        {
            previous.IsHitTestVisible = false;
            AnimateView(previous, opacity: 0, fromScale: null, toScale: 0.96, durationMs: 100 * time, delayMs: 0);
        }

        // The text shadow lives on the visible view only (an effect costs per pixel of its element),
        // and is dropped while views fade/scale: it can't be seen in motion, and re-blurring every
        // frame measured about a third of the animation cost. It returns once things settle.
        SetTextShadow(null);
        _currentView = target;
        SuspendTextShadow();
        target.IsHitTestVisible = true;
        UpdateEqualizer();
        AnimateView(target, opacity: 1, fromScale: 0.94, toScale: 1, durationMs: 200 * time, delayMs: 35 * time);
        UpdateIdleWeatherBubble();
        UpdateMediaBubbles();
    }

    private void AnimateView(FrameworkElement view, double opacity, double? fromScale, double toScale,
        double durationMs, double delayMs)
    {
        var duration = TimeSpan.FromMilliseconds(durationMs);
        var begin = TimeSpan.FromMilliseconds(delayMs);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        var fade = new DoubleAnimation(opacity, duration) { BeginTime = begin, EasingFunction = ease };
        var scale = new DoubleAnimation(toScale, duration) { BeginTime = begin, EasingFunction = ease };
        if (fromScale is { } from) scale.From = from;
        Timeline.SetDesiredFrameRate(fade, FrameRateCap); // same cap as the spring
        Timeline.SetDesiredFrameRate(scale, FrameRateCap);
        view.BeginAnimation(OpacityProperty, fade);
        var transform = (ScaleTransform)view.RenderTransform;
        transform.BeginAnimation(ScaleTransform.ScaleXProperty, scale);
        transform.BeginAnimation(ScaleTransform.ScaleYProperty, scale);
    }

    // Collapsed states fit in a short window. A transparent WPF window is redrawn and pushed to the
    // screen as a whole every animation frame, so keeping it short while collapsed cuts that work
    // (and the GPU blur area, which follows the window) by about 3×.
    private const double CompactWindowHeight = 90;

    /// <summary>Grows the window before the pill grows; shrinks it only once the pill has settled small.</summary>
    private void UpdateWindowHeight()
    {
        var needed = PillTop + Math.Max(_height.Value, _height.Target) + Math.Max(_settings.PetEnabled ? 42 : 30, _settings.HoverQuickTray ? 78 : 0); // overshoot + shadow room (+ the pet, the quick tray)

        // Expanded content can outgrow the base height (quick apps + wallpaper controls). The root
        // only ever grows, in 20-unit steps: resizing the window rebuilds the GPU blur's layers, so
        // it must not follow the spring frame by frame.
        if (needed > Root.Height) Root.Height = Math.Ceiling(needed / 20) * 20;

        // Collapsed: keep the HWND short (needed / 90), never the expanded Root.Height — otherwise the
        // dead click zone matches the expanded island. Tall only while expanded or still animating tall.
        var tall = _state.IsExpanded || _height.Target > CompactWindowHeight || _height.Value > CompactWindowHeight + 5;
        var designH = tall ? Math.Max(needed, Root.Height) : Math.Max(needed, CompactWindowHeight);
        var height = designH * Scale;
        if (Math.Abs(Height - height) > 0.5) Height = height;
    }

    private void AnimateTo(double width, double height, double radius)
    {
        _width.Target = width;
        _height.Target = height;
        _radius.Target = radius;
        UpdateWindowHeight();
        if (_animating) return;

        _animating = true;
        _lastFrameTime = _frameClock.Elapsed.TotalSeconds;
        _lastAppliedFrame = 0;
        SetTextShadow(null); // shadow returns when settled
        CompositionTarget.Rendering += OnRendering;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        var now = _frameClock.Elapsed.TotalSeconds;
        var dt = Math.Min(now - _lastFrameTime, 1.0 / 20);
        _lastFrameTime = now;

        _width.Step(dt);
        _height.Step(dt);
        _radius.Step(dt);
        _notch.Step(dt);

        var settled = _width.IsSettled && _height.IsSettled && _radius.IsSettled && _notch.IsSettled;
        // Cap shape updates at 60 fps (30 under Energy Saver): on 120/144 Hz displays this halves the
        // window redraws while the motion looks the same at this size. (Physics still steps every tick.)
        if (!settled && now - _lastAppliedFrame < 1.0 / FrameRateCap - 0.002) return;
        _lastAppliedFrame = now;

        if (settled)
        {
            _width.Snap();
            _height.Snap();
            _radius.Snap();
            _notch.Snap();
            CompositionTarget.Rendering -= OnRendering;
            _animating = false;
            UpdateWindowHeight();
            if (_shadowRestore?.IsEnabled != true) RestoreTextShadow();
        }

        ApplyGeometry();
        if (settled && _hideAnimating) FinishHide();
    }

    private double _viewsTop = double.NaN;

    /// <summary>Views sit at the pill's top edge, which moves while the shape morphs (island ↔ notch).</summary>
    private void UpdateViewMargins()
    {
        var top = PillTop;
        if (Math.Abs(top - _viewsTop) < 0.01) return;
        _viewsTop = top;
        foreach (var view in _views) view.Margin = new Thickness(0, top, 0, 0);
    }

    private void ApplyGeometry()
    {
        var w = Math.Max(0, _width.Value);
        var h = Math.Max(0, _height.Value);
        var r = Math.Clamp(_radius.Value, 0, Math.Min(w, h) / 2);

        UpdateViewMargins();
        var t = NotchAmount;
        var shape = t <= 0 ? BuildPill(w, h, r) : BuildNotch(w, h, r, t);
        PillShape.Data = shape;
        GlassSheen.Data = shape;
        GlassGlow.Data = shape;
        GlassGlow.Clip = shape;
        GlassLayer.Clip = shape;
        ContentLayer.Clip = shape;

        // The second-activity bubble sits just right of the pill, as tall as it; the privacy dot after it.
        var right = (BaseWidth + w) / 2;
        PlacePet(w, h);
        PlaceTray(w, h);
        if (MediaDiscBubble.Visibility == Visibility.Visible)
        {
            // Cap to the collapsed music pill height. During expand→collapse the spring height is still
            // large for a moment; sizing the disc to that made the progress ring lag one size behind.
            var disc = Math.Max(26, Math.Min(h, MediaView.Height > 0 ? MediaView.Height : 40));
            MediaDiscBubble.Width = MediaDiscBubble.Height = disc;
            MediaDiscBubble.Margin = new Thickness((BaseWidth - w) / 2 - 7 - disc, PillTop + (h - disc) / 2, 0, 0);
            // Keep the ring geometry in lockstep with the bubble (MusicTick is only ~300 ms).
            if (_media.Current is { Duration.Ticks: > 0 } discMedia)
                MediaDiscRing.Data = RingGeometry(disc, Math.Clamp(discMedia.EstimatePosition(DateTimeOffset.Now) / discMedia.Duration, 0, 1));
        }
        if (PinnedTimerBubble.Visibility == Visibility.Visible)
        {
            var size = Math.Max(30, h + 4);
            PinnedTimerBubble.Width = PinnedTimerBubble.Height = size;
            var leftOfPill = (BaseWidth - w) / 2 - (MediaDiscBubble.Visibility == Visibility.Visible ? MediaDiscBubble.Width + 7 : 0);
            PinnedTimerBubble.Margin = new Thickness(leftOfPill - 7 - size, PillTop + (h - size) / 2, 0, 0);
        }
        if (MediaPulseBubble.Visibility == Visibility.Visible)
        {
            var size = Math.Max(26, h);
            MediaPulseBubble.Width = MediaPulseBubble.Height = size;
            MediaPulseBubble.Margin = new Thickness(right + 7, PillTop + (h - size) / 2, 0, 0);
            right += 7 + size;
        }
        foreach (var bubble in new[] { ActivityBubble, ActivityBubble2 })
        {
            if (bubble.Visibility != Visibility.Visible) continue;
            var size = Math.Max(26, h);
            bubble.Width = bubble.Height = size;
            bubble.Margin = new Thickness(right + 7, PillTop + (h - size) / 2, 0, 0);
            right += 7 + size;
        }
        // Side chrome shares one compact height (not the tall clock pill) so the strand
        // doesn't eat the window and shove weather off the right edge.
        var sideH = Math.Max(28, Math.Min(h, 34));
        var strandOn = ActivityStrand.Visibility == Visibility.Visible;
        if (strandOn)
        {
            ActivityStrand.Height = sideH;
            var rad = sideH / 2;
            ActivityStrandBack.CornerRadius = new CornerRadius(rad);
            ActivityStrandSheen.CornerRadius = new CornerRadius(rad);
            ActivityStrandGlow.CornerRadius = new CornerRadius(rad);
            RemeasureActivityStrand(sideH);
            var strandW = ActivityStrand.Width;
            if (strandW < 8) strandW = 120;
            ActivityStrand.Margin = new Thickness(right + 7, PillTop + (h - sideH) / 2, 0, 0);
            right += 7 + strandW;
        }
        var sideOn = strandOn || ActivityBubble.Visibility == Visibility.Visible || ActivityBubble2.Visibility == Visibility.Visible;
        foreach (var bubble in new[] { IdleWeatherBubble, CarryBubble })
        {
            if (bubble.Visibility != Visibility.Visible) continue;
            var size = sideOn ? sideH : Math.Max(26, h);
            bubble.Width = bubble.Height = size;
            bubble.Margin = new Thickness(right + 7, PillTop + (h - size) / 2, 0, 0);
            right += 7 + size;
        }
        if (PrivacyDot.Visibility == Visibility.Visible)
            PrivacyDot.Margin = new Thickness(right + 7, PillTop + h / 2 - PrivacyDot.Height / 2, 0, 0);

        // Widen the root when strand + weather would run past the right edge (never crush the strand).
        EnsureSideChromeWidth(right);

        // After bubble margins: glass HWND is pill ∪ weather/carry so they get the same live blur.
        UpdateGpuShape();

        // One padded axis-aligned region around the real chrome. Tight per-shape GDI regions clipped the
        // pet (it walks via RenderTransform outside its 44px box) and jagged the WPF-AA pill corners.
        UpdateWindowRegion();
    }

    /// <summary>Extra root width on the right for side chrome; pill stays centered on <see cref="BaseWidth"/>.</summary>
    private void EnsureSideChromeWidth(double rightEdge)
    {
        var need = Math.Max(BaseWidth, Math.Ceiling(rightEdge + 10));
        if (Math.Abs(Root.Width - need) < 0.5 && Math.Abs(Width - need * Scale) < 0.5) return;
        Root.Width = need;
        Width = need * Scale;
        Reposition();
    }

    /// <summary>Loose HWND clip so empty side padding doesn't eat clicks, without carving the painted pill.</summary>
    private void UpdateWindowRegion()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        if (IslandHidden || _width.Value < 2 || _height.Value < 2 || PresentationSource.FromVisual(Root) is null)
        {
            NativeMethods.SetWindowRgn(hwnd, IntPtr.Zero, true);
            return;
        }
        if (!NativeMethods.GetWindowRect(hwnd, out var wr)) return;

        var pw = _width.Value;
        var ph = _height.Value;
        var pillLeft = (BaseWidth - pw) / 2;
        double x0 = pillLeft, y0 = PillTop, x1 = pillLeft + pw, y1 = PillTop + ph;

        void Include(double x, double y, double bw, double bh)
        {
            if (bw < 1 || bh < 1) return;
            x0 = Math.Min(x0, x);
            y0 = Math.Min(y0, y);
            x1 = Math.Max(x1, x + bw);
            y1 = Math.Max(y1, y + bh);
        }

        void IncludePart(FrameworkElement part)
        {
            if (part.Visibility != Visibility.Visible) return;
            var bw = part.Width > 0 ? part.Width : part.ActualWidth;
            var bh = part.Height > 0 ? part.Height : part.ActualHeight;
            if (bw < 1 || bh < 1) return;
            Include(part.Margin.Left, part.Margin.Top, bw, bh);
        }

        foreach (var part in new FrameworkElement[]
                 { MediaDiscBubble, MediaPulseBubble, ActivityBubble, ActivityBubble2, ActivityStrand, IdleWeatherBubble,
                   CarryBubble, PinnedTimerBubble, QuickTray, PrivacyDot })
            IncludePart(part);

        // Pet walks with a translate across SetRange(0, pillW+44); speech bubbles stick out further.
        if (_pet.Visibility == Visibility.Visible)
        {
            const double pad = 8;
            const double speech = 110; // "good stretch" / longer quips beside the sprite
            Include(_pet.Margin.Left - speech, _pet.Margin.Top - pad, pw + 44 + speech * 2, PetWidget.SpriteHeight + pad + 22);
        }

        const double aa = 10; // keep WPF anti-aliased edges inside the region
        x0 -= aa; y0 -= aa; x1 += aa; y1 += aa;

        var tl = Root.PointToScreen(new Point(x0, y0));
        var br = Root.PointToScreen(new Point(x1, y1));
        var l = (int)Math.Floor(tl.X - wr.Left);
        var t = (int)Math.Floor(tl.Y - wr.Top);
        var r = (int)Math.Ceiling(br.X - wr.Left);
        var b = (int)Math.Ceiling(br.Y - wr.Top);
        var region = NativeMethods.CreateRectRgn(l, t, Math.Max(l + 1, r), Math.Max(t + 1, b));
        NativeMethods.SetWindowRgn(hwnd, region, true); // system owns region
    }

    // ---------------------------------------------------------------- mic / camera in use

    private static readonly Brush CameraBrush = FrozenBrush(Color.FromRgb(0x30, 0xD1, 0x58));
    private static readonly Brush MicrophoneBrush = FrozenBrush(Color.FromRgb(0xFF, 0x9F, 0x0A));

    private static Brush FrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private void OnPrivacyChanged(SensorUse old, SensorUse now)
    {
        UpdatePrivacyIndicators();

        // Announce a start (not a stop), like the iPhone; camera wins when both start together.
        var cameraStarted = now.CameraApps.Except(old.CameraApps).ToList();
        var micStarted = now.MicrophoneApps.Except(old.MicrophoneApps).ToList();
        if (cameraStarted.Count > 0)
            ShowInfo(TransientPriority.Device, 340, "", "Camera in use", string.Join(", ", cameraStarted),
                glyphBrush: CameraBrush, detailBrush: CameraBrush);
        else if (micStarted.Count > 0)
            ShowInfo(TransientPriority.Device, 340, "", "Microphone in use", string.Join(", ", micStarted),
                glyphBrush: MicrophoneBrush, detailBrush: MicrophoneBrush);
    }

    /// <summary>Dot beside the collapsed pill; chip with the app names in the expanded island's nav row.</summary>
    private void UpdatePrivacyIndicators()
    {
        var use = _privacy.Current;
        var active = use.CameraInUse || use.MicrophoneInUse;
        var brush = use.CameraInUse ? CameraBrush : MicrophoneBrush;

        PrivacyDot.Fill = brush;
        PrivacyDot.Visibility = active && !_state.IsExpanded ? Visibility.Visible : Visibility.Collapsed;
        PrivacyChip.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        PrivacyChipDot.Fill = brush;
        var what = use.CameraInUse && use.MicrophoneInUse ? "Camera & mic"
            : use.CameraInUse ? "Camera"
            : "Mic";
        PrivacyChipText.Text = $"{what} · {string.Join(", ", use.CameraApps.Concat(use.MicrophoneApps).Distinct())}";
        ApplyGeometry();
    }

    private static Geometry BuildPill(double w, double h, double r)
    {
        var geometry = new RectangleGeometry(new Rect((BaseWidth - w) / 2, IslandTopMargin, w, h), r, r);
        geometry.Freeze();
        return geometry;
    }

    /// <summary>
    /// Flush with the top edge: square top, rounded bottom corners, and small concave "shoulders"
    /// that flare into the screen edge so it reads as part of the bezel.
    /// <para><paramref name="t"/> below 1 is mid-morph from the island (see <see cref="MorphLower"/>).</para>
    /// </summary>
    private Geometry BuildNotch(double w, double h, double r, double t)
    {
        var x = (BaseWidth - w) / 2;
        var top = IslandTopMargin * MorphLower(t);
        var bottom = top + h;
        var topRadius = r * (1 - MorphSquare(t));
        var s = Math.Min(NotchShoulder * Math.Max(Roundness, 0.25), h / 2) * MorphFlare(t);
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            if (s > 0)
            {
                ctx.BeginFigure(new Point(x - s, top), isFilled: true, isClosed: true);
                ctx.QuadraticBezierTo(new Point(x, top), new Point(x, top + s), true, true);
            }
            else
            {
                ctx.BeginFigure(new Point(x, top + topRadius), isFilled: true, isClosed: true);
            }
            ctx.LineTo(new Point(x, bottom - r), true, true);
            ctx.ArcTo(new Point(x + r, bottom), new Size(r, r), 0, false, SweepDirection.Counterclockwise, true, true);
            ctx.LineTo(new Point(x + w - r, bottom), true, true);
            ctx.ArcTo(new Point(x + w, bottom - r), new Size(r, r), 0, false, SweepDirection.Counterclockwise, true, true);
            if (s > 0)
            {
                ctx.LineTo(new Point(x + w, top + s), true, true);
                ctx.QuadraticBezierTo(new Point(x + w, top), new Point(x + w + s, top), true, true);
            }
            else
            {
                ctx.LineTo(new Point(x + w, top + topRadius), true, true);
                if (topRadius > 0)
                    ctx.ArcTo(new Point(x + w - topRadius, top), new Size(topRadius, topRadius), 0, false,
                        SweepDirection.Counterclockwise, true, true);
                ctx.LineTo(new Point(x + topRadius, top), true, true);
                if (topRadius > 0)
                    ctx.ArcTo(new Point(x, top + topRadius), new Size(topRadius, topRadius), 0, false,
                        SweepDirection.Counterclockwise, true, true);
            }
        }
        geometry.Freeze();
        return geometry;
    }

    // ---------------------------------------------------------------- Liquid Glass blur engines

    /// <summary>
    /// Picks and drives the blur engine. GPU (DWM shared visual + DirectComposition blur) is preferred:
    /// near-zero CPU and the island stays capturable. Screen capture is the fallback; it needs the
    /// island excluded from capture so the copy shows what's behind it rather than the island.
    /// </summary>
    private void UpdateGlass()
    {
        var wantBlur = IsGlass && IsLoaded && _settings.GlassBlur > 0;

        // Auto: the GPU engine can't draw WinUI 3 windows (their thumbnails come out empty), so while
        // one is the top window behind the island the screen-capture engine takes over.
        var gpu = wantBlur && _settings.GlassEngine != GlassEngine.ScreenCapture
                  && _settings.GlassEngine != GlassEngine.Refraction
                  && !(_settings.GlassEngine == GlassEngine.Auto && _winUiBehind)
                  && GpuBlurVerified() && EnsureGpuBlur();
        if (gpu != _gpuActive)
        {
            _gpuBlur?.SetVisible(gpu);
            if (gpu) KeepOnTop(force: true);
        }
        _gpuActive = gpu;
        if (gpu && _gpuBlur is not null)
        {
            // The lens ring reads the screen through Desktop Duplication (a GPU texture), sampling only outside the island's own shape.
            var wantLens = _settings.GlassEngine == GlassEngine.Lens && !_lensFailed;
            if (wantLens && !(_gpuBlur.SetLens(true, (float)(_settings.GlassRefraction * 52 * VisualTreeHelper.GetDpi(this).DpiScaleX * Scale), (float)_settings.GlassShine)))
            {
                _lensFailed = true; // keep the plain blur from now on
            }
            else if (!wantLens) _gpuBlur.SetLens(false, 0, 0);
        }
        if (gpu) UpdateGpuShape();

        var capture = wantBlur && !gpu && _settings.GlassEngine != GlassEngine.Gpu && !_captureUnsupported;
        SetExcludedFromCapture(capture);
        capture &= _excludedFromCapture;

        GlassLayer.Visibility = capture ? Visibility.Visible : Visibility.Collapsed;
        if (capture)
        {
            if (_settings.GlassEngine == GlassEngine.Refraction)
            {
                GlassImage.Effect = _refraction;
            }
            else
            {
                GlassImage.Effect = _blur;
                _blur.Radius = Math.Clamp(_settings.GlassBlur, 0, 1) * MaxGlassBlur;
            }
            CaptureGlass();
            _glassTimer.Start();
        }
        else
        {
            _glassTimer.Stop();
            GlassImage.Source = null;
            _glassBitmap = null;
        }
    }

    private void SetExcludedFromCapture(bool exclude)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (exclude == _excludedFromCapture || hwnd == IntPtr.Zero) return;
        var ok = NativeMethods.SetWindowDisplayAffinity(hwnd,
            exclude ? NativeMethods.WDA_EXCLUDEFROMCAPTURE : NativeMethods.WDA_NONE);
        if (exclude && !ok) _captureUnsupported = true; // older than Windows 10 2004
        _excludedFromCapture = exclude && ok;
    }

    // ---- GPU engine

    private GpuBlurBackdrop? _gpuBlur;
    private bool _gpuActive;
    private bool _lensFailed;
    private bool _gpuFailed;
    private bool _gpuProbeRunning;
    private double _glassStrength = 1;

    /// <summary>"10.0.26200.6899": DWM changes ship in cumulative updates, so the revision is part of the key.</summary>
    private static string WindowsBuildKey()
    {
        var revision = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "UBR", 0);
        var v = Environment.OSVersion.Version;
        return $"v4|{v.Major}.{v.Minor}.{v.Build}.{revision}"; // bump when the engine's API usage changes
    }

    /// <summary>True when the probe passed on this build; starts the probe (in a child process) if never run.</summary>
    private bool GpuBlurVerified()
    {
        if (_gpuFailed) return false;
        var key = WindowsBuildKey();
        if (_settings.GpuBlurProbe == $"{key}:ok") return true;
        if (_settings.GpuBlurProbe == $"{key}:fail") return false;
        if (!_gpuProbeRunning) RunGpuProbe(key);
        return false;
    }

    private async void RunGpuProbe(string key)
    {
        _gpuProbeRunning = true;
        var ok = await Task.Run(() =>
        {
            try
            {
                using var probe = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--probe-gpu-blur")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                });
                if (probe is null) return false;
                if (!probe.WaitForExit(15000))
                {
                    probe.Kill();
                    return false;
                }
                return probe.ExitCode == 0;
            }
            catch (Exception)
            {
                return false;
            }
        });
        _gpuProbeRunning = false;
        _settings.GpuBlurProbe = $"{key}:{(ok ? "ok" : "fail")}";
        _settings.Save();
        UpdateGlass();
    }

    // ---------------------------------------------------------------- Energy Saver

    private bool _energySaver;

    /// <summary>
    /// Like the iPhone's Low Power Mode: while Windows' Energy Saver is on, island animations run at
    /// 30 fps instead of 60 and the music bars refresh at half rate. Everything else is unchanged.
    /// </summary>
    private int FrameRateCap => _energySaver ? 30 : 60;

    private void InitEnergySaver()
    {
        _energySaver = StatusService.EnergySaverOn;
#if DEBUG
        // Debug aid: DISLAND_ENERGYSAVER=1 runs the island's Energy Saver mode without changing Windows' setting.
        if (Environment.GetEnvironmentVariable("DISLAND_ENERGYSAVER") == "1")
        {
            _energySaver = true;
            _meterTimer.Interval = TimeSpan.FromMilliseconds(66);
            return;
        }
#endif
        try
        {
            Windows.System.Power.PowerManager.EnergySaverStatusChanged += (_, _) => Dispatcher.InvokeAsync(() =>
            {
                var wasSaving = _energySaver;
                _energySaver = StatusService.EnergySaverOn;
                if (wasSaving != _energySaver)
                    ShowInfo(TransientPriority.Device, 300, "\uE83F", "Energy Saver", _energySaver ? "On" : "Off",
                        detailBrush: _energySaver ? new SolidColorBrush(Color.FromRgb(0xFF, 0xD6, 0x0A)) : (Brush)FindResource("Green"),
                        glyphBrush: _energySaver ? new SolidColorBrush(Color.FromRgb(0xFF, 0xD6, 0x0A)) : (Brush)FindResource("Green"), seconds: 2.2);
                _meterTimer.Interval = TimeSpan.FromMilliseconds(_energySaver ? 66 : 33);
                if (_equalizerRunning) // restart the animated bars at the new rate
                {
                    SetEqualizerRunning(false);
                    UpdateEqualizer();
                }
            });
        }
        catch (Exception) { /* not available on this Windows */ }
        _meterTimer.Interval = TimeSpan.FromMilliseconds(_energySaver ? 66 : 33);
    }

    private bool _winUiBehind;

    /// <summary>
    /// Is the top window behind the island a WinUI 3 window (Apple Music, new Notepad, …)? The GPU
    /// engine's thumbnails of those are empty (checked with every source window and flag value), so
    /// Auto switches to the capture engine while one is there. Only matters while Liquid Glass is on.
    /// </summary>
    private void UpdateWinUiBehind()
    {
        if (!IsGlass || _settings.GlassEngine != GlassEngine.Auto) return;
        var island = new WindowInteropHelper(this).Handle;
        if (island == IntPtr.Zero || !NativeMethods.GetWindowRect(island, out var bounds)) return;

        var winUi = false;
        var className = new System.Text.StringBuilder(64);
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (hwnd == island || hwnd == _gpuBlur?.Handle || !NativeMethods.IsShownOnScreen(hwnd)) return true;
            if (!NativeMethods.GetWindowRect(hwnd, out var rect) || !NativeMethods.Intersects(rect, bounds)) return true;
            className.Clear();
            NativeMethods.GetClassName(hwnd, className, className.Capacity);
            winUi = className.ToString() == "WinUIDesktopWin32WindowClass";
            return false; // only the top one decides
        }, IntPtr.Zero);

        if (winUi == _winUiBehind) return;
        _winUiBehind = winUi;
        UpdateGlass();
    }

    private bool EnsureGpuBlur()
    {
        if (_gpuBlur is not null) return true;
        try
        {
            _gpuBlur = new GpuBlurBackdrop();
            var hwnd = new WindowInteropHelper(this).Handle;
            _gpuBlur.Exclude(hwnd);
            // Not owner/owned: changing an already-shown window's owner leaves Windows' topmost
            // bookkeeping inconsistent, and the island could end up below ordinary app windows.
            // The pair is ordered explicitly instead (see KeepOnTop).
            KeepOnTop(force: true);
            SyncGpuBounds();
            return true;
        }
        catch (Exception ex)
        {
            App.LogError(ex);
            _gpuBlur?.Dispose();
            _gpuBlur = null;
            _gpuFailed = true; // fall back to capture for this session
            return false;
        }
    }

    /// <summary>
    /// Keeps the island at the top of the always-on-top layer, with the GPU blur window directly
    /// beneath it. Called on window events; does nothing unless another visible window actually
    /// overlaps the island from above (so it never fights over z-order needlessly).
    /// </summary>
    private void KeepOnTop(bool force = false)
    {
        var island = new WindowInteropHelper(this).Handle;
        if (island == IntPtr.Zero) return;
        if (!force && !IsCoveredFromAbove(island)) return;

        const uint flags = NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE
                           | NativeMethods.SWP_NOOWNERZORDER;
        NativeMethods.SetWindowPos(island, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0, flags);
        // insertAfter = island places the blur window immediately below it.
        if (_gpuBlur is not null) NativeMethods.SetWindowPos(_gpuBlur.Handle, island, 0, 0, 0, 0, flags);
    }

    /// <summary>Is any other visible window above the island in z-order and overlapping it?</summary>
    private static bool IsCoveredFromAbove(IntPtr island)
    {
        if (!NativeMethods.GetWindowRect(island, out var mine)) return false;
        for (var w = NativeMethods.GetWindow(island, NativeMethods.GW_HWNDPREV); w != IntPtr.Zero;
             w = NativeMethods.GetWindow(w, NativeMethods.GW_HWNDPREV))
        {
            if (NativeMethods.IsShownOnScreen(w) && NativeMethods.GetWindowRect(w, out var r) && NativeMethods.Intersects(r, mine))
                return true;
        }
        return false;
    }

    private double _glassDpi = -1;

    private void SyncGpuBounds()
    {
        if (_gpuBlur is null) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !NativeMethods.GetWindowRect(hwnd, out var rect)) return;
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        // Same window rect after a DPI switch still needs a new shape (design×dpi → pixels).
        if (Math.Abs(dpi - _glassDpi) > 0.001)
        {
            _glassDpi = dpi;
            _gpuBlur.InvalidateShape();
        }
        _gpuBlur.SetBounds(rect);
        UpdateGpuShape();
    }

    /// <summary>
    /// Rebuild glass after the host DPI/monitor settles. Expand→collapse was accidentally fixing a
    /// stale clip on the other screen; do that refresh without needing the user to open the island.
    /// </summary>
    private void RefreshGlassHost()
    {
        if (_gpuBlur is null) return;
        _gpuBlur.InvalidateShape();
        SyncGpuBounds();
        if (IsLoaded) ApplyGeometry();
    }

    /// <summary>Clip/blur/opacity of the GPU backdrop, in its window pixels. Called every animation frame.</summary>
    private void UpdateGpuShape()
    {
        if (!_gpuActive || _gpuBlur is null) return;
        _gpuBlur.SetVibrancy(0.85f + (float)Math.Clamp(_settings.GlassVibrancy, 0, 1) * 0.45f); // gentle: a strong boost turns a blue wallpaper into a blue tint
        var dpi = VisualTreeHelper.GetDpi(this);
        var f = dpi.DpiScaleX * Scale;
        var w = Math.Max(0, _width.Value);
        var h = Math.Max(0, _height.Value);
        var r = Math.Clamp(_radius.Value, 0, Math.Min(w, h) / 2);
        // Square top corners in notch mode: the clip extends above the window's top edge, where its
        // rounded corners are cut off. Mid-morph this only happens once the shape touches the edge.
        var extra = r * MorphSquare(NotchAmount);
        _gpuBlur.SetShape(
            (float)((BaseWidth - w) / 2 * f), (float)((PillTop - extra) * f),
            (float)(w * f), (float)((h + extra) * f), (float)(r * f),
            (float)(Math.Clamp(_settings.GlassBlur, 0, 1) * MaxGlassBlur * f),
            (float)_glassStrength,
            CollectGlassBubblesPx(f));
    }

    /// <summary>Orbs + overlapping discs under the activity strand so they share the pill's live blur.</summary>
    private (float X, float Y, float Size)[]? CollectGlassBubblesPx(double f)
    {
        if (!IsGlass) return null;
        var list = new List<(float X, float Y, float Size)>(8);
        void One(FrameworkElement bubble)
        {
            if (bubble.Visibility != Visibility.Visible) return;
            var size = bubble.Width > 0 ? bubble.Width : bubble.ActualWidth;
            if (size < 2) return;
            list.Add(((float)(bubble.Margin.Left * f), (float)(bubble.Margin.Top * f), (float)(size * f)));
        }
        void Capsule(FrameworkElement el)
        {
            if (el.Visibility != Visibility.Visible) return;
            var w = el.Width > 0 ? el.Width : el.ActualWidth;
            var h = el.Height > 0 ? el.Height : el.ActualHeight;
            if (w < 2 || h < 2) return;
            var x = el.Margin.Left;
            var y = el.Margin.Top;
            var step = h * 0.55;
            for (var cx = x; cx + h * 0.35 < x + w; cx += step)
                list.Add(((float)(cx * f), (float)(y * f), (float)(h * f)));
            list.Add(((float)((x + w - h) * f), (float)(y * f), (float)(h * f)));
        }
        One(ActivityBubble);
        One(ActivityBubble2);
        Capsule(ActivityStrand);
        One(IdleWeatherBubble);
        One(CarryBubble);
        return list.Count == 0 ? null : list.ToArray();
    }

    /// <summary>Copies the screen behind the pill (plus room for the blur to spread) into the glass image.</summary>
    private void CaptureGlass()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !NativeMethods.GetWindowRect(hwnd, out var window)) return;

        var dpi = VisualTreeHelper.GetDpi(this);
        var f = dpi.DpiScaleX * Scale; // design units → screen pixels
        var refract = GlassImage.Effect is LiquidGlassEffect;
        var pad = refract ? 48 : _blur.Radius + 4;
        var w = Math.Max(0, _width.Value);
        var h = Math.Max(0, _height.Value);

        var left = Math.Max(0, (BaseWidth - w) / 2 - pad);
        var top = Math.Max(0, PillTop - pad);
        var right = Math.Min(BaseWidth, (BaseWidth + w) / 2 + pad);
        var bottom = Math.Min(Root.Height, PillTop + h + pad);

        var px = (int)Math.Floor(left * f);
        var py = (int)Math.Floor(top * f);
        var pw = (int)Math.Ceiling(right * f) - px;
        var ph = (int)Math.Ceiling(bottom * f) - py;
        // Full rate only while the island is animating; half rate is plenty for what's behind it.
        _glassTimer.Interval = TimeSpan.FromMilliseconds(_animating ? 33 : 66);
        if (!_capture.Capture(window.Left + px, window.Top + py, pw, ph)) return;

        if (_glassBitmap is null || _glassBitmap.PixelWidth != pw || _glassBitmap.PixelHeight != ph)
        {
            _glassBitmap = new WriteableBitmap(pw, ph, 96, 96, PixelFormats.Bgr32, null);
            GlassImage.Source = _glassBitmap;
        }
        _glassBitmap.WritePixels(new Int32Rect(0, 0, pw, ph), _capture.Bits, _capture.BufferSize, _capture.Stride);

        if (refract)
        {
            // Pill rectangle inside the capture, in capture pixels.
            var pillLeft = (BaseWidth - w) / 2 * f - px;
            var pillTop = PillTop * f - py;
            var radius = Math.Clamp(_radius.Value, 0, Math.Min(w, h) / 2) * f;
            var bevel = Math.Max(8 * f, Math.Min(w, h) * f * 0.35);
            var blur = Math.Clamp(_settings.GlassBlur, 0, 1) * MaxGlassBlur * f * 0.35;
            var strength = Math.Clamp(_settings.GlassRefraction, 0, 1) * 34 * f;
            _refraction.Rect = new System.Windows.Media.Media3D.Point4D(pillLeft + w * f / 2, pillTop + h * f / 2, w * f / 2, h * f / 2);
            _refraction.P1 = new System.Windows.Media.Media3D.Point4D(radius, pw, ph, strength);
            _refraction.P2 = new System.Windows.Media.Media3D.Point4D(bevel, blur, -2.35, Math.Clamp(_settings.GlassTint, 0, 0.9));
            _refraction.P3 = new System.Windows.Media.Media3D.Point4D(Math.Clamp(_settings.GlassShine, 0, 1), 0.06, 1.25, 0);
        }

        Canvas.SetLeft(GlassImage, px / f);
        Canvas.SetTop(GlassImage, py / f);
        GlassImage.Width = pw / f;
        GlassImage.Height = ph / f;
    }

    /// <summary>The island's target rectangle in screen pixels, for background detection.</summary>
    private NativeMethods.RECT? GetIslandScreenRect()
    {
        if (!IsLoaded || PresentationSource.FromVisual(this) is null) return null;
        var w = _width.Target;
        var x = (BaseWidth - w) / 2;
        var topLeft = Root.PointToScreen(new Point(x, PillTop));
        var bottomRight = Root.PointToScreen(new Point(x + w, PillTop + _height.Target));
        return new NativeMethods.RECT
        {
            Left = (int)topLeft.X,
            Top = (int)topLeft.Y,
            Right = (int)bottomRight.X,
            Bottom = (int)bottomRight.Y,
        };
    }

    // ---------------------------------------------------------------- theme & material

    /// <summary>Accent color per the user's chosen source; null means "neutral" (white bars, black background).</summary>
    private Color? ResolveAccent() => _settings.AccentSource switch
    {
        AccentSource.Custom => ParseColor(_settings.CustomAccent),
        AccentSource.MediaApp => _media.Current?.Accent,
        AccentSource.Monochrome => null,
        _ => _wallpaper.IsRunning ? _wallpaper.Theme?.Accent : null, // Auto, Wallpaper
    };

    private static Color? ParseColor(string? text)
    {
        try { return ColorConverter.ConvertFromString(text ?? "") is Color c ? c : null; }
        catch (FormatException) { return null; }
    }

    /// <summary>
    /// 1 when the material should be shown in full; the "desktop opacity" when adaptive and only the
    /// wallpaper is behind (unless expanded and the user wants it solid while expanded).
    /// </summary>
    private double MaterialStrength =>
        !_settings.AdaptiveBackground || _background.AppBehind || (_settings.SolidWhenExpanded && _state.IsExpanded)
            ? 1
            : Math.Clamp(_settings.DesktopOpacity, 0, 1);

    /// <summary>Specular rim: bright top-left edge fading around to a faint bottom-right glint.</summary>
    private static Brush CreateGlassRim(double shine)
    {
        // Specular bevel: light catches the top-left edge hardest, sides less, the far corner least.
        byte A(double a) => (byte)Math.Round(255 * Math.Clamp(a * shine, 0, 1));
        var rim = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        rim.GradientStops.Add(new GradientStop(Color.FromArgb(A(0.75), 0xFF, 0xFF, 0xFF), 0));
        rim.GradientStops.Add(new GradientStop(Color.FromArgb(A(0.28), 0xFF, 0xFF, 0xFF), 0.45));
        rim.GradientStops.Add(new GradientStop(Color.FromArgb(A(0.16), 0xFF, 0xFF, 0xFF), 0.75));
        rim.GradientStops.Add(new GradientStop(Color.FromArgb(A(0.30), 0xFF, 0xFF, 0xFF), 1));
        rim.Freeze();
        return rim;
    }

    /// <summary>Top sheen: a soft highlight across the upper part of the glass.</summary>
    /// <summary>A soft wash of light just inside the edge: strongest at the top-left, fading around to the far corner.</summary>
    private static Brush CreateGlassGlow(double shine)
    {
        byte A(double a) => (byte)Math.Round(255 * Math.Clamp(a * shine, 0, 1));
        var glow = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        glow.GradientStops.Add(new GradientStop(Color.FromArgb(A(0.30), 0xFF, 0xFF, 0xFF), 0));
        glow.GradientStops.Add(new GradientStop(Color.FromArgb(A(0.07), 0xFF, 0xFF, 0xFF), 0.4));
        glow.GradientStops.Add(new GradientStop(Color.FromArgb(A(0.03), 0xFF, 0xFF, 0xFF), 0.7));
        glow.GradientStops.Add(new GradientStop(Color.FromArgb(A(0.14), 0xFF, 0xFF, 0xFF), 1));
        glow.Freeze();
        return glow;
    }

    private static Brush CreateGlassSheen(double shine)
    {
        byte A(double a) => (byte)Math.Round(255 * Math.Clamp(a * shine, 0, 1));
        var sheen = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        sheen.GradientStops.Add(new GradientStop(Color.FromArgb(A(0.22), 0xFF, 0xFF, 0xFF), 0));
        sheen.GradientStops.Add(new GradientStop(Color.FromArgb(A(0.05), 0xFF, 0xFF, 0xFF), 0.4));
        sheen.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0xFF, 0xFF, 0xFF), 0.6));
        sheen.GradientStops.Add(new GradientStop(Color.FromArgb(A(0.06), 0xFF, 0xFF, 0xFF), 1));
        sheen.Freeze();
        return sheen;
    }

    /// <summary>Paints only the weather and carry bubbles to match the pill's Liquid Glass chrome.</summary>
    private void ApplySideBubbleGlass(Color core, bool glass, double shine, double edge, double strength)
    {
        Brush fillBrush;
        if (glass)
        {
            var fill = core;
            fill.A = core.A; // identical tint to the pill so the shared GPU blur reads the same
            var solid = new SolidColorBrush(fill);
            solid.Freeze();
            fillBrush = solid;
        }
        else fillBrush = (Brush)FindResource("BubbleFill");
        var rim = glass
            ? CreateGlassRim(Math.Max(edge, 0.55) * Math.Max(strength, 0.65))
            : (Brush)FindResource("BubbleRim");
        var sheen = glass ? CreateGlassSheen(Math.Max(shine, 0.55)) : null;
        var glow = glass ? CreateGlassGlow(Math.Max(edge, 0.35) * Math.Max(strength, 0.5)) : null;

        void Paint(Ellipse back, Ellipse glowEl, Ellipse sheenEl)
        {
            back.Fill = fillBrush;
            back.Stroke = rim;
            back.StrokeThickness = glass ? 1.35 : 1.0;
            if (glass && glow is not null)
            {
                glowEl.Stroke = glow;
                glowEl.StrokeThickness = 7;
                glowEl.Opacity = Math.Clamp(0.28 + edge * 0.35, 0.28, 0.65);
                glowEl.Visibility = Visibility.Visible;
            }
            else glowEl.Visibility = Visibility.Collapsed;
            if (glass && sheen is not null)
            {
                sheenEl.Fill = sheen;
                sheenEl.Opacity = Math.Clamp(0.4 + shine * 0.35, 0.4, 0.9);
                sheenEl.Visibility = Visibility.Visible;
            }
            else sheenEl.Visibility = Visibility.Collapsed;
        }

        Paint(IdleWeatherBack, IdleWeatherGlow, IdleWeatherSheen);
        Paint(CarryBack, CarryGlow, CarrySheen);
        Paint(ActivityBubbleBack, ActivityBubbleGlow, ActivityBubbleSheen);
        Paint(ActivityBubbleBack2, ActivityBubbleGlow2, ActivityBubbleSheen2);

        // Strand is a capsule Border — same tint / rim / sheen as the pill.
        ActivityStrandBack.Background = fillBrush;
        ActivityStrandBack.BorderBrush = rim;
        ActivityStrandBack.BorderThickness = new Thickness(glass ? 1.35 : 1.0);
        if (glass && glow is not null)
        {
            ActivityStrandGlow.BorderBrush = glow;
            ActivityStrandGlow.Opacity = Math.Clamp(0.28 + edge * 0.35, 0.28, 0.65);
            ActivityStrandGlow.Visibility = Visibility.Visible;
        }
        else ActivityStrandGlow.Visibility = Visibility.Collapsed;
        if (glass && sheen is not null)
        {
            ActivityStrandSheen.Background = sheen;
            ActivityStrandSheen.Opacity = Math.Clamp(0.4 + shine * 0.35, 0.4, 0.9);
            ActivityStrandSheen.Visibility = Visibility.Visible;
        }
        else ActivityStrandSheen.Visibility = Visibility.Collapsed;
    }

    private readonly DropShadowEffect _textShadow = new()
    {
        BlurRadius = 6,
        ShadowDepth = 0,
        Opacity = 0.7,
        Color = Colors.Black,
        RenderingBias = RenderingBias.Performance,
    };

    /// <summary>
    /// Applies material (fill, blur, rim, sheen, outline, shadow) and accents. Called whenever settings,
    /// wallpaper, media app, expansion or what's behind the island changes.
    /// </summary>
    private string? _themeKey;
    private bool _useTextShadow;
    private DispatcherTimer? _shadowRestore;

    /// <summary>
    /// Puts the shadow on the visible view's text. For the expanded view that is its content panel,
    /// not the whole view: the view also holds the (possibly video) art banner, and an effect over it
    /// would re-blur on every video frame.
    /// </summary>
    private void SetTextShadow(Effect? effect)
    {
        if (_currentView is null) return;
        var target = _currentView == ExpandedView ? ExpandedContent : _currentView;
        if (target.Effect != effect) target.Effect = effect;
    }

    private void SuspendTextShadow()
    {
        SetTextShadow(null);
        if (!_useTextShadow) return;
        _shadowRestore ??= CreateShadowRestoreTimer();
        _shadowRestore.Stop();
        _shadowRestore.Interval = TimeSpan.FromMilliseconds(260 / SpeedFactor); // after the view fade-in
        _shadowRestore.Start();
    }

    private DispatcherTimer CreateShadowRestoreTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background);
        timer.Tick += (_, _) =>
        {
            if (_animating) return; // keep waiting; the spring's settle calls RestoreTextShadow
            timer.Stop();
            RestoreTextShadow();
        };
        return timer;
    }

    private void RestoreTextShadow()
    {
        var settled = !_animating && _shadowRestore?.IsEnabled != true;
        SetTextShadow(_useTextShadow && settled ? _textShadow : null);
    }

    private void ApplyTheme()
    {
        var accent = ResolveAccent();
        _accent = accent;
        var strength = MaterialStrength;
        var glass = IsGlass;

        // The blur engine has its own state (probe finishing, window loaded); always let it update.
        _glassStrength = strength;
        UpdateGlass();

        // ApplyTheme is called on many events (media updates, window events); skip rebuilding brushes
        // and restarting animations when nothing that affects the look has changed.
        var s = _settings;
        var key = string.Join('|', accent, strength, s.Material, s.BackgroundTint, s.BackgroundOpacity, s.GlassTint,
            s.GlassShine, s.OutlineWidth, s.OutlineOpacity, s.ShadowStrength, s.TextShadow, s.AccentSource,
            _media.Current?.Accent, _osdDimmed);
        if (key == _themeKey) return;
        _themeKey = key;

        // Background fill
        var tint = Math.Clamp(_settings.BackgroundTint, 0, 0.6);
        // Glass uses a deep graphite core (not pure black) so the material reads as glass, not a hole.
        var core = _settings.Material == IslandMaterial.LiquidGlass ? Color.FromRgb(0x18, 0x18, 0x19) : Colors.Black; // neutral graphite, no blue cast
        var baseColor = accent is { } a ? ColorTools.Mix(core, a, tint) : core;
        var materialAlpha = _settings.Material switch
        {
            IslandMaterial.Translucent => Math.Clamp(_settings.BackgroundOpacity, 0.15, 1),
            IslandMaterial.LiquidGlass => Math.Clamp(_settings.GlassTint, 0, 0.9),
            _ => 1,
        };
        // Never fully 0: Windows passes clicks through fully transparent pixels of a layered window.
        baseColor.A = (byte)Math.Max(2, Math.Round(255 * materialAlpha * strength));
        _pillBrush.BeginAnimation(SolidColorBrush.ColorProperty,
            new ColorAnimation(baseColor, TimeSpan.FromMilliseconds(450)) { EasingFunction = new CubicEase() });

        // Live blur of what's behind; adaptive strength fades it toward the sharp background.
        var shine = Math.Clamp(_settings.GlassShine, 0, 1);
        GlassLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(strength, TimeSpan.FromMilliseconds(450)));
        GlassSheen.Visibility = glass ? Visibility.Visible : Visibility.Collapsed;
        GlassGlow.Visibility = glass ? Visibility.Visible : Visibility.Collapsed;
        var edge = Math.Clamp(_settings.GlassRim, 0, 1);
        GlassGlow.Stroke = CreateGlassGlow(edge);
        GlassGlow.BeginAnimation(OpacityProperty, new DoubleAnimation(Math.Max(strength, 0.35), TimeSpan.FromMilliseconds(450)));
        GlassSheen.Fill = CreateGlassSheen(shine);
        GlassSheen.BeginAnimation(OpacityProperty, new DoubleAnimation(strength, TimeSpan.FromMilliseconds(450)));

        // Weather + carry: same tint / rim / sheen as the pill (GPU blur is under them via UpdateGpuShape).
        ApplySideBubbleGlass(baseColor, glass, shine, edge, strength);

        // Text shadow wherever the background can be see-through.
        var seeThrough = glass || _settings.Material == IslandMaterial.Translucent || strength < 1;
        _useTextShadow = false; // the shadow popped in a second after every page change (it was suspended during motion); text stays clean instead
        RestoreTextShadow();

        // Outline: glass gets the specular rim; other materials an optional flat outline.
        var outline = Math.Clamp(_settings.OutlineWidth, 0, 4);
        if (glass && (edge > 0 || outline > 0))
        {
            PillShape.Stroke = CreateGlassRim(Math.Max(edge, outline > 0 ? 0.3 : 0) * Math.Max(strength, 0.35));
            PillShape.StrokeThickness = Math.Max(1.0, outline);
        }
        else if (outline > 0)
        {
            var c = accent ?? Colors.White;
            c.A = (byte)Math.Round(255 * Math.Clamp(_settings.OutlineOpacity, 0, 1) * Math.Max(strength, 0.35));
            var stroke = new SolidColorBrush(c);
            stroke.Freeze();
            PillShape.Stroke = stroke;
            PillShape.StrokeThickness = outline;
        }
        else
        {
            PillShape.Stroke = null;
            PillShape.StrokeThickness = 0;
        }

        // Shadow
        var shadow = Math.Clamp(_settings.ShadowStrength, 0, 1) * strength;
        _shadowBase = shadow;
        _shadow.Opacity = Math.Min(1, shadow * _shadowAdapt);
        PillShape.Effect = shadow > 0.01 ? _shadow : null;

        // Accents
        var levelBrush = accent is { } la ? new SolidColorBrush(la) : Brushes.White;
        levelBrush.Freeze();
        ProgressFill.Background = levelBrush;
        if (!_osdDimmed) OsdFill.Background = levelBrush;

        var mediaColor = _settings.AccentSource == AccentSource.Monochrome
            ? Colors.White
            : accent ?? _media.Current?.Accent ?? DefaultMediaAccent;
        var mediaBrush = new SolidColorBrush(mediaColor);
        mediaBrush.Freeze();
        foreach (var bar in Equalizer.Children.OfType<Shape>()) bar.Fill = mediaBrush;
        MediaAppDot.Fill = mediaBrush;
    }

    // ---------------------------------------------------------------- hover / click

    // ---- AI assistant: screen grab and the global shortcut.
    /// <summary>Brief grace after a hotkey/tray open so leave-poll doesn't kill it before the cursor can arrive. Not a long pin.</summary>
    private void HoldOpenFromHotkey(double seconds = 2.5)
    {
        _hotkeyHoldUntil = DateTime.UtcNow.AddSeconds(seconds);
        _msOutside = 0;
    }

    private async void OnAssistHotkey()
    {
        try
        {
            if (!_settings.AssistantEnabled) return;
            // Same combo again while Clara is open = dismiss (don't leave a sticky KeepOpen screen).
            if (!IslandHidden && _state.IsExpanded && _page == ExpandedPage.Assistant)
            {
                _assistant.ClearAttachment();
                _hotkeyHoldUntil = DateTime.MinValue;
                SetExpanded(false);
                return;
            }
            // Hold open before the screen grab — capture waits ~90 ms and leave-poll can collapse mid-flight.
            HoldOpenFromHotkey();
            if (IslandHidden) SetIslandHidden(false);
            var shot = await CaptureScreenAsync();
            // Expand first, then land on Clara. SetExpanded can "return home" after a long collapse;
            // doing ShowPage after that keeps the assist hotkey from flashing Clara and bouncing away.
            HoldOpenFromHotkey();
            SetExpanded(true);
            ShowPage(ExpandedPage.Assistant, animate: false);
            _assistant.AttachImage(shot); // KeepAlive + pending screen also blocks leave-poll
            await Task.Delay(120);
            BeginTyping(_assistant.Input);
        }
        catch (Exception ex)
        {
            App.LogError(ex);
        }
    }

    /// <summary>Opens a page from its Ctrl+Alt+letter shortcut (or collapses if that page is already showing).</summary>
    private void OnPageHotkey(ExpandedPage page)
    {
        if (!AvailablePages().Contains(page)) return;
        if (!IslandHidden && _state.IsExpanded && _page == page)
        {
            _hotkeyHoldUntil = DateTime.MinValue;
            SetExpanded(false);
            return;
        }
        HoldOpenFromHotkey();
        if (IslandHidden) SetIslandHidden(false);
        SetExpanded(true);
        ShowPage(page, animate: true);
    }

    /// <summary>Copies the primary screen, with the island itself excluded from the picture.</summary>
    private async Task<System.Windows.Media.Imaging.BitmapSource?> CaptureScreenAsync()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var restore = !_excludedFromCapture && hwnd != IntPtr.Zero;
        if (restore)
        {
            NativeMethods.SetWindowDisplayAffinity(hwnd, NativeMethods.WDA_EXCLUDEFROMCAPTURE);
            await Task.Delay(90); // let DWM drop the island from the next frame
        }
        try
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            var w = (int)Math.Round(SystemParameters.PrimaryScreenWidth * dpi.DpiScaleX);
            var h = (int)Math.Round(SystemParameters.PrimaryScreenHeight * dpi.DpiScaleY);
            using var capture = new ScreenCapture();
            if (!capture.Capture(0, 0, w, h)) return null;
            var bitmap = new System.Windows.Media.Imaging.WriteableBitmap(w, h, 96, 96, PixelFormats.Bgr32, null);
            bitmap.WritePixels(new Int32Rect(0, 0, w, h), capture.Bits, capture.BufferSize, capture.Stride);
            bitmap.Freeze();
            return bitmap;
        }
        finally
        {
            if (restore) NativeMethods.SetWindowDisplayAffinity(hwnd, NativeMethods.WDA_NONE);
        }
    }

    // ---- Click-through + peek: poll the cursor. Empty HWND chrome must use WS_EX_TRANSPARENT —
    // WM_NCHITTEST alone is unreliable on WPF layered windows (far away "worked" only because that
    // was outside the window). When transparent the window gets no mouse messages, so this timer
    // must keep running. Alt/Ctrl/Shift peek reuses the same style bit and adds the fade.
    private readonly DispatcherTimer _hitTestTimer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private bool _peeking;
    private bool _passThrough;
    private bool _cursorOverChrome;

    private void HitTestTick()
    {
        try
        {
            if (IslandHidden)
            {
                // Still on screen mid-hide: stay click-through so the shrinking HWND doesn't eat the desktop.
                ApplyPassThrough(IsVisible);
                NativeMethods.SetWindowRgn(new WindowInteropHelper(this).Handle, IntPtr.Zero, true);
                if (_peeking) SetPeek(false);
                _cursorOverChrome = false;
                return;
            }

            if (!NativeMethods.GetCursorPos(out var c)) return;
            var over = OverInteractiveChrome(c.X, c.Y);

            var vk = _settings.PeekKey switch { PeekKey.Ctrl => 0x11, PeekKey.Shift => 0x10, _ => 0x12 /* Alt */ };
            var wantPeek = _settings.CtrlPeek && over && (NativeMethods.GetAsyncKeyState(vk) & 0x8000) != 0;
            SetPeek(wantPeek);

            // Outside the pill/bubbles/pet/tray: let the desktop through without fading the island.
            ApplyPassThrough(wantPeek || !over);
#if DEBUG
            if (Environment.GetEnvironmentVariable("DISLAND_HIT_LOG") is { Length: > 0 } hlog) System.IO.File.WriteAllText(hlog, $"cursor=({c.X},{c.Y}) over={over} pill={IsCursorOverPill()} pass={_passThrough} hover={_hoverTimer.IsEnabled} supp={_hoverSuppressed} peek={_peeking} exp={_state.IsExpanded} ex=0x{NativeMethods.GetExStyle(new WindowInteropHelper(this).Handle):X} rgn-w={_width.Value:0}x{_height.Value:0}");
#endif

            if (over && !_cursorOverChrome)
            {
                _cursorOverChrome = true;
                if (_settings.ExpandOnHover && !_state.IsExpanded && !_hoverSuppressed) _hoverTimer.Start();
            }
            else if (!over && _cursorOverChrome)
            {
                _cursorOverChrome = false;
                _hoverTimer.Stop();
                _hoverSuppressed = false;
            }
            // Cursor slid from pet/bubble onto the pill: re-arm hover (edge trigger alone misses this).
            else if (over && _cursorOverChrome && _settings.ExpandOnHover && !_state.IsExpanded && !_hoverSuppressed
                     && !_hoverTimer.IsEnabled && IsCursorOverPill())
            {
                _hoverTimer.Start();
            }
        }
        catch
        {
            // Never let a hit-test glitch kill the timer — that would leave the dead zone stuck on.
        }
    }

    private void ApplyPassThrough(bool pass)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        var ex = NativeMethods.GetExStyle(hwnd);
        var has = (ex & NativeMethods.WS_EX_TRANSPARENT) != 0;
        // Re-apply if WPF/compositor cleared the bit even when our flag still matches.
        if (pass == _passThrough && pass == has) return;
        _passThrough = pass;
        NativeMethods.SetExStyle(hwnd, pass ? ex | NativeMethods.WS_EX_TRANSPARENT : ex & ~(long)NativeMethods.WS_EX_TRANSPARENT);
        // Without FRAMECHANGED, WS_EX_TRANSPARENT often doesn't take effect on layered WPF windows.
        NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER
            | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);
    }

    private void SetPeek(bool peek)
    {
        if (peek == _peeking) return;
        _peeking = peek;
        if (peek) SetExpanded(false);
        // the blur/glass window sits under the island; it must go away too, or the screen stays frosted
        if (_gpuActive) _gpuBlur?.SetVisible(!peek);
        if (!IslandHidden) FadeRoot(peek ? 0.12 : 1, peek ? 120 : 180);
    }

    private void OnRootMouseEnter(object sender, MouseEventArgs e)
    {
        // Hover expand is also started from HitTestTick when the cursor enters chrome from
        // pass-through (MouseEnter never fires while WS_EX_TRANSPARENT is set).
        if (_settings.ExpandOnHover && !_state.IsExpanded && !_hoverSuppressed) _hoverTimer.Start();
    }

    private void OnRootMouseLeave(object sender, MouseEventArgs e)
    {
        _hoverTimer.Stop();
        _hoverSuppressed = false;
    }

    private void OnRootMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _hoverTimer.Stop();

        if (!_state.IsExpanded && _state.Transient == IslandView.TimerDone)
        {
            _state.DismissTransient(); // also silences a ringing alarm
            return;
        }

        // "Copied <path/link/command>": one click does the offered action instead of expanding.
        if (!_state.IsExpanded && _state.Transient == IslandView.Info && _infoAction is { } act)
        {
            _infoAction = null;
            _hoverSuppressed = true;
            _state.DismissTransient();
            act();
            return;
        }

        // Like tapping on iPhone: a click on the collapsed music activity (or its bubble) opens the
        // music app instead of expanding; hovering still expands.
        if (!_state.IsExpanded && _settings.ClickOpensMediaApp && _state.Transient is null
            && ((_currentView == MediaView && e.OriginalSource is DependencyObject source && !IsInside(source, ActivityBubble))
                || (_state.SecondaryView == IslandView.Media && e.OriginalSource is DependencyObject b && IsInside(b, ActivityBubble))))
        {
            _hoverSuppressed = true;
            OpenMediaApp();
            return;
        }

        if (_state.IsExpanded)
        {
            // Don't let the hover timer immediately re-open what the user just closed.
            _hoverSuppressed = true;
            SetExpanded(false);
        }
        else
        {
            SetExpanded(true);
        }
    }

    private static bool IsInside(DependencyObject element, DependencyObject container)
    {
        for (var d = element; d is not null; d = VisualTreeHelper.GetParent(d))
            if (d == container) return true;
        return false;
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e) => OpenSettings();

    private void OpenSettings(string? section = null)
    {
        _hoverTimer.Stop();
        // Settings is about to take focus — don't bounce it to the previous app first (visible jitter).
        if (_typing) EndTyping(restoreFocus: false);
        SetExpanded(false);
        SettingsRequested?.Invoke(section);
    }

    private void SetExpanded(bool expanded)
    {
        _msOutside = 0;
        if (!expanded) EndTyping(restoreFocus: true);
        if (expanded)
        {
            _leavePoll.Start();
            _progressTimer.Start();
        }
        else
        {
            _leavePoll.Stop();
            _progressTimer.Stop();
        }
        var changed = _state.IsExpanded != expanded;
        if (changed && !expanded) _collapsedAt = DateTime.Now;
        if (changed && expanded && _settings.ReturnHomeSeconds > 0 && _collapsedAt != default && _page != ExpandedPage.Home
            && (DateTime.Now - _collapsedAt).TotalSeconds >= _settings.ReturnHomeSeconds)
            ShowPage(ExpandedPage.Home, animate: false);
        // Opening while (or just after) an alert is shown goes to that alert's page.
        if (expanded && changed && _alertPage is { } alertPage && DateTime.Now < _alertPageUntil
            && AvailablePages().Contains(alertPage))
            ShowPage(alertPage, animate: false);
        _alertPage = null;
        if (!expanded && changed && (_calendarSelected is not null || _calendarMonth != new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1)))
        {
            // Next time the calendar opens on this month's upcoming list.
            _calendarSelected = null;
            _calendarMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            BuildCalendar();
        }
        _state.IsExpanded = expanded;
        // Fold Alarm/Timer/Stopwatch when the island closes so the next open isn't still "in" that mode.
        if (changed && !expanded) FoldClockMode();
        if (expanded) HideTray();
        if (expanded) ArmDock();
        UpdateIdleWeatherBubble();
        UpdateMediaBubbles();
        if (expanded) HideCarry();
        if (changed) UpdatePrivacyIndicators(); // the dot hides while expanded (the chip shows instead)
        UpdateWallpaperThumb();
        UpdateMotionPlayback();
        if (changed && _settings.SolidWhenExpanded && _settings.AdaptiveBackground) ApplyTheme();
    }

    /// <summary>
    /// The window is mostly transparent click-through space, so WM_MOUSELEAVE isn't always reliable;
    /// poll the cursor against the pill's target rectangle while expanded.
    /// </summary>
    private void OnLeavePoll(object? sender, EventArgs e)
    {
        // Typing in a note: stay open wherever the mouse goes, until the user clicks elsewhere or presses Esc.
        // Typing keeps it open while keys are still being pressed and the island still has the keyboard;
        // once you stop (or click into another app) it collapses like normal.
        var stillTyping = _typing && IsActive && Environment.TickCount64 - _lastKey < 8000;
        // Short hotkey grace, or Clara still streaming a reply (so you can look away and still see it land).
        // Idle Clara / pending screen / "recent activity" do NOT pin the island — that was the 30–40s hostage.
        var hotkeyHold = DateTime.UtcNow < _hotkeyHoldUntil;
        var claraStreaming = _state.IsExpanded && _page == ExpandedPage.Assistant && _assistant.KeepOpen;
        if (stillTyping || hotkeyHold || claraStreaming || IsCursorOverPill())
        {
            _msOutside = 0;
            return;
        }

        _msOutside += LeavePollMs;
        if (_msOutside >= _settings.CollapseDelayMs) SetExpanded(false);
    }

    private bool IsCursorOverPill()
    {
        if (!NativeMethods.GetCursorPos(out var pt)) return true;
        // Same screen-space AABB as OverInteractiveChrome — PointFromScreen disagreed with the
        // painted pill after LayoutTransform/DPI and made hover expand fail while hit-test said "over".
        var w = _width.Value;
        var h = _height.Value;
        if (w <= 1 || h <= 1) return false;
        var x = (BaseWidth - w) / 2;
        var topLeft = Root.PointToScreen(new Point(x, PillTop));
        var bottomRight = Root.PointToScreen(new Point(x + w, PillTop + h));
        const double slop = 6;
        return pt.X >= topLeft.X - slop && pt.X <= bottomRight.X + slop
            && pt.Y >= topLeft.Y - slop && pt.Y <= bottomRight.Y + slop;
    }

    // ---------------------------------------------------------------- to-do and notes

    private void InitNotes()
    {
        _notes.Changed += BuildTodoList;
        NoteBox.Text = _notes.Note;
        UpdateNoteStatus();
        BuildTodoList();
        Deactivated += (_, _) => EndTyping(restoreFocus: false); // clicked into another app
    }

    private void BuildTodoList()
    {
        TodoList.Children.Clear();
        var secondary = (Brush)FindResource("Secondary");
        var green = (Brush)FindResource("Green");
        foreach (var item in _notes.Todos)
        {
            var id = item.Id;
            var row = new Grid { Margin = new Thickness(0, 1, 0, 1), Background = Brushes.Transparent };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // Check circle: an outline when open, a filled green tick when done.
            var check = new Button
            {
                Style = (Style)FindResource("IconButton"),
                Width = 30,
                Height = 30,
                VerticalAlignment = VerticalAlignment.Top,
                ToolTip = item.Done ? "Mark as not done" : "Mark as done",
                Content = item.Done
                    ? new Grid
                    {
                        Children =
                        {
                            new Ellipse { Width = 18, Height = 18, Fill = green },
                            new TextBlock { Style = (Style)FindResource("Glyph"), Text = "", FontSize = 10, Foreground = Brushes.Black },
                        },
                    }
                    : new Ellipse { Width = 18, Height = 18, Stroke = item.Priority == 2 ? new SolidColorBrush(Color.FromRgb(0xFF, 0x45, 0x3A)) : item.Priority == 1 ? new SolidColorBrush(Color.FromRgb(0xFF, 0x9F, 0x0A)) : secondary, StrokeThickness = item.Priority > 0 ? 2.2 : 1.5 },
            };
            var done = !item.Done;
            check.Click += (_, _) => _notes.SetDone(id, done);
            row.Children.Add(check);

            var text = new TextBlock
            {
                Text = item.Text,
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(6, 6, 6, 6),
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = item.Done ? secondary : Brushes.White,
                TextDecorations = item.Done ? TextDecorations.Strikethrough : null,
            };
            if (!item.Done && item.Priority > 0)
                text.Inlines.Add(new System.Windows.Documents.Run(item.Priority == 2 ? "  urgent" : "  high") { FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(item.Priority == 2 ? Color.FromRgb(0xFF, 0x45, 0x3A) : Color.FromRgb(0xFF, 0x9F, 0x0A)) });
            Grid.SetColumn(text, 1);
            row.Children.Add(text);

            // Delete appears on hover, so the list stays calm.
            var delete = new Button
            {
                Style = (Style)FindResource("IconButton"),
                Width = 28,
                Height = 28,
                Opacity = 0,
                VerticalAlignment = VerticalAlignment.Top,
                ToolTip = "Delete",
                Content = new TextBlock { Style = (Style)FindResource("Glyph"), Text = "", FontSize = 10, Foreground = secondary },
            };
            delete.Click += (_, _) => _notes.Remove(id);
            row.MouseEnter += (_, _) => delete.Opacity = 1;
            row.MouseLeave += (_, _) => delete.Opacity = 0;
            Grid.SetColumn(delete, 2);
            row.Children.Add(delete);
            TodoList.Children.Add(row);
        }

        var open = _notes.OpenCount;
        var finished = _notes.DoneCount;
        TodoEmpty.Visibility = open == 0 && finished == 0 ? Visibility.Visible : Visibility.Collapsed;
        TodoFooter.Visibility = open + finished > 0 ? Visibility.Visible : Visibility.Collapsed;
        TodoCount.Text = open == 0 ? "All done" : finished == 0 ? $"{open} to do" : $"{open} to do · {finished} done";
        TodoClearDone.Visibility = finished > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (IsLoaded && _state.IsExpanded && _page == ExpandedPage.Todo) Render(); // height may change
    }

    private void OnTodoInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            if (_notes.Add(TodoInput.Text))
            {
                TodoInput.Clear();
                TodoScroller.ScrollToEnd(); // new tasks go to the end of the open ones
            }
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            EndTyping(restoreFocus: true);
        }
    }

    private void OnTodoInputChanged(object sender, TextChangedEventArgs e) =>
        TodoPlaceholder.Visibility = TodoInput.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void OnTodoClearDoneClick(object sender, RoutedEventArgs e) => _notes.ClearDone();

    private void OnNoteChanged(object sender, TextChangedEventArgs e)
    {
        _notes.Note = NoteBox.Text;
        UpdateNoteStatus();
    }

    private void UpdateNoteStatus()
    {
        var length = NoteBox.Text.Length;
        NotePlaceholder.Visibility = length == 0 ? Visibility.Visible : Visibility.Collapsed;
        NoteStatus.Text = length == 0 ? "Saved on this PC as you type" : $"{length:N0} characters · saved on this PC";
        ResetNoteClear();
    }

    private void OnNoteKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        EndTyping(restoreFocus: true);
    }

    private void OnNoteCopyClick(object sender, RoutedEventArgs e)
    {
        if (NoteBox.Text.Length == 0) return;
        try { Clipboard.SetText(NoteBox.Text); }
        catch (Exception) { return; /* clipboard busy */ }
        ShowInfo(TransientPriority.Clipboard, 300, "", "Note copied", null, seconds: 1.5);
    }

    // Clearing asks for a second click ("Click again to clear") within 3 seconds.
    private DispatcherTimer? _noteClearArm;

    private void OnNoteClearClick(object sender, RoutedEventArgs e)
    {
        if (NoteBox.Text.Length == 0) return;
        if (_noteClearArm is null)
        {
            NoteClearButton.Content = "Click again to clear";
            _noteClearArm = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _noteClearArm.Tick += (_, _) => ResetNoteClear();
            _noteClearArm.Start();
            return;
        }
        NoteBox.Clear(); // Ctrl+Z in the note brings it back while typing continues
        _notes.Flush();
        ResetNoteClear();
    }

    private void ResetNoteClear()
    {
        _noteClearArm?.Stop();
        _noteClearArm = null;
        NoteClearButton.Content = "Clear";
    }

    // Clicking a field's padding (not just the text box itself) starts typing too.
    private void OnTodoFieldMouseDown(object sender, MouseButtonEventArgs e)
    {
        BeginTyping(TodoInput);
        e.Handled = true;
    }

    private void OnNoteFieldMouseDown(object sender, MouseButtonEventArgs e)
    {
        BeginTyping(NoteBox);
        NoteBox.CaretIndex = NoteBox.Text.Length;
        e.Handled = true;
    }

    private void OnTypingBoxMouseDown(object sender, MouseButtonEventArgs e) => BeginTyping((TextBox)sender);

    /// <summary>Clicks on these pages don't collapse the island (Root's click handler would).</summary>
    private void OnTypingPageMouseUp(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private bool _typing;
    private IntPtr _foregroundBeforeTyping;

    /// <summary>
    /// The island never takes the keyboard (WS_EX_NOACTIVATE), so clicking it doesn't pull focus from
    /// the user's app. To type into a note it becomes a normal, activatable window while a text box is
    /// in use, then gives the keyboard back to the app that had it (Esc, collapsing, hiding), or simply
    /// lets go when the user clicks into another app.
    /// </summary>
    private void BeginTyping(TextBox box)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        if (!_typing)
        {
            _typing = true;
            var foreground = NativeMethods.GetForegroundWindow();
            _foregroundBeforeTyping = foreground == hwnd ? IntPtr.Zero : foreground;
            NativeMethods.SetExStyle(hwnd, NativeMethods.GetExStyle(hwnd) & ~NativeMethods.WS_EX_NOACTIVATE);
            _hoverTimer.Stop();
        }
        // Allowed: this process just received the mouse click (Windows' foreground rules).
        NativeMethods.SetForegroundWindow(hwnd);
        Activate();
        box.Focus();
        Keyboard.Focus(box);
    }

    private void EndTyping(bool restoreFocus)
    {
        if (!_typing) return;
        _typing = false;
        _notes.Flush();
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        FocusManager.SetFocusedElement(this, null);
        Keyboard.ClearFocus();
        NativeMethods.SetExStyle(hwnd, NativeMethods.GetExStyle(hwnd) | NativeMethods.WS_EX_NOACTIVATE);
        if (restoreFocus && NativeMethods.GetForegroundWindow() == hwnd
            && _foregroundBeforeTyping != IntPtr.Zero && NativeMethods.IsWindow(_foregroundBeforeTyping))
            NativeMethods.SetForegroundWindow(_foregroundBeforeTyping);
        _foregroundBeforeTyping = IntPtr.Zero;
        KeepOnTop(); // activation can reorder the topmost band
    }

    // ---------------------------------------------------------------- clock

    private string? _clockWeatherKey;
    private string? _clockStyleKey;

    private void UpdateClock()
    {
        var now = DateTime.Now;
        var seconds = _settings.ShowSeconds;

        // Wake exactly at the next second/minute boundary instead of every second: without seconds
        // shown, the clock does one update per minute.
        var next = seconds
            ? now.AddTicks(TimeSpan.TicksPerSecond - now.Ticks % TimeSpan.TicksPerSecond)
            : now.AddTicks(TimeSpan.TicksPerMinute - now.Ticks % TimeSpan.TicksPerMinute);
        _clockTimer.Interval = next - now + TimeSpan.FromMilliseconds(15);

        var time = _settings.ClockFormat switch
        {
            ClockFormat.TwelveHour => now.ToString(seconds ? "h:mm:ss tt" : "h:mm tt"),
            ClockFormat.TwentyFourHour => now.ToString(seconds ? "HH:mm:ss" : "HH:mm"),
            _ => now.ToString(seconds ? "T" : "t"),
        };

        var timeSizeMoon = 14.0;
        var minimal = _settings.IdleStyle == IdleStyle.Minimal;
        var style = _settings.ClockStyle;
        var showDate = _settings.ShowDateWhenIdle && style is ClockStyle.Classic or ClockStyle.Stacked or ClockStyle.Analog;
        var idleText = showDate ? $"{now:ddd d MMM}   {time}" : time;
        var weather = _settings.WeatherInIdlePill ? _weather.Current : null;
        var weatherKey = weather is null ? null : $"{weather.Kind}|{weather.IsDay}|{Degrees(weather.Temperature)}";
        var visibility = minimal ? Visibility.Collapsed : Visibility.Visible;
        var styleKey = $"{style}|{_settings.ClockFont}|{_settings.ClockLook}|{showDate}|{_settings.WeatherSeparate}|{minimal}|{Quiet}";
        if (idleText == ClockText.Text && styleKey == _clockStyleKey && visibility == ClockRow.Visibility && time == BigTime.Text
            && weatherKey == _clockWeatherKey)
            return;
        _clockStyleKey = styleKey;

        ClockRow.Visibility = visibility;
        BigTime.Text = time;
        BigTime.Look = _settings.ClockLook;
        var (bigFamily, bigStretch) = ClockFontParts(_settings.ClockFont);
        BigTime.FontFamily = new FontFamily($"{bigFamily}, Segoe UI Variable, Segoe UI");
        BigTime.FontStretch = bigStretch;
        BigTime.FontSize = bigStretch == FontStretches.Condensed ? 56 : 44;
        BigTime.FontWeight = _settings.ClockLook == ClockLook.Solid ? FontWeights.Light : FontWeights.SemiBold;
        DateText.Text = now.ToString("dddd, MMMM d");

        // The idle clock in the chosen style and font: date quiet, time bold.
        var (pillFamily, pillStretch) = ClockFontParts(_settings.ClockFont);
        ClockText.FontFamily = new FontFamily($"{pillFamily}, Segoe UI Variable, Segoe UI");
        ClockText.FontStretch = pillStretch;
        ClockText.Inlines.Clear();
        if (Quiet) ClockText.Inlines.Add(new System.Windows.Documents.Run("\u263E  ") { FontSize = timeSizeMoon, Foreground = (Brush)FindResource("Secondary") });
        var secondaryBrush = (Brush)FindResource("Secondary");
        var timeSize = style == ClockStyle.Big ? 18.0 : 14.5;
        ClockFace.Visibility = style == ClockStyle.Analog ? Visibility.Visible : Visibility.Collapsed;
        if (style == ClockStyle.Analog)
        {
            ClockHourRot.Angle = (now.Hour % 12 + now.Minute / 60.0) * 30;
            ClockMinuteRot.Angle = now.Minute * 6;
        }
        if (style == ClockStyle.Stacked)
        {
            ClockText.TextAlignment = TextAlignment.Center;
            ClockText.Inlines.Add(TimeInline(time, 15, FontWeights.SemiBold));
            if (_settings.ShowDateWhenIdle)
            {
                ClockText.Inlines.Add(new System.Windows.Documents.LineBreak());
                ClockText.Inlines.Add(new System.Windows.Documents.Run(now.ToString("ddd d MMM")) { FontSize = 10.5, Foreground = secondaryBrush, FontWeight = FontWeights.Medium });
            }
        }
        else
        {
            ClockText.TextAlignment = TextAlignment.Left;
            if (showDate)
            {
                ClockText.Inlines.Add(new System.Windows.Documents.Run(now.ToString("ddd d MMM")) { Foreground = secondaryBrush, FontSize = 12.5, FontWeight = FontWeights.Medium });
                ClockText.Inlines.Add(new System.Windows.Documents.Run("   "));
            }
            ClockText.Inlines.Add(TimeInline(time, timeSize, style == ClockStyle.Big ? FontWeights.Light : FontWeights.SemiBold));
        }

        // "| icon 26°" after the time (only when the weather isn't in its own bubble); icon rebuilt when the condition changes.
        if (weatherKey != _clockWeatherKey)
        {
            if (weather is not null && _clockWeatherKey?.StartsWith($"{weather.Kind}|{weather.IsDay}|") != true)
                ClockWeatherIcon.Child = WeatherIcons.Create(weather.Kind, weather.IsDay, 18);
            _clockWeatherKey = weatherKey;
            ClockWeatherTemp.Text = weather is null ? "" : Degrees(weather.Temperature);
        }
        ClockWeather.Visibility = weather is null || _settings.WeatherSeparate ? Visibility.Collapsed : Visibility.Visible;
        UpdateIdleWeatherBubble();

        // Size the idle pill to its text so seconds/date never clip.
        double width, height;
        if (minimal)
        {
            (width, height) = (110, 26);
        }
        else
        {
            ClockRow.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            (width, height) = (Math.Max(style == ClockStyle.TimeOnly ? 110 : 150, Math.Ceiling(ClockRow.DesiredSize.Width) + 44), style switch { ClockStyle.Stacked => 44, ClockStyle.Big => 40, _ => 34 });
        }

        if (Math.Abs(ClockView.Width - width) < 0.5 && Math.Abs(ClockView.Height - height) < 0.5) return;
        ClockView.Width = width;
        ClockView.Height = height;
        if (IsLoaded && _currentView == ClockView && !_state.IsExpanded) Render();
    }

    // ---------------------------------------------------------------- volume / brightness OSD

    /// <summary>A quick "boing": the element swells and settles back with a spring.</summary>
    private static void PopElement(FrameworkElement element, double from)
    {
        if (element.RenderTransform is not ScaleTransform scale)
        {
            scale = new ScaleTransform(1, 1);
            element.RenderTransformOrigin = new Point(0.5, 0.5);
            element.RenderTransform = scale;
        }
        var pop = new DoubleAnimation(from, 1, TimeSpan.FromMilliseconds(520)) { EasingFunction = new ElasticEase { EasingMode = EasingMode.EaseOut, Oscillations = 2, Springiness = 4 } };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
    }

    /// <summary>A little side-to-side shake (muted, blocked, error).</summary>
    private static void ShakeElement(FrameworkElement element)
    {
        var group = element.RenderTransform as TransformGroup;
        if (group is null)
        {
            var scale = element.RenderTransform as ScaleTransform ?? new ScaleTransform(1, 1);
            group = new TransformGroup { Children = { scale, new TranslateTransform() } };
            element.RenderTransformOrigin = new Point(0.5, 0.5);
            element.RenderTransform = group;
        }
        if (group.Children.OfType<TranslateTransform>().FirstOrDefault() is not { } shift) return;
        var shake = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(360) };
        foreach (var (pct, x) in new[] { (0.15, -3.5), (0.35, 3.5), (0.55, -2.5), (0.75, 2), (1.0, 0) })
            shake.KeyFrames.Add(new EasingDoubleKeyFrame(x, KeyTime.FromPercent(pct)));
        shift.BeginAnimation(TranslateTransform.XProperty, shake);
    }

    private bool _mediaVolumeUi;
    private bool _mediaVolumeOpen;
    private bool _mediaVolumeDragging;
    private readonly DispatcherTimer _mediaVolumeCollapse = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private const double MediaVolumeSliderIdeal = 180;

    private void OnVolumeChanged(float level, bool muted)
    {
        SyncMediaVolumeUi(level, muted);
        // While Home is open, the inline chip is enough — don't steal the view with the OSD pill.
        if (!_state.IsExpanded) ShowVolume(level, muted);
    }

    private void ShowVolume(float level, bool muted)
    {
        var glyph = muted || level <= 0.001 ? ""
            : level < 0.34 ? ""
            : level < 0.67 ? ""
            : "";
        ShowOsd(IslandView.Volume, level, glyph, dimmed: muted);
    }

    private void SyncMediaVolumeUi(float level, bool muted)
    {
        if (MediaVolumeSlider is null || MediaVolumeGlyph is null) return;
        var glyph = muted || level <= 0.001 ? "\uE74F"
            : level < 0.34 ? "\uE993"
            : level < 0.67 ? "\uE994"
            : "\uE995";
        var changed = MediaVolumeGlyph.Text != glyph;
        _mediaVolumeUi = true;
        MediaVolumeSlider.Value = muted ? 0 : Math.Clamp(level, 0, 1);
        MediaVolumeGlyph.Text = glyph;
        _mediaVolumeUi = false;
        if (changed) PopElement(MediaVolumeGlyph, 1.22);
    }

    private void OnMediaVolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_mediaVolumeUi || !IsLoaded) return;
        _volume.SetLevel((float)e.NewValue);
    }

    private void OnMediaMuteClick(object sender, RoutedEventArgs e) => _volume.ToggleMute();

    private void OnMediaVolumeChipEnter(object sender, MouseEventArgs e)
    {
        _mediaVolumeCollapse.Stop();
        SetMediaVolumeExpanded(true);
    }

    private void OnMediaVolumeChipLeave(object sender, MouseEventArgs e)
    {
        if (_mediaVolumeDragging) return;
        // Tiny delay so the spring doesn't fight a quick re-enter (iOS Control Center habit).
        _mediaVolumeCollapse.Stop();
        _mediaVolumeCollapse.Start();
    }

    private void OnMediaVolumeSliderDown(object sender, MouseButtonEventArgs e) => _mediaVolumeDragging = true;

    private void OnMediaVolumeSliderUp(object sender, MouseEventArgs e)
    {
        _mediaVolumeDragging = false;
        if (!MediaVolumeChip.IsMouseOver) SetMediaVolumeExpanded(false);
    }

    private void WireMediaVolumeChip()
    {
        _mediaVolumeCollapse.Tick += (_, _) =>
        {
            _mediaVolumeCollapse.Stop();
            if (!_mediaVolumeDragging && !MediaVolumeChip.IsMouseOver) SetMediaVolumeExpanded(false);
        };
    }

    /// <summary>
    /// Speaker → long pill growing left + right. Track width is cubic only (never BackEase).
    /// Jelly lives on <see cref="MediaVolumePillGlass"/> alone so the white slider can't look like it overshoots.
    /// </summary>
    private void SetMediaVolumeExpanded(bool open)
    {
        if (MediaVolumeSliderHost is null || MediaVolumeChipShift is null || open == _mediaVolumeOpen) return;
        _mediaVolumeOpen = open;

        var from = MediaVolumeSliderHost.Width;
        if (double.IsNaN(from) || from < 0) from = 0;

        var to = 0.0;
        var push = 0.0;
        if (open)
        {
            try
            {
                MediaVolumeChipShift.BeginAnimation(TranslateTransform.XProperty, null);
                var shiftNow = MediaVolumeChipShift.X;
                MediaVolumeChipShift.X = 0;
                var iconW = (MediaMuteButton?.ActualWidth > 0 ? MediaMuteButton.ActualWidth : 28) + 8;
                var chipLeft = MediaVolumeChip.TranslatePoint(new Point(0, 0), MediaSection).X;
                var prevLeft = PrevButton.TranslatePoint(new Point(0, 0), MediaSection).X;
                var leftRoom = Math.Max(0, chipLeft - 2);
                var rightRoom = Math.Max(0, prevLeft - chipLeft - iconW - 6);
                var budget = Math.Min(MediaVolumeSliderIdeal, leftRoom + rightRoom);
                push = -Math.Min(leftRoom, budget * 0.42);
                to = Math.Clamp(budget, 120, MediaVolumeSliderIdeal);
                if (shiftNow != 0) MediaVolumeChipShift.X = shiftNow;
            }
            catch (Exception)
            {
                to = MediaVolumeSliderIdeal;
                push = -36;
            }
        }

        var time = TimeSpan.FromMilliseconds(open ? 420 : 200);
        var trackEase = new CubicEase { EasingMode = open ? EasingMode.EaseOut : EasingMode.EaseIn };
        var target = to;
        var width = new DoubleAnimation(from, target, time) { EasingFunction = trackEase };
        width.Completed += (_, _) =>
        {
            MediaVolumeSliderHost.BeginAnimation(FrameworkElement.WidthProperty, null);
            MediaVolumeSliderHost.Width = _mediaVolumeOpen ? target : 0;
            // Always park glass scale at 1 so a mid-flight leave can't leave the pill "stuck big".
            if (MediaVolumePillScale is not null)
            {
                MediaVolumePillScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                MediaVolumePillScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                MediaVolumePillScale.ScaleX = 1;
                MediaVolumePillScale.ScaleY = 1;
            }
        };
        var shift = new DoubleAnimation(MediaVolumeChipShift.X, push, time) { EasingFunction = trackEase };
        var fade = new DoubleAnimation(MediaVolumeSlider.Opacity, open ? 1 : 0, TimeSpan.FromMilliseconds(open ? 120 : 80))
        {
            BeginTime = open ? TimeSpan.FromMilliseconds(15) : TimeSpan.Zero,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };

        if (MediaVolumePillScale is not null)
        {
            MediaVolumePillScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            MediaVolumePillScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            MediaVolumePillScale.ScaleX = 1;
            MediaVolumePillScale.ScaleY = 1;
            if (open)
            {
                // Glass-only jelly — content StackPanel is not scaled, so the thumb stays inside.
                var pop = new DoubleAnimationUsingKeyFrames();
                pop.KeyFrames.Add(new DiscreteDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
                pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.14, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(120)),
                    new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.85 }));
                pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(400)),
                    new ElasticEase { EasingMode = EasingMode.EaseOut, Oscillations = 2, Springiness = 3.2 }));
                MediaVolumePillScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
                MediaVolumePillScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
            }
        }

        MediaVolumeSliderHost.BeginAnimation(FrameworkElement.WidthProperty, width);
        MediaVolumeChipShift.BeginAnimation(TranslateTransform.XProperty, shift);
        MediaVolumeSlider.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    private void ShowBrightness(int level) => ShowOsd(IslandView.Brightness, level / 100.0, "", dimmed: false);

    private void ShowOsd(IslandView kind, double level, string glyph, bool dimmed)
    {
        level = Math.Clamp(level, 0, 1);
        OsdIcon.Text = glyph;
        OsdPercent.Text = ((int)Math.Round(level * 100)).ToString();
        _osdDimmed = dimmed;
        OsdFill.Background = dimmed
            ? (Brush)FindResource("Secondary")
            : _accent is { } accent ? new SolidColorBrush(accent) : Brushes.White;

        var fill = (ScaleTransform)OsdFill.RenderTransform;
        var before = fill.ScaleX;
        var trackWidth = Math.Max(40, OsdTrack.ActualWidth > 0 ? OsdTrack.ActualWidth : 190);
        if (_currentView == OsdView)
        {
            // iOS-like motion: the fill and its thumb chase the new level with a small spring, the thumb stretches along the
            // direction of travel, and the icon and number pop
            var time = TimeSpan.FromMilliseconds(520);
            var spring = new ElasticEase { EasingMode = EasingMode.EaseOut, Oscillations = 1, Springiness = 6 };
            fill.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(level, time) { EasingFunction = spring });
            OsdKnobShift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(level * trackWidth, time) { EasingFunction = spring });
            var stretch = new DoubleAnimationUsingKeyFrames();
            stretch.KeyFrames.Add(new EasingDoubleKeyFrame(1.0 + Math.Min(0.7, Math.Abs(level - before) * 6), KeyTime.FromPercent(0.18)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            stretch.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromPercent(1)) { EasingFunction = new ElasticEase { EasingMode = EasingMode.EaseOut, Oscillations = 1, Springiness = 5 } });
            stretch.Duration = time;
            OsdKnobScale.BeginAnimation(ScaleTransform.ScaleXProperty, stretch);
            PopElement(OsdIcon, 1.3);
            PopElement(OsdPercent, 1.18);
            if (dimmed) ShakeElement(OsdIcon);
        }
        else
        {
            fill.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            fill.ScaleX = level;
            OsdKnobShift.BeginAnimation(TranslateTransform.XProperty, null);
            OsdKnobShift.X = level * trackWidth;
            PopElement(OsdIcon, 1.3);
        }

        _state.ShowTransient(kind, TransientPriority.Osd, TimeSpan.FromSeconds(_settings.OsdSeconds));
    }

    private void OnVolumeKey(int vk)
    {
        switch (vk)
        {
            case NativeMethods.VK_VOLUME_UP: _volume.StepUp(); break;
            case NativeMethods.VK_VOLUME_DOWN: _volume.StepDown(); break;
            case NativeMethods.VK_VOLUME_MUTE: _volume.ToggleMute(); break;
        }
        // Show even when nothing changed (e.g. already at 100%), like the native flyout does.
        ShowVolume(_volume.Level, _volume.Muted);
    }

    // ---------------------------------------------------------------- battery

    private const double BatteryFillMax = 22;

    private void OnBatteryAlert(BatteryAlert alert, int percent)
    {
        if (alert is BatteryAlert.Low or BatteryAlert.Critical) _pet.React(PetEvent.LowBattery);
        var green = (Brush)FindResource("Green");
        var orange = (Brush)FindResource("Orange");
        var red = new SolidColorBrush(Color.FromRgb(0xFF, 0x45, 0x3A));
        var low = percent <= BatteryService.LowThreshold;

        var (title, accent, priority) = alert switch
        {
            BatteryAlert.PluggedIn => ("Charging", green, TransientPriority.Battery),
            BatteryAlert.Unplugged => ("On battery", low ? red : (Brush)Brushes.White, TransientPriority.Battery),
            BatteryAlert.Low => ("Low battery", orange, TransientPriority.LowBattery),
            _ => ("Battery critically low", red, TransientPriority.LowBattery),
        };

        BatteryTitle.Text = title;
        BatteryBolt.Visibility = alert == BatteryAlert.PluggedIn ? Visibility.Visible : Visibility.Collapsed;
        BatteryPercent.Text = $"{percent}%";
        BatteryPercent.Foreground = accent;
        BatteryFill.Background = accent;

        var target = Math.Max(2, BatteryFillMax * percent / 100.0);
        if (alert == BatteryAlert.PluggedIn)
        {
            // Fill sweeps up to the current level as the pill opens.
            BatteryFill.BeginAnimation(WidthProperty, new DoubleAnimation(2, target, TimeSpan.FromMilliseconds(700))
            {
                BeginTime = TimeSpan.FromMilliseconds(150),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            });
        }
        else
        {
            BatteryFill.BeginAnimation(WidthProperty, null);
            BatteryFill.Width = target;
        }

        _state.ShowTransient(IslandView.Battery, priority, TimeSpan.FromSeconds(_settings.AlertSeconds));
    }

    // ---------------------------------------------------------------- scenario-specific widths

    private static double NaturalWidth(TextBlock t, double max)
    {
        if (string.IsNullOrEmpty(t.Text) || t.Visibility == Visibility.Collapsed) return 0;
        var saved = t.MaxWidth;
        t.MaxWidth = double.PositiveInfinity;
        t.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        t.MaxWidth = saved;
        return Math.Min(max, Math.Ceiling(t.DesiredSize.Width));
    }

    /// <summary>Info alerts hug their text: icon + title + detail + breathing room (never the old fixed stretch).</summary>
    private double FitInfoWidth(double requested)
    {
        var title = NaturalWidth(InfoTitle, 260);
        var detail = NaturalWidth(InfoDetail, 190);
        var glyph = string.IsNullOrEmpty(InfoGlyph.Text) ? 0 : 20;
        var width = 18 + glyph + 10 + title + (detail > 0 ? 14 + detail : 0) + 20 + 8;
        return Math.Clamp(width, 150, Math.Max(requested, 150) + 40);
    }

    /// <summary>Notifications: icon + the longer of title/body + the app name or Copy button, with room for the round ends.</summary>
    private double FitNotificationWidth()
    {
        var text = Math.Max(NaturalWidth(NotifTitle, 280), NaturalWidth(NotifBody, 280));
        double right = _pendingCode is not null ? 92 : Math.Max(NaturalWidth(NotifApp, 90), 57);
        var width = 13 + 32 + 11 + text + 14 + right + 26;
        return Math.Clamp(width, 270, 460);
    }

    // ---------------------------------------------------------------- info alerts

    /// <summary>Fills in and shows the shared info pill, unless a higher-priority alert is on screen.</summary>
    private void ShowInfo(int priority, double width, string glyph, string title, string? detail,
        Brush? detailBrush = null, Brush? glyphBrush = null, double? seconds = null)
    {
        // Hidden: nothing to show, and animating an invisible window would only cost CPU.
        if (IslandHidden || !_state.CanShowTransient(priority) || (Quiet && priority < TransientPriority.TimerDone)) return;
        _infoAction = null;
        InfoGlyph.Text = glyph;
        InfoGlyph.Foreground = glyphBrush ?? Brushes.White;
        InfoTitle.Text = title;
        InfoDetail.Text = detail ?? "";
        InfoDetail.Foreground = detailBrush ?? (Brush)FindResource("Secondary");
        InfoView.Width = FitInfoWidth(width);
        PopElement(InfoGlyph, 1.5);
        _state.ShowTransient(IslandView.Info, priority, TimeSpan.FromSeconds(seconds ?? _settings.AlertSeconds));
    }

    private void OnLockToggled(LockKey key, bool on) =>
        ShowInfo(TransientPriority.LockKey, 230,
            "", // keyboard
            key == LockKey.CapsLock ? "Caps Lock" : "Num Lock",
            on ? "On" : "Off",
            detailBrush: on ? (Brush)FindResource("Green") : null,
            seconds: Math.Min(_settings.AlertSeconds, 1.5));

    private void OnFocusChanged(bool on) =>
        ShowInfo(TransientPriority.Focus, 280, "", "Do Not Disturb", on ? "On" : "Off",
            detailBrush: on ? new SolidColorBrush(Color.FromRgb(0xBF, 0x5A, 0xF2)) : null,
            glyphBrush: on ? new SolidColorBrush(Color.FromRgb(0xBF, 0x5A, 0xF2)) : null);

    private void OnCopied(ClipboardEvent copy)
    {
        _lastCopy = copy;
        _pet.React(PetEvent.Copy);
        CarryCopy(copy);
        if (_settings.ClipboardHistoryEnabled) _clipHistory.CaptureCurrent();
        if (!_settings.CopyAlerts) return;
        if (_typing) return; // copying inside the island's own note: no alert over it
        // Screenshots land as images on the clipboard; don't shout "Copied" right after Win+Shift+S —
        // the snip UI already flashed, and the alert made it feel like the island vanished and came back.
        if (copy.Kind == ClipboardKind.Image) return;
        var (glyph, detail) = copy.Kind switch
        {
            ClipboardKind.Files => ("", copy.Preview),
            ClipboardKind.Text => ("", copy.Preview),
            _ => ("", null),
        };
        var hint = "";
        var action = copy.Kind == ClipboardKind.Text ? ClipboardAction(out hint) : copy.Kind == ClipboardKind.Files ? FileAction(out hint) : null;
        if (action is not null) detail = hint;
        ShowInfo(TransientPriority.Clipboard, 340, glyph, "Copied", detail, seconds: action is null ? Math.Min(_settings.AlertSeconds, 1.5) : 4);
        _infoAction = action; // set after ShowInfo, which clears any older one
    }

    /// <summary>Files copied in Explorer: click the pill to open the first one (a folder opens in Explorer).</summary>
    private static Action? FileAction(out string hint)
    {
        hint = "";
        try
        {
            var files = Clipboard.GetFileDropList();
            if (files.Count == 0 || files[0] is not { Length: > 0 } first) return null;
            hint = files.Count == 1 ? "Click to open" : $"Click to open first of {files.Count}";
            return () => OpenShell(first);
        }
        catch (Exception) { return null; }
    }
    private Action? _infoAction;

    private static readonly System.Text.RegularExpressions.Regex CommandLike = new(
        @"^(PS [A-Z]:\\[^>]*>\s*|[A-Z]:\\[^>]*>\s*|\$\s+)?(git|npm|npx|pnpm|yarn|dotnet|python3?|py|pip3?|winget|choco|scoop|cd|dir|ls|ping|curl|wget|ipconfig|netstat|tasklist|taskkill|sfc|dism|chkdsk|powershell|pwsh|cmd|node|cargo|go|docker|ssh|scp|get-\w+|set-\w+|invoke-\w+|start-process|remove-item|new-item)\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// What a click on the "Copied" pill can do with the text: open a copied file/folder path or link, or open a
    /// terminal for a copied command. The command is never run for the user: it stays on the clipboard to paste.
    /// </summary>
    private Action? ClipboardAction(out string hint)
    {
        hint = "";
        string text;
        try { text = Clipboard.GetText(); }
        catch (Exception) { return null; }
        text = text.Trim().Trim('"', '\'');
        if (text.Length is 0 or > 1000) return null;
        if (text.Contains('\n')) return CommandLike.IsMatch(text.TrimStart()) ? TerminalAction(out hint) : null;

        if ((text.Length > 2 && text[1] == ':' && char.IsLetter(text[0])) || text.StartsWith(@"\\"))
        {
            try
            {
                if (System.IO.Directory.Exists(text)) { hint = "Click to open folder"; return () => OpenShell(text); }
                if (System.IO.File.Exists(text)) { hint = "Click to open file"; return () => OpenShell(text); }
            }
            catch (Exception) { /* not a usable path */ }
        }
        if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && (uri.Scheme == "http" || uri.Scheme == "https") && !text.Contains(' '))
        {
            hint = "Click to open link";
            return () => OpenShell(text);
        }
        return CommandLike.IsMatch(text) ? TerminalAction(out hint) : null;
    }

    private static Action TerminalAction(out string hint)
    {
        hint = "Click to open terminal, then paste";
        return () =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("wt.exe") { UseShellExecute = true }); }
            catch (Exception) { OpenShell("powershell.exe"); }
        };
    }

    private static void OpenShell(string target)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception ex) { App.LogError(ex); }
    }
    private void OnPasteShortcut()
    {
        if (!_typing) ShowInfo(TransientPriority.Clipboard, 340, "", "Pasted",
            _lastCopy?.Kind == ClipboardKind.Image ? "Image" : _lastCopy?.Preview,
            seconds: Math.Min(_settings.AlertSeconds, 1.5));
    }

    private void OnDeviceChanged(DeviceEvent device)
    {
        if (device.Connected) _pet.React(PetEvent.Device);
        var glyph = device.Kind switch
        {
            DeviceKind.Headphones => "",
            DeviceKind.Speaker => "",
            DeviceKind.Mouse => "",
            DeviceKind.Keyboard => "",
            DeviceKind.GameController => "",
            DeviceKind.Phone => "",
            DeviceKind.Storage => "",
            DeviceKind.Monitor => "",
            DeviceKind.Camera => "",
            _ => "",
        };
        var secondary = (Brush)FindResource("Secondary");
        var status = device.Connected ? device.Battery is { } battery ? $"Connected · {battery}%" : "Connected" : "Disconnected";
        ShowInfo(TransientPriority.Device, 340, glyph, device.Name, status,
            detailBrush: device.Connected ? (Brush)FindResource("Green") : secondary,
            glyphBrush: device.Connected ? null : secondary);
    }

    // ---------------------------------------------------------------- notifications & calendar

    private ExpandedPage? _alertPage;
    private DateTime _alertPageUntil;

    /// <summary>Clicking / hovering the island soon after an alert opens the alert's page.</summary>
    private void SetAlertPage(ExpandedPage page, double seconds)
    {
        if (_state.IsExpanded) return;
        _alertPage = page;
        _alertPageUntil = DateTime.Now.AddSeconds(seconds + 3);
    }

    private void UpdateNotificationAndCalendarServices()
    {
        if (!IsLoaded) return;
#if DEBUG
        var skip = Environment.GetEnvironmentVariable("DISLAND_SKIP") ?? "";
        if (!skip.Contains("notif-only"))
#endif
        if (_settings.NotificationsEnabled) _notifications.Start();
        else _notifications.Stop();
#if DEBUG
        if (skip.Contains("calendar-only")) return;
#endif

        if (!_settings.CalendarEnabled)
        {
            _calendar.Stop();
            _calendarKey = null;
            return;
        }
        var key = $"{string.Join('\n', _settings.CalendarIcsUrls)}|{_settings.WindowsCalendar}|{_settings.CalendarReminderMinutes}";
        if (key == _calendarKey) return;
        var first = _calendarKey is null;
        _calendarKey = key;
        if (first) _calendar.Start();
        else _calendar.Refresh();
    }

    private string? _calendarKey;

    private void OnNotificationArrived(IslandNotification n)
    {
        // Windows holds toasts back during Do Not Disturb; so does the island.
        if (!_settings.NotificationsEnabled || IslandHidden || _focus.IsOn) return;
        if (Quiet) return; // quiet mode: it stays in the Notifications page, nothing pops up
        _pet.React(PetEvent.Notification, n.AppName);
        _shownNotification = n;
        CarryNotification(n);
        if (!_state.CanShowTransient(TransientPriority.Notification)) return;

        NotifIcon.Background = n.AppIcon is { } icon
            ? new ImageBrush(icon) { Stretch = Stretch.UniformToFill }
            : (Brush)FindResource("ArtPlaceholder");
        var hide = _settings.NotificationsHideText;
        _pendingCode = _settings.CopyCodes ? ExtractCode(n.Title, n.Body) : null;
        NotifCopy.Visibility = _pendingCode is null ? Visibility.Collapsed : Visibility.Visible;
        NotifApp.Visibility = _pendingCode is null ? Visibility.Visible : Visibility.Collapsed;
        if (_pendingCode is not null) ResetCopyButton();
        NotifTitle.Text = hide ? n.AppName : n.Title;
        NotifBody.Text = hide ? "New notification" : FirstLine(n.Body);
        if (_pendingCode is not null) { NotifTitle.Text = "Code  " + _pendingCode; NotifBody.Text = n.AppName + " · " + FirstLine(n.Body); }
        NotifBody.Visibility = NotifBody.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        NotifApp.Text = hide ? "now" : n.AppName;
        NotificationView.Width = FitNotificationWidth();
        var seconds = Math.Clamp(_settings.NotificationSeconds, 2, 15);
        if (_pendingCode is not null) seconds = Math.Max(seconds, 8); // long enough to reach for the Copy button
        SetAlertPage(ExpandedPage.Notifications, seconds);
        _state.ShowTransient(IslandView.Notification, TransientPriority.Notification, TimeSpan.FromSeconds(seconds));
    }

    private string? _pendingCode;

    private static readonly System.Text.RegularExpressions.Regex CodeWords = new(
        @"\b(code|otp|verification|verify|passcode|pin|one[- ]time|security|authenticat\w*|login|log in|sign[- ]?in|2fa)\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);
    // Prefer "code is 482913" / "OTP: 123456" over a random digit run (SMS titles are often the sender shortcode).
    private static readonly System.Text.RegularExpressions.Regex CodeNearKeyword = new(
        @"(?:(?:one[- ]?time|verification|security)?\s*(?:code|otp|passcode|pin)|otp|2fa)\s*(?:is|:|=)?\s*[""']?(\d{3}[- ]\d{3}|\d{4,8})\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex CodeDigits = new(
        @"(?<![\d.])(\d{3}[- ]\d{3}|\d{4,8})(?![\d.])", System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex PhoneLike = new(
        @"(\+\d{1,3}[\s.-]?)?(\(?\d{2,4}\)?[\s.-]?)?\d{3}[\s.-]\d{4}\b|\b\d{10,15}\b",
        System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>A one-time code in a notification ("Your code is 482913"), or null. Ignores sender shortcodes / phone numbers.</summary>
    private static string? ExtractCode(string title, string body)
    {
        var combined = string.IsNullOrWhiteSpace(body) ? title : title + "\n" + body;
        if (!CodeWords.IsMatch(combined)) return null;

        // Body first: the title is often the carrier shortcode ("53454", "BX-12345") and used to win.
        return BestCode(body, title) ?? BestCode(combined, title);
    }

    private static string? ExtractCode(string text) => ExtractCode("", text);

    private static string? BestCode(string text, string title)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string? best = null;
        var bestScore = int.MinValue;

        void Consider(string raw, int baseScore)
        {
            var digits = raw.Replace(" ", "").Replace("-", "");
            if (digits.Length is < 4 or > 8) return;
            // Years in messages ("valid until 2026").
            if (digits.Length == 4 && digits.StartsWith("20") && int.TryParse(digits, out var year) && year is >= 2000 and <= 2099)
                return;
            // Whole title is the sender id (shortcode / masked number) — not the OTP.
            var titleDigits = System.Text.RegularExpressions.Regex.Replace(title ?? "", @"\D", "");
            if (titleDigits.Length > 0 && titleDigits == digits) return;
            if (PhoneLike.IsMatch(raw) && digits.Length >= 10) return;

            var score = baseScore;
            score += digits.Length switch { 6 => 40, 5 => 25, 4 => 10, 7 => 15, 8 => 5, _ => 0 };
            // "123-456" OTPs are fine; long dashed phone fragments are not.
            if (raw.Contains('-') && digits.Length >= 7) score -= 30;
            if (score > bestScore) { bestScore = score; best = raw; }
        }

        foreach (System.Text.RegularExpressions.Match m in CodeNearKeyword.Matches(text))
            Consider(m.Groups[1].Value, 100);
        foreach (System.Text.RegularExpressions.Match m in CodeDigits.Matches(text))
            Consider(m.Value, 10);

        return best;
    }

    private void ResetCopyButton()
    {
        NotifCopyGlyph.Text = "\uE8C8";
        NotifCopyText.Text = "Copy";
    }

    private void OnNotifCopyClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (_pendingCode is null) return;
        try { Clipboard.SetText(_pendingCode.Replace(" ", "").Replace("-", "")); } catch (Exception) { return; }
        NotifCopyGlyph.Text = "\uE73E";
        NotifCopyText.Text = "Copied";
        // a little pop
        var pop = new DoubleAnimation(1.12, TimeSpan.FromMilliseconds(110)) { AutoReverse = true, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        NotifCopyScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        NotifCopyScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
    }

    /// <summary>"Bahnschrift Condensed" means the Bahnschrift family at condensed width (the tall, narrow iOS look).</summary>
    /// <summary>The time in the idle pill: plain text, or the outlined lock-screen lettering when that look is chosen.</summary>
    private System.Windows.Documents.Inline TimeInline(string time, double size, FontWeight weight)
    {
        if (_settings.ClockLook == ClockLook.Solid) return new System.Windows.Documents.Run(time) { FontSize = size, FontWeight = weight };
        var (family, stretch) = ClockFontParts(_settings.ClockFont);
        var glass = new GlassText
        {
            Text = time, Look = _settings.ClockLook, FontSize = size + 5, FontWeight = FontWeights.Light, FontStretch = stretch,
            FontFamily = new FontFamily($"{family}, Segoe UI Variable, Segoe UI"),
        };
        return new System.Windows.Documents.InlineUIContainer(glass) { BaselineAlignment = BaselineAlignment.Center };
    }

    private static (string Family, FontStretch Stretch) ClockFontParts(string font) =>
        font.EndsWith(" Condensed", StringComparison.OrdinalIgnoreCase)
            ? (font[..^" Condensed".Length], FontStretches.Condensed)
            : (font, FontStretches.Normal);

    private static string FirstLine(string text) => text.Split('\n', 2)[0].Trim();

    private static string TimeAgo(DateTimeOffset time)
    {
        var age = DateTimeOffset.Now - time;
        return age.TotalMinutes < 1 ? "now"
            : age.TotalHours < 1 ? $"{(int)age.TotalMinutes}m"
            : age.TotalDays < 1 ? $"{(int)age.TotalHours}h"
            : time.LocalDateTime.ToString("ddd");
    }

    private void OnNotificationsClearClick(object sender, RoutedEventArgs e) => _notifications.ClearAll();

    private void OnIdentitySetupClick(object sender, RoutedEventArgs e)
    {
        SetExpanded(false);
        PackageIdentity.RunSetup();
    }

    /// <summary>The Notifications page: newest first; click opens the app, ✕ dismisses.</summary>
    private readonly HashSet<string> _expandedNotificationApps = new();
    private (string App, int Count)? _pendingMoreRow;

    /// <summary>A short label for notifications worth noticing: codes, deliveries, missed calls.</summary>
    private static string? NotificationTag(IslandNotification n)
    {
        var text = n.Title + " " + n.Body;
        if (ExtractCode(n.Title, n.Body) is not null) return "Code";
        if (System.Text.RegularExpressions.Regex.IsMatch(text, @"\b(out for delivery|delivered|arriving|shipped|tracking|your order|parcel|package)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return "Delivery";
        if (System.Text.RegularExpressions.Regex.IsMatch(text, @"\bmissed (voice )?call\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return "Missed call";
        return null;
    }

    private void BuildNotificationList()
    {
        var items = _notifications.Items;
        var secondary = (Brush)FindResource("Secondary");
        NotificationList.Children.Clear();
        NotificationsToolbar.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        NotificationsScroller.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        NotificationsCount.Text = items.Count == 1 ? "1 notification" : $"{items.Count} notifications";
        NotificationsSetup.Visibility = PackageIdentity.HasIdentity ? Visibility.Collapsed : Visibility.Visible;
        NotificationsEmpty.Text = _notifications.Problem ?? (items.Count == 0 ? "No notifications" : "");
        NotificationsEmpty.Visibility = NotificationsEmpty.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        // Smart grouping: an app with several notifications shows its newest in full and "+N more" under it.
        var seenApp = new Dictionary<string, int>();
        foreach (var n in items)
        {
            seenApp.TryGetValue(n.AppName, out var earlier);
            seenApp[n.AppName] = earlier + 1;
            var groupSize = items.Count(x => x.AppName == n.AppName);
            if (earlier >= 1 && groupSize > 1 && !_expandedNotificationApps.Contains(n.AppName)) continue;
            if (earlier == 0 && groupSize > 1 && !_expandedNotificationApps.Contains(n.AppName))
                _pendingMoreRow = (n.AppName, groupSize - 1);
            else _pendingMoreRow = null;

            var dismiss = new Button
            {
                Style = (Style)FindResource("IconButton"),
                Width = 24,
                Height = 24,
                VerticalAlignment = VerticalAlignment.Top,
                ToolTip = "Dismiss",
                Content = new TextBlock { Style = (Style)FindResource("Glyph"), Text = "", FontSize = 9, Foreground = secondary },
            };
            var id = n.Id;
            dismiss.Click += (_, _) => _notifications.Dismiss(id);

            var text = new StackPanel { Margin = new Thickness(10, 0, 6, 0) };
            if (NotificationTag(n) is { } tag)
                text.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(6, 1, 6, 1),
                    Margin = new Thickness(0, 0, 0, 3),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Background = new SolidColorBrush(tag == "Code" ? Color.FromArgb(0x55, 0x8B, 0x6C, 0xFF) : tag == "Delivery" ? Color.FromArgb(0x55, 0xFF, 0x9F, 0x0A) : Color.FromArgb(0x55, 0xFF, 0x45, 0x3A)),
                    Child = new TextBlock { Text = tag, FontSize = 10, FontWeight = FontWeights.Bold },
                });
            text.Children.Add(new TextBlock
            {
                Text = $"{n.AppName} · {TimeAgo(n.Time)}",
                FontSize = 11,
                Foreground = secondary,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            if (!_settings.NotificationsHideText)
            {
                text.Children.Add(new TextBlock { Text = n.Title, FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                if (n.Body.Length > 0)
                    text.Children.Add(new TextBlock
                    {
                        Text = n.Body,
                        FontSize = 12,
                        Foreground = secondary,
                        TextWrapping = TextWrapping.Wrap,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        MaxHeight = 34, // two lines
                    });
            }

            var row = new Grid
            {
                Margin = new Thickness(0, 0, 0, 10),
                Background = Brushes.Transparent,
                Cursor = n.AppId is { Length: > 0 } ? Cursors.Hand : null,
                ToolTip = n.AppId is { Length: > 0 } ? $"Open {n.AppName}" : null,
            };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var icon = new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(7),
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 2, 0, 0),
                Background = n.AppIcon is { } image ? new ImageBrush(image) { Stretch = Stretch.UniformToFill } : (Brush)FindResource("ArtPlaceholder"),
            };
            Grid.SetColumn(text, 1);
            Grid.SetColumn(dismiss, 2);
            row.Children.Add(icon);
            row.Children.Add(text);
            row.Children.Add(dismiss);
            row.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (n.AppId is not { Length: > 0 } appId) return;
                _hoverSuppressed = true;
                SetExpanded(false);
                QuickAppsService.Launch(appId);
            };
            NotificationList.Children.Add(row);
            if (_pendingMoreRow is { } more)
            {
                var app = more.App;
                var moreRow = new TextBlock
                {
                    Text = $"+{more.Count} more from {app}",
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(38, -4, 0, 10),
                    Cursor = Cursors.Hand,
                    Foreground = (Brush)FindResource("Secondary"),
                };
                moreRow.MouseLeftButtonUp += (_, e) => { e.Handled = true; _expandedNotificationApps.Add(app); BuildNotificationList(); };
                NotificationList.Children.Add(moreRow);
                _pendingMoreRow = null;
            }
        }

        if (IsLoaded && _state.IsExpanded && _page == ExpandedPage.Notifications) Render();
    }

    private void OnCalendarReminder(CalendarItem item)
    {
        if (IslandHidden) return;
        var minutes = Math.Max(1, (int)Math.Round((item.Start - DateTime.Now).TotalMinutes));
        SetAlertPage(ExpandedPage.Calendar, _settings.AlertSeconds + 3);
        var color = item.Color is { } c ? new SolidColorBrush(c) : (Brush)FindResource("Orange");
        ShowInfo(TransientPriority.Calendar, 340, "", item.Title, $"in {minutes} min",
            detailBrush: color, glyphBrush: color, seconds: _settings.AlertSeconds + 3);
    }

    private DateTime _calendarMonth = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    private DateTime? _calendarSelected;

    /// <summary>Whether the event covers any part of <paramref name="day"/> (all-day ends are exclusive).</summary>
    private static bool OccursOn(CalendarItem item, DateTime day) =>
        item.Start < day.AddDays(1) && (item.End > day || item.Start.Date == day);

    private void OnCalendarPrevMonth(object sender, RoutedEventArgs e) => ShiftCalendarMonth(-1);
    private void OnCalendarNextMonth(object sender, RoutedEventArgs e) => ShiftCalendarMonth(1);

    private void ShiftCalendarMonth(int months)
    {
        _calendarMonth = _calendarMonth.AddMonths(months);
        BuildCalendar();
    }

    /// <summary>
    /// The month grid: weekday initials (in the culture's week order), the month's dates with the
    /// neighbouring months' days dimmed, today filled with the accent, a dot under days with events.
    /// Clicking a day lists its events; clicking it again goes back to the upcoming list.
    /// </summary>
    private void BuildMonth()
    {
        var culture = CultureInfo.CurrentCulture.DateTimeFormat;
        var secondary = (Brush)FindResource("Secondary");
        var accent = _accent is { } a ? new SolidColorBrush(a) : (Brush)FindResource("Orange");
        var today = DateTime.Today;
        var month = _calendarMonth;
        CalendarMonthTitle.Text = month.ToString(month.Year == today.Year ? "MMMM" : "MMMM yyyy");

        var firstDay = culture.FirstDayOfWeek;
        if (CalendarWeekdays.Children.Count == 0)
        {
            for (var i = 0; i < 7; i++)
                CalendarWeekdays.Children.Add(new TextBlock
                {
                    Text = culture.ShortestDayNames[((int)firstDay + i) % 7],
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = secondary,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 2, 0, 3),
                });
        }

        // Days that have events (multi-day events mark every day they cover).
        var busy = new HashSet<DateTime>();
        foreach (var item in _calendar.Items)
        {
            var last = (item.End > item.Start ? item.End.AddTicks(-1) : item.Start).Date;
            for (var d = item.Start.Date; d <= last && busy.Count < 400; d = d.AddDays(1)) busy.Add(d);
        }

        CalendarDays.Children.Clear();
        var start = month.AddDays(-(((int)month.DayOfWeek - (int)firstDay + 7) % 7));
        var weeks = (int)Math.Ceiling(((month - start).Days + DateTime.DaysInMonth(month.Year, month.Month)) / 7.0);
        for (var i = 0; i < weeks * 7; i++)
        {
            var date = start.AddDays(i);
            var inMonth = date.Month == month.Month;
            var isToday = date == today;
            var isSelected = date == _calendarSelected;

            var cell = new Grid { Height = 26, Background = Brushes.Transparent, Cursor = Cursors.Hand };
            cell.Children.Add(new Ellipse
            {
                Width = 22,
                Height = 22,
                Fill = isToday ? accent : isSelected ? new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)) : null,
                Stroke = isSelected && isToday ? Brushes.White : null,
                StrokeThickness = 1.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
            });
            cell.Children.Add(new TextBlock
            {
                Text = date.Day.ToString(),
                FontSize = 11,
                FontWeight = isToday ? FontWeights.Bold : FontWeights.Normal,
                Foreground = isToday ? Brushes.White : inMonth ? Brushes.White : secondary,
                Opacity = inMonth || isToday ? 1 : 0.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 3.5, 0, 0),
            });
            if (busy.Contains(date) && !isToday)
                cell.Children.Add(new Ellipse
                {
                    Width = 3.5,
                    Height = 3.5,
                    Fill = inMonth ? accent : secondary,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, 0, 0.5),
                });
            cell.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true; // don't collapse the island
                _calendarSelected = _calendarSelected == date ? null : date;
                if (date.Month != _calendarMonth.Month || date.Year != _calendarMonth.Year)
                    _calendarMonth = new DateTime(date.Year, date.Month, 1);
                BuildCalendar();
            };
            CalendarDays.Children.Add(cell);
        }
    }

    /// <summary>The Calendar page: grouped by day, with "now" / "in N min" and a Join button for online meetings.</summary>
    private void BuildCalendar()
    {
        var secondary = (Brush)FindResource("Secondary");
        var now = DateTime.Now;
        BuildMonth();
        CalendarList.Children.Clear();

        // A picked day lists everything on it (past events too); otherwise the upcoming week.
        var items = _calendarSelected is { } selected
            ? _calendar.Items.Where(i => OccursOn(i, selected)).ToList()
            : _calendar.Items.Where(i => (i.End > now || (i.AllDay && OccursOn(i, now.Date)))
                                         && i.Start < now.Date.AddDays(CalendarService.DaysAhead)).ToList();

        string? empty = null;
        if (!_calendar.HasSources)
            empty = PackageIdentity.HasIdentity || !_settings.WindowsCalendar
                ? "Add a calendar in Settings > Calendar"
                : "Add an iCal link in Settings > Calendar, or set up access to the Windows calendar there";
        else if (items.Count == 0)
            empty = _calendarSelected is { } day0 ? $"Nothing on {day0:dddd d MMM}" : "Nothing in the next 7 days";
        if (_calendar.Problem is { } problem) empty = empty is null ? problem : $"{empty}\n{problem}";
        CalendarEmpty.Text = empty ?? "";
        CalendarEmpty.Visibility = empty is null ? Visibility.Collapsed : Visibility.Visible;
        CalendarScroller.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        DateTime? day = null;
        foreach (var item in items.Take(40))
        {
            var itemDay = _calendarSelected
                          ?? (item.AllDay || item.Start < now ? (item.Start < now.Date ? now.Date : item.Start.Date) : item.Start.Date);
            if (itemDay != day)
            {
                day = itemDay;
                CalendarList.Children.Add(new TextBlock
                {
                    Text = itemDay == now.Date ? "TODAY" : itemDay == now.Date.AddDays(1) ? "TOMORROW" : itemDay.ToString("dddd d MMM").ToUpperInvariant(),
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = secondary,
                    Margin = new Thickness(0, CalendarList.Children.Count == 0 ? 0 : 8, 0, 5),
                });
            }

            var color = item.Color is { } c ? new SolidColorBrush(c) : (Brush)FindResource("Orange");
            var row = new Grid { Margin = new Thickness(0, 0, 0, 7) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new Border { Width = 3, CornerRadius = new CornerRadius(1.5), Background = color, Margin = new Thickness(0, 1, 10, 1) });

            var time = item.AllDay ? "All day" : $"{item.Start:t} – {item.End:t}";
            var text = new StackPanel { Children =
            {
                new TextBlock { Text = item.Title, FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock
                {
                    Text = item.Location is { } location && item.JoinUrl is null ? $"{time}  ·  {location}" : time,
                    FontSize = 11,
                    Foreground = secondary,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
            } };
            Grid.SetColumn(text, 1);
            row.Children.Add(text);

            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (item.IsNow(now))
                right.Children.Add(new TextBlock { Text = "Now", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = color, VerticalAlignment = VerticalAlignment.Center });
            else if (!item.AllDay && item.Start > now && item.Start - now < TimeSpan.FromHours(1))
                right.Children.Add(new TextBlock { Text = $"in {(int)Math.Ceiling((item.Start - now).TotalMinutes)} min", FontSize = 11, Foreground = color, VerticalAlignment = VerticalAlignment.Center });
            if (item.JoinUrl is { } url && (item.IsNow(now) || (item.Start > now && item.Start - now < TimeSpan.FromHours(12))))
            {
                var join = new Button { Style = (Style)FindResource("ChipButton"), Content = "Join", Margin = new Thickness(8, 0, 0, 0), ToolTip = url };
                join.Click += (_, _) =>
                {
                    _hoverSuppressed = true;
                    SetExpanded(false);
                    OpenPath(url);
                };
                right.Children.Add(join);
            }
            Grid.SetColumn(right, 2);
            row.Children.Add(right);
            CalendarList.Children.Add(row);
        }

        if (IsLoaded && _state.IsExpanded && _page == ExpandedPage.Calendar) Render();
    }

    // ---------------------------------------------------------------- file shelf

    private string? _shelfKey;
    private bool _draggingOut;
    private Point? _dragStart;

    private void InitShelf()
    {
        _shelf.Changed += BuildShelf;
        Root.AllowDrop = true;
        Root.DragEnter += OnShelfDragOver;
        Root.DragOver += OnShelfDragOver;
        Root.DragLeave += OnShelfDragLeave;
        Root.Drop += OnShelfDrop;
        StartDragOnMove(ShelfDragAll, () => _shelf.Items.ToList());
    }

    /// <summary>Files dragged over the island: open it on the Shelf page and offer to keep them.</summary>
    private void OnShelfDragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (_draggingOut || !_settings.ShelfEnabled || IslandHidden || !e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.None;
            return;
        }
        // "Link" is honest (the shelf keeps a reference, not a copy); fall back to Copy if not offered.
        e.Effects = e.AllowedEffects.HasFlag(DragDropEffects.Link) ? DragDropEffects.Link : DragDropEffects.Copy;

        _hoverTimer.Stop();
        if (!_state.IsExpanded) SetExpanded(true);
        if (_page != ExpandedPage.Shelf) ShowPage(ExpandedPage.Shelf, animate: true);
        if (ShelfDropOverlay.Visibility != Visibility.Visible)
        {
            ShelfDropRect.Stroke = _accent is { } accent ? new SolidColorBrush(accent) : Brushes.White;
            ShelfDropOverlay.Visibility = Visibility.Visible;
        }
    }

    private void OnShelfDragLeave(object sender, DragEventArgs e)
    {
        // DragLeave also fires moving between elements inside the island; only react on really leaving.
        if (!IsCursorOverPill()) ShelfDropOverlay.Visibility = Visibility.Collapsed;
    }

    private void OnShelfDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        ShelfDropOverlay.Visibility = Visibility.Collapsed;
        if (_draggingOut || !_settings.ShelfEnabled || e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        _shelf.Add(paths);
    }

    private void OnShelfClearClick(object sender, RoutedEventArgs e) => _shelf.Clear();

    /// <summary>Rebuilds the shelf tiles; thumbnails load afterwards at background priority.</summary>
    private void BuildShelf()
    {
        var f = Scale * VisualTreeHelper.GetDpi(this).DpiScaleX;
        var key = $"{f}\n{string.Join('\n', _shelf.Items)}";
        if (key == _shelfKey) return;
        _shelfKey = key;

        var items = _shelf.Items;
        ShelfItems.Children.Clear();
        ShelfEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShelfToolbar.Visibility = items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        ShelfScroller.Visibility = items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        ShelfCount.Text = items.Count == 1 ? "1 item" : $"{items.Count} items";

        const double tileWidth = 76, thumb = 44;
        var pixels = (int)Math.Round(thumb * f);
        var secondary = (Brush)FindResource("Secondary");
        foreach (var path in items)
        {
            var exists = System.IO.File.Exists(path) || System.IO.Directory.Exists(path);
            var image = new Image { Width = thumb, Height = thumb, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center };
            var name = new TextBlock
            {
                Text = System.IO.Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } fileName ? fileName : path,
                FontSize = 11,
                Margin = new Thickness(0, 5, 0, 0),
                MaxWidth = tileWidth - 8,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = secondary,
            };
            var remove = new Button
            {
                Style = (Style)FindResource("IconButton"),
                Width = 20,
                Height = 20,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Background = new SolidColorBrush(Color.FromArgb(0xCC, 0x3A, 0x3A, 0x3C)),
                Visibility = Visibility.Hidden,
                ToolTip = "Remove from the shelf",
                Content = new TextBlock { Style = (Style)FindResource("Glyph"), Text = "", FontSize = 8 },
            };
            remove.Click += (_, _) => _shelf.Remove(path);

            var tile = new Grid
            {
                Width = tileWidth,
                Height = thumb + 34,
                Background = Brushes.Transparent, // hit-testable for dragging
                Opacity = exists ? 1 : 0.4,
                ToolTip = exists ? path : $"{path}\n(missing: moved or deleted)",
                Cursor = Cursors.Hand,
                Children =
                {
                    new StackPanel
                    {
                        Margin = new Thickness(0, 4, 0, 0),
                        Children =
                        {
                            // Generic document glyph behind the thumbnail: shows for missing files and
                            // until the thumbnail has loaded.
                            new Grid
                            {
                                Width = thumb,
                                Height = thumb,
                                Children =
                                {
                                    new TextBlock { Style = (Style)FindResource("Glyph"), Text = "", FontSize = 26, Foreground = secondary },
                                    image,
                                },
                            },
                            name,
                        },
                    },
                    remove,
                },
            };
            tile.MouseEnter += (_, _) => remove.Visibility = Visibility.Visible;
            tile.MouseLeave += (_, _) => remove.Visibility = Visibility.Hidden;
            tile.MouseLeftButtonDown += (_, e) =>
            {
                if (e.ClickCount == 2 && exists) OpenPath(path);
            };
            tile.MouseLeftButtonUp += (_, e) => e.Handled = true; // a click on a tile doesn't collapse the island
            StartDragOnMove(tile, () => new List<string> { path });
            ShelfItems.Children.Add(tile);

            // Thumbnails (video, large photos) can take a moment; don't hold up the layout for them.
            if (exists)
            {
                var glyph = (UIElement)((Grid)image.Parent).Children[0];
                Dispatcher.InvokeAsync(() =>
                {
                    image.Source = QuickAppsService.GetFileImage(path, pixels);
                    if (image.Source is not null) glyph.Visibility = Visibility.Collapsed;
                }, DispatcherPriority.Background);
            }
        }

        if (IsLoaded && _state.IsExpanded && _page == ExpandedPage.Shelf) Render();
    }

    private static void OpenPath(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            App.LogError(ex);
        }
    }

    /// <summary>Starts a file drag from <paramref name="source"/> once the mouse moves far enough with the button down.</summary>
    private void StartDragOnMove(UIElement source, Func<List<string>> paths)
    {
        source.PreviewMouseLeftButtonDown += (_, e) => _dragStart = e.GetPosition(Root);
        source.PreviewMouseMove += (_, e) =>
        {
            if (_dragStart is not { } start || e.LeftButton != MouseButtonState.Pressed || _draggingOut) return;
            var delta = e.GetPosition(Root) - start;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;
            _dragStart = null;
            DragOut(source, paths());
        };
        source.PreviewMouseLeftButtonUp += (_, _) => _dragStart = null;
    }

    /// <summary>
    /// Drags files out of the shelf to Explorer, an app, a chat… A successful drop removes them from
    /// the shelf (unless the setting keeps them); files that were moved away are removed regardless.
    /// </summary>
    private void DragOut(UIElement source, List<string> paths)
    {
        paths = paths.Where(p => System.IO.File.Exists(p) || System.IO.Directory.Exists(p)).ToList();
        if (paths.Count == 0) return;
        _draggingOut = true;
        DragDropEffects result;
        try
        {
            var data = new DataObject(DataFormats.FileDrop, paths.ToArray());
            result = DragDrop.DoDragDrop(source, data, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
        }
        finally
        {
            _draggingOut = false;
        }
        if (result != DragDropEffects.None && !_settings.ShelfKeepAfterDrag)
            foreach (var path in paths) _shelf.Remove(path);
        _shelf.RemoveMissing();
    }

    // ---------------------------------------------------------------- weather

    /// <summary>True when any UI wants a forecast — the Weather page, home glance, or the idle clock pill.</summary>
    private bool WantsWeather =>
        _settings.WeatherEnabled || _settings.WeatherInIdlePill || _settings.HomeGlance == HomeGlance.Weather;

    /// <summary>Starts / stops the service, and refetches when the location or unit changes.</summary>
    private void UpdateWeatherService()
    {
        if (!IsLoaded) return;
        // Page toggle only controls the Weather *page*. Glance / clock weather still need a forecast.
        if (!WantsWeather)
        {
            _weather.Stop();
            _weatherKey = null;
            return;
        }
        var s = _settings;
        var key = $"{s.WeatherUseDeviceLocation}|{s.WeatherLatitude}|{s.WeatherLongitude}|{s.TemperatureUnit}";
        var changed = key != _weatherKey;
        _weatherKey = key;
        // Always ensure the service is running when something wants weather (page-off used to leave it dead).
        if (!_weather.IsRunning)
        {
            UpdateWeather();
            BuildHomeGlance();
            _weather.Start();
            return;
        }
        if (changed) _weather.Refresh();
    }

    private static string Degrees(double value) => $"{Math.Round(value):0}°";

    /// <summary>Fills the Weather page from the latest report.</summary>
    private void UpdateWeather()
    {
        var report = _weather.Current;
        WeatherProblemText.Text = _weather.Problem ?? "";
        WeatherProblemText.Visibility = _weather.Problem is null ? Visibility.Collapsed : Visibility.Visible;
        if (report is null)
        {
            WeatherNowIcon.Child = null;
            WeatherNowTemp.Text = "";
            WeatherCondition.Text = _weather.Problem is null ? "Loading weather…" : "No weather";
            WeatherDetail.Text = WeatherPlaceText.Text = "";
            WeatherHours.Children.Clear();
            WeatherDays.Children.Clear();
            if (_state.IsExpanded && _page == ExpandedPage.Weather) Render();
            return;
        }

        var secondary = (Brush)FindResource("Secondary");
        WeatherNowIcon.Child = WeatherIcons.Create(report.Kind, report.IsDay, 50);
        WeatherNowTemp.Text = Degrees(report.Temperature);
        WeatherCondition.Text = report.Condition;
        var today = report.Days.FirstOrDefault();
        WeatherDetail.Text = today is null
            ? $"Feels like {Degrees(report.FeelsLike)}"
            : $"H {Degrees(today.Max)}  L {Degrees(today.Min)}  ·  Feels like {Degrees(report.FeelsLike)}";
        WeatherPlaceText.Text = report.Place;
        WeatherAttribution.Text = _settings.WeatherUseDeviceLocation && report.Place == _settings.WeatherDevicePlace
            ? "Weather data by Open-Meteo.com · place © OpenStreetMap contributors"
            : "Weather data by Open-Meteo.com";

        // Every second hour for the next 12: time, icon, temperature.
        WeatherHours.Children.Clear();
        var hourFormat = CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Contains('H') ? "HH:mm" : "h tt";
        foreach (var hour in report.Hours.Where((_, i) => i % 2 == 0).Take(6))
        {
            WeatherHours.Children.Add(new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = hour.Time.ToString(hourFormat), FontSize = 11, Foreground = secondary, HorizontalAlignment = HorizontalAlignment.Center },
                    Centered(WeatherIcons.Create(hour.Kind, hour.IsDay, 22), new Thickness(0, 5, 0, 5)),
                    new TextBlock { Text = Degrees(hour.Temperature), FontSize = 13, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
                },
            });
        }

        // Days: name, icon, low, a range bar placed within the week's span (star columns, no measuring), high.
        WeatherDays.Children.Clear();
        var weekMin = report.Days.Min(d => d.Min);
        var span = Math.Max(1, report.Days.Max(d => d.Max) - weekMin);
        var fill = _accent is { } accent ? new SolidColorBrush(accent) : (Brush)FindResource("Orange");
        foreach (var day in report.Days)
        {
            var row = new Grid { Height = 24 };
            foreach (var width in new[] { 64.0, 30, 38 }) row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });

            var name = new TextBlock
            {
                Text = day.Date.Date == DateTime.Today ? "Today" : day.Date.ToString("ddd"),
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var icon = Centered(WeatherIcons.Create(day.Kind, true, 18), new Thickness(0));
            var low = new TextBlock { Text = Degrees(day.Min), FontSize = 13, Foreground = secondary, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            var high = new TextBlock { Text = Degrees(day.Max), FontSize = 13, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };

            var bar = new Grid { Height = 4, Margin = new Thickness(10, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
            var before = (day.Min - weekMin) / span;
            var width2 = Math.Max(0.04, (day.Max - day.Min) / span);
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(before, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width2, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0, 1 - before - width2), GridUnitType.Star) });
            var track = new Border { CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)) };
            Grid.SetColumnSpan(track, 3);
            var range = new Border { CornerRadius = new CornerRadius(2), Background = fill };
            Grid.SetColumn(range, 1);
            bar.Children.Add(track);
            bar.Children.Add(range);

            Grid.SetColumn(icon, 1);
            Grid.SetColumn(low, 2);
            Grid.SetColumn(bar, 3);
            Grid.SetColumn(high, 4);
            row.Children.Add(name);
            row.Children.Add(icon);
            row.Children.Add(low);
            row.Children.Add(bar);
            row.Children.Add(high);
            WeatherDays.Children.Add(row);
        }

        if (_state.IsExpanded && _page == ExpandedPage.Weather) Render(); // height may change
    }

    private static FrameworkElement Centered(FrameworkElement element, Thickness margin)
    {
        element.HorizontalAlignment = HorizontalAlignment.Center;
        element.VerticalAlignment = VerticalAlignment.Center;
        element.Margin = margin;
        return element;
    }

    // ---------------------------------------------------------------- quick apps

    private string? _quickAppsKey;

    /// <summary>Rebuilds the Apps page's tiles (icon + name) when the app list or icon size changes.</summary>
    private void BuildQuickApps()
    {
        var apps = _settings.QuickApps.Take(AppSettings.MaxQuickApps).ToList();
        var dipSize = Math.Clamp(_settings.QuickAppIconSize, 16, 48);
        var f = Scale * VisualTreeHelper.GetDpi(this).DpiScaleX; // design units → screen pixels
        var key = $"{dipSize}|{f}\n{string.Join('\n', apps)}\n{string.Join('\n', _settings.QuickLinks.Select(l => l.Name + l.Url + l.Browser))}"; // icons are rendered for the size
        if (key == _quickAppsKey) return;
        _quickAppsKey = key;

        // Draw icons 1:1 in screen pixels at a standard icon size: any scaling on the way to the
        // screen makes them soft.
        var pixels = QuickAppsService.SnapSize(dipSize * f);
        var shown = pixels / f;
        var tileWidth = Math.Round(Math.Max(dipSize + 24, 74));
        var tileHeight = Math.Round(dipSize + 36); // icon + name

        QuickAppsRow.Children.Clear();
        QuickAppsRow.UseLayoutRounding = true;
        foreach (var id in apps)
        {
            if (QuickAppsService.GetIcon(id, pixels) is not { } icon) continue; // uninstalled
            var image = new Image { Source = icon, Width = shown, Height = shown, Stretch = Stretch.Fill };
            var button = AppTile(image, QuickAppsService.GetName(id) ?? "", tileWidth, tileHeight);
            button.Click += (_, _) =>
            {
                _hoverSuppressed = true; // don't re-open under the cursor as the island shrinks
                SetExpanded(false);
                QuickAppsService.Launch(id);
            };
            QuickAppsRow.Children.Add(button);
        }

        // web links: YouTube, Gmail accounts...
        foreach (var link in _settings.QuickLinks.ToList())
        {
            var letter = new TextBlock { Text = link.Name.Length > 0 ? char.ToUpperInvariant(link.Name[0]).ToString() : "?", FontSize = shown * 0.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var favicon = new Image { Width = shown * 0.72, Height = shown * 0.72, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var disc = new Grid
            {
                Width = shown, Height = shown,
                Children = { new Border { CornerRadius = new CornerRadius(shown * 0.28), Background = new SolidColorBrush(Color.FromArgb(0x33, 255, 255, 255)) }, letter, favicon },
            };
            var tile = AppTile(disc, link.Name, tileWidth, tileHeight);
            tile.ToolTip = string.Equals(link.Browser, BrowserLaunch.Comet, StringComparison.OrdinalIgnoreCase)
                ? $"{link.Url}\nOpens in Comet"
                : link.Url;
            tile.Click += (_, _) =>
            {
                _hoverSuppressed = true;
                SetExpanded(false);
                BrowserLaunch.Open(link.Url, link.Browser);
            };
            // right-click removes it
            tile.MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                _settings.QuickLinks.Remove(link);
                _settings.NotifyChanged();
                _settings.Save();
            };
            QuickAppsRow.Children.Add(tile);
            _ = LoadFaviconAsync(link.Url, favicon, letter);
        }

        // "+ Link" opens a small dialog; "+" picks apps in Settings.
        var addLink = AppTile(new Grid
            {
                Width = shown,
                Height = shown,
                Children = { new TextBlock { Style = (Style)FindResource("Glyph"), Text = "\uE71B", FontSize = Math.Max(14, dipSize * 0.5), Foreground = (Brush)FindResource("Secondary") } },
            }, "Add link", tileWidth, tileHeight);
        addLink.Click += (_, _) => AddLinkDialog();
        QuickAppsRow.Children.Add(addLink);

        if (QuickAppsRow.Children.Count < AppSettings.MaxQuickApps + _settings.QuickLinks.Count + 1)
        {
            var add = AppTile(new Grid
                {
                    Width = shown,
                    Height = shown,
                    Children = { new TextBlock { Style = (Style)FindResource("Glyph"), Text = "", FontSize = Math.Max(14, dipSize * 0.5), Foreground = (Brush)FindResource("Secondary") } },
                }, "Add", tileWidth, tileHeight);
            add.Click += (_, _) => OpenSettings();
            QuickAppsRow.Children.Add(add);
        }

        // WrapPanel can't center its rows; give it exactly a whole number of tiles' width instead.
        var perRow = Math.Clamp((int)((ExpandedWidth - 36) / tileWidth), 1, Math.Max(1, QuickAppsRow.Children.Count));
        QuickAppsRow.Width = perRow * tileWidth;
        if (IsLoaded && _state.IsExpanded) Render();
    }

    private static async Task LoadFaviconAsync(string url, Image target, TextBlock letter)
    {
        var icon = await FaviconService.GetAsync(url);
        if (icon is null) return;
        target.Source = icon;
        letter.Visibility = Visibility.Collapsed;
    }

    /// <summary>Asks for a name and address (a copied link is pre-filled) and adds the link to the Apps page.</summary>
    private void AddLinkDialog()
    {
        string? prefill = null;
        try { if (Clipboard.ContainsText() && Uri.TryCreate(Clipboard.GetText().Trim(), UriKind.Absolute, out var u) && u.Scheme is "http" or "https") prefill = u.ToString(); } catch (Exception) { }
        _hoverSuppressed = true;
        SetExpanded(false);
        var dialog = new LinkDialog(prefill);
        if (dialog.ShowDialog() != true) return;
        _settings.QuickLinks.Add(new QuickLink { Name = dialog.LinkName, Url = dialog.LinkUrl });
        _settings.NotifyChanged();
        _settings.Save();
    }

    private Button AppTile(FrameworkElement icon, string name, double width, double height)
    {
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        // each icon sits on a little glass plate (the icon itself stays pixel-exact on top)
        var plate = new Border
        {
            Background = Brushes.Transparent,
            CornerRadius = new CornerRadius(Math.Max(10, icon.Width * 0.3)),
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = icon,
        };
        return new Button
        {
            Style = (Style)FindResource("IconButton"),
            Width = width,
            Height = height,
            ToolTip = name,
            Content = new StackPanel
            {
                Children =
                {
                    plate,
                    new TextBlock
                    {
                        Text = name,
                        FontSize = 11,
                        Margin = new Thickness(0, 5, 0, 0),
                        MaxWidth = width - 8,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        Foreground = (Brush)FindResource("Secondary"),
                    },
                },
            },
        };
    }

    // ---------------------------------------------------------------- timer

    private void OnTimerTick()
    {
        var text = TimerService.Format(_timer.Remaining);
        TimerTextSmall.Text = text;
        TimerTextLarge.Text = text;
        UpdateBubbleRings();
        UpdatePinnedTimer();
    }

    private void OnTimerStateChanged()
    {
        TimerPauseGlyph.Text = _timer.IsPaused ? "" : "";
        TimerTextSmall.Opacity = _timer.IsPaused ? 0.55 : 1;
        TimerTextLarge.Opacity = _timer.IsPaused ? 0.55 : 1;
        OnTimerTick();
        _state.TimerActive = _timer.IsActive;
        if (_state.IsExpanded) Render();
    }

    private void OnTimerFinished()
    {
        HideAlarmActions();
        TimerDoneGlyph.Text = ""; // the view is shared with alarms
        TimerDoneText.Text = "Timer finished";
        if (_focusSession.OnTimerFinished() is { } focusMessage) { TimerDoneText.Text = focusMessage; TimerDoneGlyph.Text = "\uE916";  _pet.React(PetEvent.FocusEnd); }
        else _pet.React(PetEvent.TimerDone);
        SystemSounds.Exclamation.Play();
        _state.ShowTransient(IslandView.TimerDone, TransientPriority.TimerDone, TimeSpan.FromSeconds(5));
    }

    private void OnTimerPresetClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && int.TryParse(tag, out var minutes))
        {
            _timer.Start(TimeSpan.FromMinutes(minutes));
            SmartTime.RecordTimer(_settings, minutes);
            _settings.Save();
        }
    }

    private void OnTimerAddClick(object sender, RoutedEventArgs e) => _timer.Add(TimeSpan.FromMinutes(1));
    private void OnTimerPauseClick(object sender, RoutedEventArgs e) => _timer.TogglePause();
    private void OnTimerCancelClick(object sender, RoutedEventArgs e) => _timer.Cancel();

    // ---------------------------------------------------------------- stopwatch & alarms

    private void OnStopwatchTick()
    {
        // Tenths only in the expanded view; the compact pill changes once a second.
        StopwatchTextSmall.Text = StopwatchService.Format(_stopwatch.Elapsed, tenths: false);
        if (_state.IsExpanded) StopwatchTextLarge.Text = StopwatchService.Format(_stopwatch.Elapsed, tenths: true);
    }

    private void OnStopwatchStateChanged()
    {
        StopwatchPauseGlyph.Text = _stopwatch.IsRunning ? "" : "";
        StopwatchTextSmall.Opacity = _stopwatch.IsRunning ? 1 : 0.55;
        StopwatchTextLarge.Opacity = _stopwatch.IsRunning ? 1 : 0.55;
        StopwatchTextLarge.Text = StopwatchService.Format(_stopwatch.Elapsed, tenths: true);
        OnStopwatchTick();
        _state.StopwatchActive = _stopwatch.IsActive;
        if (_state.IsExpanded) Render();
    }

    private void OnStopwatchStartClick(object sender, RoutedEventArgs e) => _stopwatch.Start();
    private void OnStopwatchPauseClick(object sender, RoutedEventArgs e) => _stopwatch.TogglePause();
    private void OnStopwatchResetClick(object sender, RoutedEventArgs e) => _stopwatch.Reset();

    /// <summary>Rings until clicked (or a minute passes): looping alarm sound and the alert pill.</summary>
    private void OnAlarmRing(Alarm alarm)
    {
        SmartTime.RecordAlarmRang(_settings, alarm.TimeOfDay);
        _settings.Save();
        TimerDoneGlyph.Text = "";
        TimerDoneText.Text = string.IsNullOrWhiteSpace(alarm.Label) ? $"Alarm  {alarm.Time}" : $"{alarm.Label}  {alarm.Time}";
        try
        {
            var file = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media", "Alarm01.wav");
            _alarmSound?.Stop();
            _alarmSound = System.IO.File.Exists(file) ? new System.Media.SoundPlayer(file) : null;
            if (_alarmSound is not null) _alarmSound.PlayLooping();
            else SystemSounds.Exclamation.Play();
        }
        catch (Exception) { SystemSounds.Exclamation.Play(); }

        if (IslandHidden) SetIslandHidden(false); // an alarm must be seen
        ShowAlarmActions(alarm);
        _state.ShowTransient(IslandView.TimerDone, TransientPriority.Alarm, TimeSpan.FromMinutes(1));
    }

    private void StopAlarmSound()
    {
        _alarmSound?.Stop();
        _alarmSound = null;
    }

    // ---------------------------------------------------------------- status alerts

    private void OnStatusChanged(StatusChange change)
    {
        if (!_settings.StatusAlerts) return;
        var green = (Brush)FindResource("Green");
        var red = FrozenBrush(Color.FromRgb(0xFF, 0x45, 0x3A));
        var secondary = (Brush)FindResource("Secondary");
        switch (change.Kind)
        {
            case StatusKind.MicMuted:
                ShowInfo(TransientPriority.LockKey, 250, "", "Microphone", "Muted", detailBrush: red, glyphBrush: red, seconds: 1.8);
                break;
            case StatusKind.MicUnmuted:
                ShowInfo(TransientPriority.LockKey, 250, "", "Microphone", "On", detailBrush: green, seconds: 1.8);
                break;
            case StatusKind.EnergySaverOn:
                ShowInfo(TransientPriority.Battery, 260, "", "Energy Saver", "On", detailBrush: green, glyphBrush: green);
                break;
            case StatusKind.EnergySaverOff:
                ShowInfo(TransientPriority.Battery, 260, "", "Energy Saver", "Off");
                break;
            case StatusKind.WifiConnected:
                ShowInfo(TransientPriority.Device, 320, "", change.Detail ?? "Wi-Fi", "Connected", detailBrush: green);
                break;
            case StatusKind.WifiDisconnected:
                ShowInfo(TransientPriority.Device, 320, "", change.Detail ?? "Wi-Fi", "Disconnected", glyphBrush: secondary);
                break;
            case StatusKind.VpnConnected:
                ShowInfo(TransientPriority.Device, 320, "", change.Detail ?? "VPN", "VPN on", detailBrush: green);
                break;
            case StatusKind.VpnDisconnected:
                ShowInfo(TransientPriority.Device, 320, "", change.Detail ?? "VPN", "VPN off", glyphBrush: secondary);
                break;
            case StatusKind.Offline:
                ShowInfo(TransientPriority.Device, 280, "", "No internet", null, glyphBrush: red);
                break;
        }
    }

    // ---------------------------------------------------------------- second activity bubble

    /// <summary>
    /// Side chrome beside the collapsed pill. Strand (default): one liquid-glass capsule for
    /// alarm / timer / stopwatch. Bubbles: classic round orbs (up to two). Weather rides after.
    /// </summary>
    private Artwork? _bubbleArt;
    private Artwork? _bubbleArt2;

    private void UpdateSecondActivity()
    {
        var allowed = _settings.ShowSecondActivity && !_state.IsExpanded && _state.Transient is null && !BarIsIdle;
        var sides = allowed ? _state.SideActivities : Array.Empty<IslandView>();
        var useStrand = _settings.ActivityChrome == ActivityChrome.Strand;

        IslandView? media = null;
        var clock = new List<IslandView>(3);
        foreach (var v in sides)
        {
            if (v == IslandView.Media && media is null) media = v;
            else if (v is IslandView.Timer or IslandView.Stopwatch or IslandView.AlarmSet) clock.Add(v);
        }

        bool changed;
        if (useStrand)
        {
            FillBubble(ActivityBubble, ActivityBubbleArt, ActivityBubbleGlyph, media, ref _bubbleArt);
            changed = ShowBubble(ActivityBubble, media is not null);
            changed |= ShowBubble(ActivityBubble2, false);
            changed |= BuildActivityStrand(clock);
        }
        else
        {
            changed = BuildActivityStrand(Array.Empty<IslandView>());
            IslandView? At(int i) => i < sides.Count ? sides[i] : null;
            FillBubble(ActivityBubble, ActivityBubbleArt, ActivityBubbleGlyph, At(0), ref _bubbleArt);
            FillBubble(ActivityBubble2, ActivityBubbleArt2, ActivityBubbleGlyph2, At(1), ref _bubbleArt2);
            changed |= ShowBubble(ActivityBubble, At(0) is not null);
            changed |= ShowBubble(ActivityBubble2, At(1) is not null);
        }

        UpdateBubbleRings();
        UpdateIdleWeatherBubble();
        if (changed) ApplyGeometry();
    }

    private void OnActivityBubbleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: IslandView view }) return;
        e.Handled = true;
        if (view == IslandView.Media)
        {
            if (_settings.ClickOpensMediaApp) OpenMediaApp();
            else SetExpanded(true);
            return;
        }
        if (IslandHidden) SetIslandHidden(false);
        SetExpanded(true);
        var mode = view switch
        {
            IslandView.AlarmSet => ClockMode.Alarm,
            IslandView.Timer => ClockMode.Timer,
            IslandView.Stopwatch => ClockMode.Stopwatch,
            _ => ClockMode.None,
        };
        if (mode != ClockMode.None) SetClockMode(mode);
    }

    /// <summary>Puts the right content (artwork or a glyph) into a bubble for the given activity.</summary>
    private void FillBubble(Grid bubble, Ellipse artEllipse, TextBlock glyph, IslandView? view, ref Artwork? cachedArt)
    {
        bubble.Tag = view;
        if (view is null) return;
        glyph.ClearValue(TextBlock.FontFamilyProperty); // back to the icon font (a timer bubble shows its time in text)
        glyph.ClearValue(TextBlock.FontWeightProperty);
        if (view == IslandView.Media)
        {
            // Build the brush only when the artwork changes (state changes are frequent; animated
            // artwork would restart on every new brush).
            if (!ReferenceEquals(cachedArt, _shownArt))
            {
                cachedArt = _shownArt;
                artEllipse.Fill = _shownArt?.CreateBrush();
            }
            var art = artEllipse.Fill;
            artEllipse.Visibility = art is null ? Visibility.Collapsed : Visibility.Visible;
            glyph.Text = "\uE8D6"; // music note, if no art
            glyph.Foreground = (Brush)FindResource("Secondary");
            glyph.Visibility = art is null ? Visibility.Visible : Visibility.Collapsed;
            bubble.ToolTip = _media.Current?.Title;
        }
        else if (view == IslandView.AlarmSet)
        {
            artEllipse.Visibility = Visibility.Collapsed;
            glyph.Visibility = Visibility.Visible;
            glyph.FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            glyph.FontSize = 10.5;
            glyph.FontWeight = FontWeights.SemiBold;
            glyph.Text = _nextAlarmAt is { } at ? at.ToString("h:mm") : "";
            glyph.Foreground = (Brush)FindResource("Orange");
            bubble.ToolTip = _nextAlarmAt is { } when ? "Alarm · " + when.ToString("h:mm tt") : "Alarm";
        }
        else
        {
            var focus = _focusSession.Phase != FocusPhase.Idle && view == IslandView.Timer;
            artEllipse.Visibility = Visibility.Collapsed;
            glyph.Visibility = Visibility.Visible;
            glyph.FontSize = 15;
            glyph.Text = "\uE916";
            glyph.Foreground = (Brush)FindResource(focus ? "Green" : view == IslandView.Timer ? "Violet" : "Cyan");
            bubble.ToolTip = focus ? "Focus · " + TimerService.Format(_timer.Remaining)
                : view == IslandView.Timer ? TimerService.Format(_timer.Remaining) : "Stopwatch";
        }
    }

    /// <summary>Shows or hides a bubble; one that appears pops out of the pill's edge. Returns true if it changed.</summary>
    private bool ShowBubble(Grid bubble, bool show)
    {
        var wasShown = bubble.Visibility == Visibility.Visible;
        if (show == wasShown) return false;
        bubble.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show)
        {
            var time = TimeSpan.FromMilliseconds(320 / SpeedFactor);
            var pop = new DoubleAnimation(0.2, 1, time) { EasingFunction = new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut } };
            Timeline.SetDesiredFrameRate(pop, FrameRateCap);
            var scale = (ScaleTransform)bubble.RenderTransform;
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        }
        return true;
    }

    /// <summary>Opens the app that's playing (click on the collapsed music activity / disc, when enabled).</summary>
    private void OpenMediaApp()
    {
        if (_media.Current?.AppId is not { Length: > 0 } appId) return;
        if (BrowserHints.Any(h => appId.Contains(h, StringComparison.OrdinalIgnoreCase)))
        {
            // GSMTC can't switch browser tabs. Best effort: prefer a window whose title mentions the track.
            var title = _media.Current.Title ?? "";
            var artist = _media.Current.Artist ?? "";
            IntPtr fallback = IntPtr.Zero;
            foreach (var hint in BrowserHints)
                foreach (var process in Process.GetProcesses().Where(pr => pr.ProcessName.Contains(hint, StringComparison.OrdinalIgnoreCase)))
                {
                    var hwnd = process.MainWindowHandle;
                    var windowTitle = "";
                    try { windowTitle = process.MainWindowTitle ?? ""; } catch (Exception) { }
                    process.Dispose();
                    if (hwnd == IntPtr.Zero) continue;
                    if (fallback == IntPtr.Zero) fallback = hwnd;
                    var hit = title.Length > 2 && windowTitle.Contains(title, StringComparison.OrdinalIgnoreCase)
                              || artist.Length > 2 && windowTitle.Contains(artist, StringComparison.OrdinalIgnoreCase);
                    if (!hit) continue;
                    if (NativeMethods.IsIconic(hwnd)) NativeMethods.ShowWindow(hwnd, 9);
                    SetForegroundWindow(hwnd);
                    return;
                }
            if (fallback != IntPtr.Zero)
            {
                if (NativeMethods.IsIconic(fallback)) NativeMethods.ShowWindow(fallback, 9);
                SetForegroundWindow(fallback);
            }
            return;
        }
        if (appId.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            // Desktop players (Spotify.exe, …): bring the running window forward. The click on the
            // island is the user input that lets this process hand over the foreground.
            foreach (var process in Process.GetProcessesByName(System.IO.Path.GetFileNameWithoutExtension(appId)))
            {
                var hwnd = process.MainWindowHandle;
                process.Dispose();
                if (hwnd == IntPtr.Zero) continue;
                if (NativeMethods.IsIconic(hwnd)) NativeMethods.ShowWindow(hwnd, 9 /* SW_RESTORE */);
                SetForegroundWindow(hwnd);
                return;
            }
        }
        QuickAppsService.Launch(appId); // Store apps (Apple Music, …) by AppUserModelID
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    // ---------------------------------------------------------------- media

    private void OnMediaChanged()
    {
        var media = _media.Current;
        // Drop a previous track's online cover *before* we pick what to show — otherwise switching
        // Spotify ↔ Vivaldi keeps the old ArtBanner / disc art for a beat (or forever if the new
        // source already has its own thumbnail and never re-fetches).
        var trackKey = media is null ? "" : $"{media.AppId}|{media.Title}|{media.Artist}|{(int)media.Duration.TotalSeconds}";
        if (trackKey != _trackKey) _artOverride = null;

        if (media is not null)
        {
            var title = string.IsNullOrWhiteSpace(media.Title) ? "Unknown title" : media.Title;

            MediaTitleSmall.Text = title;
            MediaTitleLarge.Text = title;
            MediaArtistLarge.Text = string.IsNullOrEmpty(media.Album) ? media.Artist : $"{media.Artist} — {media.Album}";
            MediaAppName.Text = media.AppName;
            var shownArt = _artOverride ?? media.Art; // real album art found online beats a browser icon
            // Rebind when the artwork *or* the source app changes (same cover object can be reused).
            if (!ReferenceEquals(shownArt, _shownArt) || _shownArtAppId != media.AppId)
            {
                _shownArt = shownArt;
                _shownArtAppId = media.AppId;
                SetArt(MediaArtSmall, MediaArtSmallFallback, shownArt);
                SetArt(MediaArtLarge, MediaArtLargeFallback, shownArt);
                SetArtBanner(shownArt);
                MediaDiscArt.Fill = shownArt is null ? new SolidColorBrush(Color.FromArgb(0x33, 255, 255, 255)) : shownArt.CreateBrush();
                UpdatePalette();
            }
            PlayPauseGlyph.Text = media.IsPlaying ? "" : "";
            PauseShape.Visibility = media.IsPlaying ? Visibility.Visible : Visibility.Collapsed;
            PlayShape.Visibility = media.IsPlaying ? Visibility.Collapsed : Visibility.Visible;
            PrevButton.IsEnabled = media.CanPrevious;
            NextButton.IsEnabled = media.CanNext;
            ProgressHit.Cursor = media.CanSeek ? Cursors.Hand : null;
        }
        else _shownArtAppId = null;

        _state.MediaPlaying = media?.IsPlaying == true;
        if (media?.IsPlaying == true && !_petWasPlaying) _pet.React(PetEvent.MusicStart);
        _petWasPlaying = media?.IsPlaying == true;
        _pet.Music = media?.IsPlaying == true;
        UpdateMediaBubbles();
        MusicTrackChanged(media);
        UpdateMediaSources();
        UpdateSecondActivity(); // the bubble may show this artwork
        UpdateMotionArtwork(media);
        ApplyTheme();
        UpdateEqualizer();
        UpdateWallpaperMute();
        if (_state.IsExpanded) Render();
    }

    /// <summary>
    /// Animate the bars only while they're on screen: any running WPF animation keeps the whole window
    /// re-rendering every frame, which competes with Wallpaper Engine for the GPU.
    /// </summary>
    private void UpdateEqualizer()
    {
        SetEqualizerRunning(_media.Current?.IsPlaying == true && _currentView == MediaView && !IslandHidden);
        UpdateMarquee();
    }

    private void UpdateProgress()
    {
        if (_media.Current is not { Duration.Ticks: > 0 } media) return;

        var position = media.EstimatePosition(DateTimeOffset.Now);
        ElapsedText.Text = FormatMediaTime(position);
        RemainingText.Text = "-" + FormatMediaTime(media.Duration - position);
        ((ScaleTransform)ProgressFill.RenderTransform).ScaleX = position / media.Duration;
        ProgressBar.Fraction = position / media.Duration;
    }

    private void OnProgressMouseUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true; // don't collapse the island
        if (_media.Current is not { CanSeek: true, Duration.Ticks: > 0 } media || ProgressHit.ActualWidth <= 0) return;

        var fraction = Math.Clamp(e.GetPosition(ProgressHit).X / ProgressHit.ActualWidth, 0, 1);
        ((ScaleTransform)ProgressFill.RenderTransform).ScaleX = fraction;
        ProgressBar.Fraction = fraction;
        _media.Seek(media.Duration * fraction);
    }

    private static string FormatMediaTime(TimeSpan t) =>
        t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

    private void SetArt(Border target, TextBlock fallback, Artwork? art)
    {
        void Apply()
        {
            target.Background = art is null
                ? (Brush)FindResource("ArtPlaceholder")
                : art.CreateBrush();
            fallback.Visibility = art is null ? Visibility.Visible : Visibility.Collapsed;
        }

        // Soft crossfade so Spotify ↔ Vivaldi / track changes don't hard-cut the cover.
        if (!IsLoaded || target.Opacity < 0.01)
        {
            target.BeginAnimation(UIElement.OpacityProperty, null);
            target.Opacity = 1;
            Apply();
            return;
        }
        var outAnim = new DoubleAnimation(target.Opacity, 0, TimeSpan.FromMilliseconds(110))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
        };
        outAnim.Completed += (_, _) =>
        {
            Apply();
            var inn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(320))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            };
            target.BeginAnimation(UIElement.OpacityProperty, inn);
        };
        target.BeginAnimation(UIElement.OpacityProperty, outAnim);
    }

    private void SetArtBanner(Artwork? art)
    {
        void Apply() => ArtBanner.Background = art?.CreateBrush();
        if (!IsLoaded || ArtBanner.Visibility != Visibility.Visible)
        {
            ArtBanner.BeginAnimation(UIElement.OpacityProperty, null);
            Apply();
            return;
        }
        var from = ArtBanner.Opacity > 0 ? ArtBanner.Opacity : 0.55;
        var outAnim = new DoubleAnimation(from, 0, TimeSpan.FromMilliseconds(140))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
        };
        outAnim.Completed += (_, _) =>
        {
            Apply();
            ArtBanner.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 0.55, TimeSpan.FromMilliseconds(380))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            });
        };
        ArtBanner.BeginAnimation(UIElement.OpacityProperty, outAnim);
    }

    // ---- home glance (right of the clock when idle)

    private void UpdateNextUp() => BuildHomeGlance();

    private void OnNextUpClick(object sender, MouseButtonEventArgs e)
    {
        // Legacy handler for the hidden NextUpChip; HomeGlance owns clicks now.
        e.Handled = true;
        OnHomeGlanceClick(sender, e);
    }

    // ---- real waveform: bars follow the output level (left / right peaks), 30 fps while visible.
    private readonly AudioMeter _meter = new();
    private readonly DispatcherTimer _meterTimer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly double[] _barLevels = new double[8];
    private bool _meterRunning;

    /// <summary>
    /// One frame of the real waveform. Peaks are mapped to a -48..0 dB scale; each bar gets its own
    /// mix of left / right and its own attack and decay plus a little phase wobble, so four bars from a
    /// stereo peak meter read like a spectrum (as the iPhone's waveform does, it isn't a true one).
    /// </summary>
    private void OnMeterTick(object? sender, EventArgs e)
    {
        var (left, right) = _meter.Read();
        static double Db(float peak) => peak <= 0.0001f ? 0 : Math.Clamp((20 * Math.Log10(peak) + 48) / 48, 0, 1);
        var l = Db(left);
        var r = Db(right);
        var t = _frameClock.Elapsed.TotalSeconds;
        var i = 0;
        foreach (UIElement bar in Equalizer.Children)
        {
            var mix = i switch { 0 => l, 1 => 0.7 * l + 0.3 * r, 2 => 0.5 * l + 0.5 * r, 3 => 0.3 * l + 0.7 * r, _ => r };
            var wobble = 0.82 + 0.18 * Math.Sin(t * (7.3 + 2.9 * i) + i * 1.7);
            var target = Math.Clamp(mix * wobble, 0, 1);
            // Fast attack, slower release, different per bar.
            var rate = target > _barLevels[i] ? 0.65 : 0.18 + 0.05 * i;
            _barLevels[i] += (target - _barLevels[i]) * rate;
            ((ScaleTransform)bar.RenderTransform).ScaleY = 0.22 + 0.78 * _barLevels[i];
            i++;
        }
        // the soft aura behind the bars breathes with the overall level
        var average = _barLevels.Take(Math.Max(1, i)).Average();
        MediaWave.Level = Math.Clamp(Math.Pow(average, 0.75) * 1.25, 0, 1);
        AuraGlow.Opacity = 0.22 + 0.7 * average;
        AuraScale.ScaleX = AuraScale.ScaleY = 0.82 + 0.4 * average;
    }

    private void SetMeterRunning(bool running)
    {
        if (running == _meterRunning) return;
        _meterRunning = running;
        if (running)
        {
            _meterTimer.Tick -= OnMeterTick;
            _meterTimer.Tick += OnMeterTick;
            _meterTimer.Start();
        }
        else
        {
            _meterTimer.Stop();
        }
    }

    private void SetEqualizerRunning(bool running)
    {
        // Real waveform: a meter-driven loop instead of the looping animation.
        var real = running && (_settings.RealWaveform || _settings.MusicWave);
        var meterWasRunning = _meterRunning;
        SetMeterRunning(real);
        if (meterWasRunning && !real)
        {
            Array.Clear(_barLevels);
            foreach (UIElement bar in Equalizer.Children)
                if (bar.RenderTransform is ScaleTransform rest) rest.ScaleY = 0.35;
        }
        if (real)
        {
            foreach (UIElement bar in Equalizer.Children)
            {
                if (bar.RenderTransform is not ScaleTransform scale)
                {
                    bar.RenderTransform = scale = new ScaleTransform(1, 0.35);
                    bar.RenderTransformOrigin = new Point(0.5, 0.5);
                }
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            }
            _equalizerRunning = false; // the animated variant is off
            return;
        }

        if (running == _equalizerRunning) return;
        _equalizerRunning = running;

        var i = 0;
        foreach (UIElement bar in Equalizer.Children)
        {
            if (bar.RenderTransform is not ScaleTransform scale)
            {
                scale = new ScaleTransform(1, 0.35);
                bar.RenderTransform = scale;
                bar.RenderTransformOrigin = new Point(0.5, 0.5);
            }

            if (running)
            {
                // Different periods per bar so they never line up.
                var period = TimeSpan.FromMilliseconds(380 + 110 * (i % 3) + 45 * i);
                var bars = new DoubleAnimation(0.3, 1.0, period)
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
                };
                // Runs for as long as music plays: 30 fps looks the same for bars this size and
                // halves the redraws of the window.
                Timeline.SetDesiredFrameRate(bars, FrameRateCap / 2);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, bars);
            }
            else
            {
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                scale.ScaleY = 0.35;
            }
            i++;
        }
    }

    // ---------------------------------------------------------------- motion artwork

    private readonly MotionArtworkService _motionArt = new();
    private CancellationTokenSource? _motionCancel;
    private string? _motionKey;
    private bool _motionReady;

    private void InitMotionArtwork()
    {
        MotionBanner.MediaOpened += (_, _) =>
        {
            _motionReady = true;
            MotionBanner.Visibility = Visibility.Visible;
            // The large artwork square mirrors the same video (no second decoder).
            MediaArtLarge.Background = new VisualBrush(MotionBanner) { Stretch = Stretch.UniformToFill };
            MediaArtLargeFallback.Visibility = Visibility.Collapsed;
            if (_state.IsExpanded) Render(); // the banner may have just become visible
            UpdateMotionPlayback();
        };
        MotionBanner.MediaEnded += (_, _) =>
        {
            MotionBanner.Position = TimeSpan.Zero; // loop
            MotionBanner.Play();
        };
        MotionBanner.MediaFailed += (_, e) =>
        {
            App.LogError(e.ErrorException);
            ClearMotion();
        };
    }

    /// <summary>Starts a lookup when the album changes (cached albums resolve immediately).</summary>
    private void UpdateMotionArtwork(MediaInfo? media)
    {
        var key = media is null || !_settings.MotionArtwork
            ? null
            : $"{media.Artist}|{media.Album}|{(string.IsNullOrEmpty(media.Album) ? media.Title : "")}";
        if (key == _motionKey) return;

        _motionKey = key;
        _motionCancel?.Cancel();
        ClearMotion();
        if (key is null || media is null) return;

        var cancel = new CancellationTokenSource();
        _motionCancel = cancel;
        _ = LoadMotionAsync(media, key, cancel.Token);
    }

    private async Task LoadMotionAsync(MediaInfo media, string key, CancellationToken cancel)
    {
        string? file;
        try
        {
            file = await _motionArt.GetAsync(media.Artist, media.Album, media.Title, cancel);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (cancel.IsCancellationRequested || key != _motionKey || file is null) return;

        MotionBanner.Source = new Uri(file);
        MotionBanner.Play(); // opens the file; MediaOpened then pauses it unless the island is expanded
    }

    /// <summary>Decode video only while it can be seen.</summary>
    private void UpdateMotionPlayback()
    {
        if (!_motionReady) return;
        if (_state.IsExpanded && ArtBanner.Visibility == Visibility.Visible) MotionBanner.Play();
        else MotionBanner.Pause();
    }

    private void ClearMotion()
    {
        var wasShowing = _motionReady;
        _motionReady = false;
        MotionBanner.Stop();
        MotionBanner.Close();
        MotionBanner.Source = null;
        MotionBanner.Visibility = Visibility.Collapsed;
        if (wasShowing) SetArt(MediaArtLarge, MediaArtLargeFallback, _shownArt);
    }

    private void OnPreviousClick(object sender, RoutedEventArgs e) => _media.Previous();
    private void OnPlayPauseClick(object sender, RoutedEventArgs e) => _media.TogglePlayPause();
    private void OnNextClick(object sender, RoutedEventArgs e) => _media.Next();

    // ---------------------------------------------------------------- Wallpaper Engine

    private void OnWallpaperChanged()
    {
        WallpaperPauseGlyph.Text = _wallpaper.IsPaused ? "" : "";
        WallpaperMuteGlyph.Text = _wallpaper.IsMuted ? "" : "";
        WallpaperTitle.Text = _wallpaper.Theme?.Title ?? "Wallpaper Engine";
        if (!ReferenceEquals(_wallpaper.Theme, _shownWallpaperTheme))
        {
            _shownWallpaperTheme = _wallpaper.Theme;
            UpdateWallpaperThumb();
        }
        if (!_wallpaper.IsRunning) _wallpaperMutedByUs = false;
        ApplyTheme();
        UpdateWallpaperMute();
        if (_state.IsExpanded) Render();
    }

    /// <summary>
    /// A still frame of the wallpaper preview, only while its row can be seen. (An animated 30px
    /// thumbnail kept WPF redrawing the whole expanded window at full frame rate: ~20% of a core.)
    /// </summary>
    private void UpdateWallpaperThumb()
    {
        var visible = _state.IsExpanded && _page == ExpandedPage.Wallpaper && _settings.WallpaperEngineControls
                      && _wallpaper.IsRunning;
        var preview = visible ? _wallpaper.Theme?.Preview : null;
        WallpaperThumb.Background = preview is null
            ? (Brush)FindResource("ArtPlaceholder")
            : new ImageBrush(preview.Still) { Stretch = Stretch.UniformToFill };
        WallpaperThumbFallback.Visibility = preview is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateWallpaperMute()
    {
        var shouldMute = _settings.MuteWallpaperDuringMedia && _media.Current?.IsPlaying == true;
        if (shouldMute)
        {
            _wallpaperUnmuteTimer.Stop();
            if (_wallpaperMutedByUs || _wallpaper.IsMuted || !_wallpaper.IsRunning) return;
            _wallpaperMutedByUs = true;
            _wallpaper.SetMuted(true);
        }
        else if (_wallpaperMutedByUs && !_wallpaperUnmuteTimer.IsEnabled)
        {
            _wallpaperUnmuteTimer.Start();
        }
    }

    /// <summary>Unmutes only if the island muted it, never overriding a mute the user chose.</summary>
    private void ReleaseWallpaperMute()
    {
        if (!_wallpaperMutedByUs) return;
        _wallpaperMutedByUs = false;
        _wallpaper.SetMuted(false);
    }

    private void OnWallpaperPauseClick(object sender, RoutedEventArgs e) => _wallpaper.TogglePause();

    private void OnWallpaperMuteClick(object sender, RoutedEventArgs e)
    {
        _wallpaperMutedByUs = false; // the user has taken over
        _wallpaperUnmuteTimer.Stop();
        _wallpaper.ToggleMute();
    }

    private void OnWallpaperNextClick(object sender, RoutedEventArgs e) => _wallpaper.Next();
}
