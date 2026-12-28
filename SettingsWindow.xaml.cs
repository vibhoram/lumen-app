// D-Island - Copyright 2026 h7 (ibuildrigs) and contributors.
// Licensed under the D-Island License 1.0; see LICENSE.txt and NOTICE.txt.

using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using DIsland.Services;

namespace DIsland;

/// <summary>Edits <see cref="AppSettings"/> live: every change is applied to the island immediately.</summary>
public partial class SettingsWindow : Window
{
    private static readonly Brush Secondary = Frozen(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));
    private static readonly Brush Faint = Frozen(Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF));
    private static readonly Brush Hover = Frozen(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
    private static readonly Brush Selected = Frozen(Color.FromArgb(0x3A, 0xFF, 0xFF, 0xFF));

    /// <summary>"1.0.0", from the assembly version (csproj &lt;Version&gt;).</summary>
    private static readonly string AppVersion =
        typeof(SettingsWindow).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "";

    private static readonly string[] Swatches =
    {
        "#0A84FF", "#5E5CE6", "#BF5AF2", "#FF375F", "#FF9F0A", "#FFD60A", "#30D158", "#64D2FF",
    };

    private static readonly (string Family, string Label)[] Fonts =
    {
        ("Segoe UI Variable Text", "Segoe UI Variable"),
        ("Segoe UI", "Segoe UI"),
        ("Bahnschrift", "Bahnschrift"),
        ("Cascadia Mono", "Cascadia Mono"),
    };

    private readonly AppSettings _settings;
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private StackPanel? _materialOptions;
    private bool _loading;
    private int _groupId;

    public SettingsWindow(AppSettings settings)
    {
        _settings = settings;
        InitializeComponent();

        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            _settings.Save();
        };
        Closed += (_, _) =>
        {
            _settings.Save();
            if (_updateStatusRefresh is not null && App.Updates is { } updates) updates.Changed -= _updateStatusRefresh;
        };
        WheelScrolling.Attach(SettingsScroller, pixelsPerNotch: 56, smooth: true);
        WheelScrolling.Attach(NavScroller, pixelsPerNotch: 48, smooth: true);
        SettingsScroller.ScrollChanged += (_, _) => UpdateNavSelection();
        Loaded += (_, _) => UpdateNavSelection();

        SourceInitialized += (_, _) => ApplyBackdrop();
        StateChanged += (_, _) =>
        {
            if (MaxButton is not null)
                MaxButton.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
        };
        HeaderMarkHost.Child = WebserMark.Create(28);
        HeaderVersion.Text = string.IsNullOrEmpty(AppVersion) ? "" : $"v{AppVersion}";
        Build();
    }

    // ---------------------------------------------------------------- backdrop

    private bool _backdropOn;

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct Margins { public int Left, Right, Top, Bottom; }

    /// <summary>
    /// Custom chrome (WindowStyle=None): solid client, rounded Win11 corners, dark mode.
    /// No acrylic frame-extend — that was what let cards bleed under the caption and drew double lines.
    /// </summary>
    private void ApplyBackdrop()
    {
        Background = Frozen(Color.FromRgb(0x14, 0x14, 0x16));
        _backdropOn = false; // glass cards use solid fills under custom chrome
        try
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            var dark = 1;
            DIsland.Interop.NativeMethods.DwmSetWindowAttribute(hwnd, 20 /* USE_IMMERSIVE_DARK_MODE */, ref dark, sizeof(int));
            var round = 2; // DWMWCP_ROUND
            DIsland.Interop.NativeMethods.DwmSetWindowAttribute(hwnd, 33 /* WINDOW_CORNER_PREFERENCE */, ref round, sizeof(int));
            var margins = new Margins { Left = 0, Right = 0, Top = 0, Bottom = 0 };
            DwmExtendFrameIntoClientArea(hwnd, ref margins);
        }
        catch (Exception) { /* older Windows */ }
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeClick(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        MaxButton.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922"; // restore / maximize glyphs
    }

    // ---------------------------------------------------------------- layout

    private void Build()
    {
        _loading = true;
        Sections.Children.Clear();
        Nav.Children.Clear();
        _nav.Clear();
        _sectionJump.Clear();
        _navSelected = null;
        var s = _settings;

        NavGroup("Appearance");
        BuildLookPresets();

        var style = Section("STYLE");
        Choice(style, "Shape", new[] { (IslandMode.DynamicIsland, "Dynamic Island"), (IslandMode.Notch, "Notch"), (IslandMode.Bar, "Thin bar") },
            () => s.Mode, v => s.Mode = v);
        if (s.Mode == IslandMode.Bar) Slider(style, "Stay a pill for", 0, 30, 1, () => s.BarRevealSeconds, v => s.BarRevealSeconds = v, v => v < 0.5 ? "instant" : $"{v:0} s");
        Slider(style, "Size", 0.75, 1.5, 0.05, () => s.IslandScale, v => s.IslandScale = v, v => $"{v * 100:0}%");
        if (s.ShowAdvanced)
        {
            Slider(style, "Corner roundness", 0.2, 1, 0.05, () => s.CornerRoundness, v => s.CornerRoundness = v, v => $"{v * 100:0}%");
            Slider(style, "Outline width", 0, 3, 0.25, () => s.OutlineWidth, v => s.OutlineWidth = v, v => v == 0 ? "Off" : $"{v:0.##} px");
            Slider(style, "Outline opacity", 0, 1, 0.05, () => s.OutlineOpacity, v => s.OutlineOpacity = v, v => $"{v * 100:0}%");
            Slider(style, "Shadow", 0, 1, 0.05, () => s.ShadowStrength, v => s.ShadowStrength = v, v => v == 0 ? "Off" : $"{v * 100:0}%");
        }
        Check(style, "Text shadow on see-through materials (keeps text readable)", () => s.TextShadow, v => s.TextShadow = v);

        var material = Section("MATERIAL");
        Choice(material, null, new[]
        {
            (IslandMaterial.Opaque, "Opaque"),
            (IslandMaterial.Translucent, "Translucent"),
            (IslandMaterial.LiquidGlass, "Liquid Glass"),
        }, () => s.Material, v => s.Material = v, rebuildMaterialOptions: true);
        _materialOptions = new StackPanel();
        material.Children.Add(_materialOptions);
        BuildMaterialOptions();

        var adaptive = Section("ADAPTIVE BACKGROUND");
        Check(adaptive, "Fade over the desktop; use the full material when an app is behind the island",
            () => s.AdaptiveBackground, v => s.AdaptiveBackground = v);
        Slider(adaptive, "Opacity over desktop", 0, 1, 0.05, () => s.DesktopOpacity, v => s.DesktopOpacity = v, v => $"{v * 100:0}%");
        Check(adaptive, "Always use the full material while expanded", () => s.SolidWhenExpanded, v => s.SolidWhenExpanded = v);

        var colors = Section("COLORS");
        Choice(colors, "Accent", new[]
        {
            (AccentSource.Auto, "Auto"),
            (AccentSource.Wallpaper, "Wallpaper"),
            (AccentSource.MediaApp, "Media app"),
            (AccentSource.Custom, "Custom"),
            (AccentSource.Monochrome, "Mono"),
        }, () => s.AccentSource, v => s.AccentSource = v);
        Note(colors, "Auto uses the Wallpaper Engine wallpaper's color, and each media app's own color for media.");
        CustomColorRow(colors);
        Slider(colors, "Background tint", 0, 0.5, 0.02, () => s.BackgroundTint, v => s.BackgroundTint = v, v => v == 0 ? "Off" : $"{v * 100:0}%");

        var text = Section("TEXT & CLOCK");
        Choice(text, "Font", Fonts.Select(f => (f.Family, f.Label)).ToArray(), () => s.FontFamily, v => s.FontFamily = v);
        Choice(text, "Clock", new[]
        {
            (ClockFormat.System, "System"),
            (ClockFormat.TwelveHour, "12-hour"),
            (ClockFormat.TwentyFourHour, "24-hour"),
        }, () => s.ClockFormat, v => s.ClockFormat = v);
        Check(text, "Show seconds", () => s.ShowSeconds, v => s.ShowSeconds = v);
        Check(text, "Show the date in the idle pill", () => s.ShowDateWhenIdle, v => s.ShowDateWhenIdle = v);
        Choice(text, "Clock style", new[]
        {
            (ClockStyle.Classic, "Classic"), (ClockStyle.TimeOnly, "Time only"), (ClockStyle.Stacked, "Stacked"),
            (ClockStyle.Analog, "Analog"), (ClockStyle.Big, "Big"),
        }, () => s.ClockStyle, v => s.ClockStyle = v);
        Choice(text, "Clock font", new[]
        {
            ("Segoe UI Variable", "Modern"), ("Bahnschrift", "Technical"), ("Cascadia Mono", "Mono"), ("Georgia", "Serif"),
            ("Segoe Print", "Handwritten"), ("Segoe UI Light", "Light"),
            ("Bahnschrift Condensed", "Tall"), ("Arial Rounded MT Bold", "Rounded"), ("Segoe UI Black", "Heavy"), ("Bahnschrift Light", "Slim"),
        }, () => s.ClockFont, v => s.ClockFont = v);
        Choice(text, "Big clock look", new[] { (ClockLook.Glass, "Glass"), (ClockLook.Outline, "Outline"), (ClockLook.Solid, "Solid") }, () => s.ClockLook, v => s.ClockLook = v);
        Choice(text, "When idle", new[] { (IdleStyle.Clock, "Show clock"), (IdleStyle.Minimal, "Minimal pill") },
            () => s.IdleStyle, v => s.IdleStyle = v);
        Choice(text, "Home glance (no music)", new[]
        {
            (HomeGlance.Weather, "Weather"),
            (HomeGlance.NextEvent, "Next event"),
            (HomeGlance.Vitals, "RAM / system"),
            (HomeGlance.Todos, "To-dos"),
            (HomeGlance.Focus, "Focus"),
            (HomeGlance.NextAlarm, "Next alarm"),
            (HomeGlance.Clipboard, "Clipboard"),
        }, () => s.HomeGlance, v => s.HomeGlance = v);
        Note(text, "Fills the right side of Home when nothing is playing. Weather is the default.");

        NavGroup("Behavior");
        var interaction = Section("INTERACTION");
        Check(interaction, "Expand on hover (click always works)", () => s.ExpandOnHover, v => s.ExpandOnHover = v);
        Slider(interaction, "Hover delay", 0, 1000, 10, () => s.HoverDelayMs, v => s.HoverDelayMs = (int)v, v => $"{v:0} ms");
        Slider(interaction, "Collapse delay", 0, 1500, 10, () => s.CollapseDelayMs, v => s.CollapseDelayMs = (int)v, v => $"{v:0} ms");
        Slider(interaction, "Back to first page", 0, 120, 1, () => s.ReturnHomeSeconds, v => s.ReturnHomeSeconds = (int)v, v => v == 0 ? "Never" : $"{v:0} s");
        Note(interaction, "After the island has been collapsed this long, it reopens on the first page instead of the page you left.");
        Slider(interaction, "Tray stays", 500, 4000, 100, () => s.TrayLingerMs, v => s.TrayLingerMs = (int)v, v => $"{v / 1000:0.0} s");
        Slider(interaction, "Snooze length", 1, 60, 1, () => s.SnoozeMinutes, v => s.SnoozeMinutes = (int)v, v => $"{v:0} min");
        Slider(interaction, "Carry bubble", 0, 20, 1, () => s.CarrySeconds, v => s.CarrySeconds = (int)v, v => v == 0 ? "Off" : $"{v:0} s");
        Note(interaction, "After a notification or a copy, a small bubble stays beside the pill for this long. Click it to open, shake the mouse to dismiss it.");
        Check(interaction, "Hide automatically in full-screen games, video and presentations", () => s.HideInFullscreen, v => s.HideInFullscreen = v);

        var keys = Section("SHORTCUTS & GESTURES", "Shortcuts");
        Note(keys, "Click a box, then press the shortcut (with Ctrl, Alt, Shift or Win). Backspace clears it.");
        HotkeyRow(keys, "Hide / show island", () => s.ToggleHotkey, v => s.ToggleHotkey = v, showProblem: true);
        HotkeyRow(keys, "Ask Clara (grabs the screen)", () => s.AssistantHotkey, v => s.AssistantHotkey = v);
        Check(keys, "Quick paste picker: your latest copies at the cursor, paste with one key", () => s.QuickPasteEnabled, v => s.QuickPasteEnabled = v);
        HotkeyRow(keys, "Quick paste", () => s.QuickPasteHotkey, v => s.QuickPasteHotkey = v);
        Note(keys, "Pages default to Ctrl+Alt + the first free letter of the name (conflicts skip to the next letter). Change any below, or clear with Backspace.");
        PageHotkeyMap.EnsureDefaults(s.PageHotkeys, s.AssistantHotkey, s.ToggleHotkey, s.QuickPasteHotkey);
        foreach (var page in PageHotkeyMap.PageNames)
        {
            var name = page;
            HotkeyRow(keys, $"Open {PageHotkeyMap.TitleOf(name)}",
                () => s.PageHotkeys.TryGetValue(name, out var h) ? h : "",
                v => s.PageHotkeys[name] = v);
        }
        Check(keys, "Peek-through: hold a key over the island to see and click through it", () => s.CtrlPeek, v => s.CtrlPeek = v);
        Choice(keys, "Peek-through key", new[] { (PeekKey.Alt, "Alt"), (PeekKey.Ctrl, "Ctrl"), (PeekKey.Shift, "Shift") }, () => s.PeekKey, v => s.PeekKey = v);
        Check(keys, "Magic Shake: shake the mouse to dismiss an alert, or hide / show the island", () => s.MagicShake, v => s.MagicShake = v);
        Choice(keys, "Shake sensitivity", new[] { (ShakeSensitivity.Low, "Low"), (ShakeSensitivity.Medium, "Medium"), (ShakeSensitivity.High, "High") },
            () => s.ShakeSensitivity, v => s.ShakeSensitivity = v);
        Check(keys, "Dock effect: page icons swell under the cursor", () => s.DockMagnify, v => s.DockMagnify = v);
        Check(keys, "Hovering a page icon opens that page", () => s.HoverSwitchPages, v => s.HoverSwitchPages = v);
        Check(keys, "Hovering the pill shows the quick tray (recent copies); click to open everything", () => s.HoverQuickTray, v => s.HoverQuickTray = v);
        var resetKeys = new Button { Style = (Style)FindResource("ChipButton"), Content = "Reset shortcuts to defaults", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 2) };
        resetKeys.Click += (_, _) =>
        {
            var d = new AppSettings();
            _settings.ToggleHotkey = d.ToggleHotkey; _settings.AssistantHotkey = d.AssistantHotkey; _settings.QuickPasteHotkey = d.QuickPasteHotkey;
            _settings.PageHotkeys = PageHotkeyMap.BuildDefaults(d.AssistantHotkey, d.ToggleHotkey, d.QuickPasteHotkey);
            _settings.PeekKey = d.PeekKey; _settings.CtrlPeek = d.CtrlPeek; _settings.MagicShake = d.MagicShake; _settings.ShakeSensitivity = d.ShakeSensitivity;
            _settings.NotifyChanged(); _settings.Save();
            Build();
        };
        keys.Children.Add(resetKeys);

        var animation = Section("ANIMATION");
        Slider(animation, "Speed", 0.5, 2.5, 0.1, () => s.AnimationSpeed, v => s.AnimationSpeed = v, v => $"{v:0.0}×");
        Slider(animation, "Bounciness", 0, 1, 0.05, () => s.Bounciness, v => s.Bounciness = v, v => $"{v * 100:0}%");
        Choice(animation, "Home weather motion", new[]
        {
            (WeatherMotion.Lively, "Lively"),
            (WeatherMotion.Cinematic, "Cinematic"),
            (WeatherMotion.Static, "Static"),
        }, () => s.WeatherMotion, v => s.WeatherMotion = v);
        Note(animation, "Applies to every sky (clear, cloudy, rain, snow, fog, thunder). Lively = busy & fast. Cinematic = sparse & slow. Static = rich still frame (lowest CPU). Also under Weather.");

        NavGroup("Media");
        var media = Section("MEDIA");
        Check(media, "Show album art banner when expanded", () => s.ShowArtBanner, v => s.ShowArtBanner = v);
        Check(media, "Animated album art from Apple Music", () => s.MotionArtwork, v => s.MotionArtwork = v);
        Note(media,
            "Plays an album's looping motion artwork, when it has one, in the banner while expanded (works for " +
            "Spotify too if the album is on Apple Music). Uses Apple's unofficial web-player access, the same as " +
            "open-source downloaders, so it may stop working if Apple changes it. Each album is fetched once and " +
            "cached (up to 200 MB).");

        Choice(media, "Progress bar", new[]
        {
            (ProgressStyle.Wavy, "Wavy"), (ProgressStyle.Line, "Line"), (ProgressStyle.Pill, "Thick"),
            (ProgressStyle.Soundwave, "Soundwave"), (ProgressStyle.Dots, "Dots"), (ProgressStyle.Glow, "Glow"),
            (ProgressStyle.Ribbon, "Ribbon"), (ProgressStyle.Aurora, "Aurora"), (ProgressStyle.Pulse, "Pulse"), (ProgressStyle.Beads, "Beads"), (ProgressStyle.Spark, "Spark"),
        }, () => s.ProgressStyle, v => s.ProgressStyle = v);
        Choice(media, "Time on the pill", new[] { (CompactTime.Off, "Off"), (CompactTime.Elapsed, "Elapsed"), (CompactTime.Remaining, "Remaining") },
            () => s.CompactMediaTime, v => s.CompactMediaTime = v);
        Check(media, "Split the collapsed music pill: spinning album disc and pulse bubble beside the title", () => s.MusicSplit, v => s.MusicSplit = v);
        Check(media, "Wave ribbon along the collapsed music pill (cover colours, moves with the music)", () => s.MusicWave, v => s.MusicWave = v);
        Check(media, "Show the time of day on the music pill", () => s.ClockOnMusicPill, v => s.ClockOnMusicPill = v);
        Choice(media, "Music pill wave", new[]
        {
            (WaveStyle.Ribbon, "Ribbon"), (WaveStyle.Silk, "Silk"), (WaveStyle.Tide, "Tide"),
            (WaveStyle.Pulse, "Pulse"), (WaveStyle.Bars, "Bars"), (WaveStyle.Beads, "Beads"),
            (WaveStyle.Aurora, "Aurora"), (WaveStyle.Comet, "Comet"), (WaveStyle.Pixels, "Pixels"),
        }, () => s.WaveStyle, v => s.WaveStyle = v);
        Choice(media, "Audio bars", new[] { (EqualizerLook.Aura, "Aura (cover colours)"), (EqualizerLook.Silver, "Silver"), (EqualizerLook.Song, "Song colour"), (EqualizerLook.Mint, "Mint"), (EqualizerLook.Sunset, "Sunset") }, () => s.EqualizerLook, v => s.EqualizerLook = v);
        Check(media, "Artist name under the title on the collapsed pill", () => s.ShowArtistOnPill, v => s.ShowArtistOnPill = v);
        Check(media, "Thin progress line along the collapsed pill", () => s.CompactProgressLine, v => s.CompactProgressLine = v);
        Check(media, "Find real album art when a browser only gives an icon", () => s.AutoAlbumArt, v => s.AutoAlbumArt = v);
        Check(media, "Synced lyrics", () => s.LyricsEnabled, v => s.LyricsEnabled = v);
        Check(media, "Also show a separate Lyrics page", () => s.LyricsPageEnabled, v => s.LyricsPageEnabled = v);
        Choice(media, "Lyrics font", new[]
        {
            ("Segoe Print", "Print"), ("Ink Free", "Ink"), ("Segoe Script", "Script"),
            ("Lucida Handwriting", "Lucida"), ("Comic Sans MS", "Comic"), ("Georgia", "Georgia"),
            ("Segoe UI Variable", "Plain"), ("Bahnschrift", "Bahnschrift"),
        }, () => s.LyricsFont, v => s.LyricsFont = v);
        Slider(media, "Lyrics size", 13, 26, 1, () => s.LyricsFontSize, v => s.LyricsFontSize = v, v => $"{v:0}");
        Choice(media, "Lyrics colour", new[]
        {
            (LyricsColorMode.Green, "Green (classic)"),
            (LyricsColorMode.Cover, "Cover art"),
            (LyricsColorMode.CoverGradient, "Cover gradient"),
            (LyricsColorMode.Accent, "Island accent"),
            (LyricsColorMode.White, "White"),
            (LyricsColorMode.Custom, "Custom"),
            (LyricsColorMode.CustomGradient, "Custom gradient"),
        }, () => s.LyricsColorMode, v =>
        {
            s.LyricsColorMode = v;
            // Swatches only show for Custom / Custom gradient — rebuild so they appear.
            Dispatcher.InvokeAsync(() =>
            {
                var offset = SettingsScroller.VerticalOffset;
                Build();
                SettingsScroller.ScrollToVerticalOffset(offset);
            });
        });
        LyricsColorRow(media);
        Note(media, "Cover art / cover gradient pull colours from the thumbnail the same way Aura and the music wave do. Custom uses the swatches below.");
        Check(media, "Write Hindi lyrics in English letters (Hinglish)", () => s.RomanizeHindi, v => s.RomanizeHindi = v);
        Check(media, "Show the current lyric in the expanded island", () => s.LyricsInExpanded, v => s.LyricsInExpanded = v);
        Check(media, "Show the current lyric on the collapsed pill", () => s.LyricsInCompact, v => s.LyricsInCompact = v);
        Note(media, "Album art and lyrics are looked up by song title and artist only (iTunes Search and lrclib.net).");

        var activities = Section("ACTIVITIES");
        Check(activities, "Show a second activity as a bubble beside the island (e.g. music while a timer runs)",
            () => s.ShowSecondActivity, v => s.ShowSecondActivity = v);
        Choice(activities, "Clock activities look",
            new[] { (ActivityChrome.Strand, "Glass strand (all three)"), (ActivityChrome.Bubbles, "Round bubbles (up to two)") },
            () => s.ActivityChrome, v => s.ActivityChrome = v);
        Note(activities, "Strand keeps alarm, timer and stopwatch in one liquid-glass piece. Bubbles is the classic round style.");
        Check(activities, "Music bars follow the actual sound", () => s.RealWaveform, v => s.RealWaveform = v);
        Check(activities, "Clicking the music activity opens the music app (hover still expands)",
            () => s.ClickOpensMediaApp, v => s.ClickOpensMediaApp = v);

        var alarms = Section("ALARMS");
        AlarmList(alarms);

        var wallpaper = Section("WALLPAPER ENGINE");
        Check(wallpaper, "Show wallpaper controls when Wallpaper Engine is running",
            () => s.WallpaperEngineControls, v => s.WallpaperEngineControls = v);
        Check(wallpaper, "Mute the wallpaper while music is playing",
            () => s.MuteWallpaperDuringMedia, v => s.MuteWallpaperDuringMedia = v);

        NavGroup("Pages");
        var pages = Section("EXPANDED ISLAND");
        Choice(pages, "Navigation", new[] { (PageNavigation.Tabs, "Tabs"), (PageNavigation.Dots, "Page dots") },
            () => s.PageNavigation, v => s.PageNavigation = v);
        Note(pages, "The expanded island has pages: Home, Notifications, Calendar, To-Do, Notes, Shelf, Weather, Apps, " +
                    "and Wallpaper when Wallpaper Engine is running. Turn pages on or off in their sections below. " +
                    "Click a tab or dot, or scroll the mouse wheel over the island to switch.");
        Check(pages, "Show when an app is using the microphone or camera", () => s.PrivacyIndicator, v => s.PrivacyIndicator = v);

        var identity = Section("NOTIFICATIONS & WINDOWS CALENDAR", navLabel: "Notifications");
        IdentityStatus(identity);
        Check(identity, "Show other apps' notifications in the island", () => s.NotificationsEnabled, v => s.NotificationsEnabled = v);
        Check(identity, "Hide the message text (show only which app)", () => s.NotificationsHideText, v => s.NotificationsHideText = v);
        Slider(identity, "Notification alerts", 2, 12, 0.5, () => s.NotificationSeconds, v => s.NotificationSeconds = v, v => $"{v:0.0} s");
        Note(identity, "Alerts are held back while Do Not Disturb is on, like Windows does.");

        var calendar = Section("CALENDAR");
        Check(calendar, "Show the Calendar page", () => s.CalendarEnabled, v => s.CalendarEnabled = v);
        Check(calendar, "Include calendars added to Windows (Outlook, Calendar app accounts)", () => s.WindowsCalendar, v => s.WindowsCalendar = v);
        IcsLinks(calendar);
        Choice(calendar, "Remind me", new[] { (0, "Off"), (1, "1 min"), (5, "5 min"), (10, "10 min"), (15, "15 min") },
            () => s.CalendarReminderMinutes, v => s.CalendarReminderMinutes = v);

        var pet = Section("COMPANION", "Companion");
        Check(pet, "Healthy nudges (water, stretch, eyes)", () => s.PetReminders, v => s.PetReminders = v);
        Slider(pet, "Nudge every", 10, 120, 5, () => s.PetReminderMinutes, v => s.PetReminderMinutes = (int)v, v => $"{v:0} min");
        Check(pet, "A little pet walks beneath the island", () => s.PetEnabled, v => s.PetEnabled = v);
        Choice(pet, "Pet", new[] { (PetKind.Cat, "Cat"), (PetKind.Dog, "Dog"), (PetKind.Bunny, "Bunny"), (PetKind.Robot, "Robot"), (PetKind.Fox, "Fox"), (PetKind.Panda, "Panda"), (PetKind.Dragon, "Dragon"), (PetKind.Ghost, "Ghost"), (PetKind.Axolotl, "Axolotl"), (PetKind.Wolf, "Wolf") }, () => s.PetKind, v => s.PetKind = v);
        Choice(pet, "Outfit", new[] { (PetOutfit.None, "None"), (PetOutfit.Hat, "Party hat"), (PetOutfit.Bow, "Bow"), (PetOutfit.Glasses, "Glasses"), (PetOutfit.Scarf, "Scarf") }, () => s.PetOutfit, v => s.PetOutfit = v);
        Check(pet, "The pet talks (speech bubbles)", () => s.PetTalks, v => s.PetTalks = v);
        Note(pet, "Right-click the pet to feed it, pet it or send it to nap. Quiet mode (right-click the island) makes it sleep. It walks, naps, yawns, watches your cursor and follows it, dances to music, studies during a focus session, reacts to notifications, timers, copies and low battery, and hops when you click it. It only appears while the island is collapsed.");

        var clip = Section("CLIPBOARD HISTORY", "Clipboard");
        Check(clip, "Keep a history of what I copy", () => s.ClipboardHistoryEnabled, v => s.ClipboardHistoryEnabled = v);
        Check(clip, "Show the Clipboard page", () => s.ClipboardPageEnabled, v => s.ClipboardPageEnabled = v);
        Choice(clip, "Keep history for", new[] { (1, "1 hour"), (6, "6 hours"), (24, "1 day"), (168, "7 days"), (720, "30 days"), (0, "Until full") }, () => s.ClipboardKeepHours, v => s.ClipboardKeepHours = v);
        var wipe = new Button { Style = (Style)FindResource("ChipButton"), Content = "Clear clipboard history", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 2) };
        wipe.Click += (_, _) => { _clipboardHistoryClear?.Invoke(); wipe.Content = "History cleared"; };
        clip.Children.Add(wipe);
        Note(clip, "Up to 100 items are kept on this PC (text, links, images, file lists). Anything a password manager marks private is never saved. Pinned items stay until you delete them.");

        var vitals = Section("SYSTEM VITALS", "System");
        Check(vitals, "Show the System page (RAM, CPU, GPU, network, free-RAM button)", () => s.VitalsEnabled, v => s.VitalsEnabled = v);
        Check(vitals, "Alert me when RAM is nearly full", () => s.VitalsAlertEnabled, v => s.VitalsAlertEnabled = v);
        Slider(vitals, "Alert at", 80, 99, 1, () => s.VitalsAlertPercent, v => s.VitalsAlertPercent = (int)v, v => $"{v:0}%");
        Note(vitals, "The pet worries when RAM passes the limit, and cheers when you free some. Clearing RAM never closes apps; the deepest level needs administrator rights.");

        var focus = Section("FOCUS SESSION", "Focus");
        Check(focus, "Show the Focus page", () => s.FocusEnabled, v => s.FocusEnabled = v);
        Slider(focus, "Focus length", 5, 120, 5, () => s.FocusMinutes, v => s.FocusMinutes = (int)v, v => $"{v:0} min");
        Slider(focus, "Short break", 1, 30, 1, () => s.ShortBreakMinutes, v => s.ShortBreakMinutes = (int)v, v => $"{v:0} min");
        Slider(focus, "Long break", 5, 60, 5, () => s.LongBreakMinutes, v => s.LongBreakMinutes = (int)v, v => $"{v:0} min");
        Slider(focus, "Rounds before long break", 2, 8, 1, () => s.FocusCyclesBeforeLong, v => s.FocusCyclesBeforeLong = (int)v, v => $"{v:0}");
        Check(focus, "Start the next phase automatically", () => s.FocusAutoStart, v => s.FocusAutoStart = v);

        var order = Section("PAGE ORDER", "Page order");
        Note(order, "Drag a page by its handle, or use the arrows. Home always stays first.");
        BuildPageOrder(order);

        NavGroup("Clara");
        var ai = Section("CLARA (AI ASSISTANT)", "Clara");
        var bioBox = new TextBox { Text = s.UserBio, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 90, MaxHeight = 180, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 4, 0, 4) };
        bioBox.TextChanged += (_, _) => Update(() => s.UserBio = bioBox.Text);
        ai.Children.Add(new TextBlock { Text = "About you (Clara reads this every time)", Margin = new Thickness(0, 6, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        ai.Children.Add(bioBox);
        TextRow(ai, "Your name", () => s.UserName, v => s.UserName = v);
        Note(ai, "Clara calls you this and tailors her replies to you. With the cloud model the name is sent along with her instructions; offline it never leaves this PC.");
        Check(ai, "Chat offline with a model on this PC (Ollama) for plain text; pictures go to the cloud", () => s.AssistantUseLocalAi, v => s.AssistantUseLocalAi = v);
        TextRow(ai, "Offline model", () => s.LocalModel, v => s.LocalModel = v);
        Note(ai, "Leave the offline model empty to use the fastest one installed (llama3.2:3b if you have it). Ollama unloads it after about 5 minutes idle; the page loads it ahead of your first message.");
        Check(ai, "Show the Clara page", () => s.AssistantEnabled, v => s.AssistantEnabled = v);
        Check(ai, "Live screen: attach a fresh screenshot to every message", () => s.AssistantLiveScreen, v => s.AssistantLiveScreen = v);
        Check(ai, "Let Clara know the time, what's playing, battery and weather", () => s.ClaraContext, v => s.ClaraContext = v);
        Note(ai, "Clara never ships with a cloud key. You bring your own. Pick order when several are set: Gemini → OpenRouter → Groq.");
        TextRow(ai, "1. Gemini API key (preferred)", () => s.GeminiApiKey, v => { s.GeminiApiKey = v.Trim(); if (s.GeminiApiKey.Length > 0) s.CloudProvider = CloudProvider.Gemini; });
        Note(ai, "Free with a Google sign-in: aistudio.google.com/apikey → Create API key → paste here. Best default for Clara + screenshots.");
        TextRow(ai, "Gemini model", () => s.GeminiModel, v => s.GeminiModel = string.IsNullOrWhiteSpace(v) ? "gemini-2.5-flash" : v.Trim());
        TextRow(ai, "2. OpenRouter API key (optional)", () => s.OpenRouterApiKey, v => { s.OpenRouterApiKey = v.Trim(); if (s.OpenRouterApiKey.Length > 0 && s.GeminiApiKey.Length == 0) s.CloudProvider = CloudProvider.OpenRouter; });
        Note(ai, "One key, many models: openrouter.ai/keys. Used if Gemini isn't set (or as a failsafe after Gemini).");
        TextRow(ai, "OpenRouter model", () => s.OpenRouterModel, v => s.OpenRouterModel = string.IsNullOrWhiteSpace(v) ? "google/gemini-2.5-flash" : v.Trim());
        TextRow(ai, "3. Groq API key (failsafe)", () => s.GroqApiKey, v => s.GroqApiKey = v.Trim());
        TextRow(ai, "Groq model", () => s.GroqModel, v => s.GroqModel = v.Trim());
        Note(ai, "Groq is last resort (rate limits hit fast). console.groq.com/keys. Leave blank if you don't want it.");
        var forget = new Button { Style = (Style)FindResource("ChipButton"), Content = "Clear Clara's memory", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 2) };
        forget.Click += (_, _) => { DIsland.Services.ClaraMemory.Shared.Clear(); forget.Content = "Memory cleared"; };
        ai.Children.Add(forget);
        Note(ai, $"Press {s.AssistantHotkey} anywhere to grab your screen and ask about it. Keys stay only in %AppData%\\DIsland\\settings.json on this PC — never in the installer.");

        var notes = Section("TO-DO & NOTES", navLabel: "To-Do & Notes");
        Check(notes, "Show the To-Do page", () => s.TodoEnabled, v => s.TodoEnabled = v);
        Check(notes, "Show the Notes page", () => s.NotesEnabled, v => s.NotesEnabled = v);
        Note(notes, "Click a text box in the island to type; press Esc or click anywhere else to give the keyboard " +
                    "back. Tasks and notes are saved only on this PC, as you type.");

        var shelf = Section("FILE SHELF");
        Check(shelf, "Show the Shelf page (drag files onto the island to keep them)", () => s.ShelfEnabled, v => s.ShelfEnabled = v);
        Check(shelf, "Keep files on the shelf after dragging them out", () => s.ShelfKeepAfterDrag, v => s.ShelfKeepAfterDrag = v);
        Note(shelf, "The shelf remembers where files are; it doesn't copy them. Double-click an item to open it.");

        var weather = Section("WEATHER");
        Check(weather, "Show the Weather page (optional — home glance / clock don't need this)", () => s.WeatherEnabled, v => s.WeatherEnabled = v);
        Choice(weather, "Location", new[] { (true, "My location"), (false, "A city") },
            () => s.WeatherUseDeviceLocation, v => s.WeatherUseDeviceLocation = v);
        CitySearch(weather);
        Choice(weather, "Units", new[]
        {
            (TemperatureUnit.Auto, "Auto"),
            (TemperatureUnit.Celsius, "°C"),
            (TemperatureUnit.Fahrenheit, "°F"),
        }, () => s.TemperatureUnit, v => s.TemperatureUnit = v);
        Check(weather, "Show the weather next to the clock (and on the Home glance)", () => s.WeatherInIdlePill, v => s.WeatherInIdlePill = v);
        Check(weather, "Weather in its own round bubble (not inside the clock pill)", () => s.WeatherSeparate, v => s.WeatherSeparate = v);
        Choice(weather, "Home weather motion", new[]
        {
            (WeatherMotion.Lively, "Lively"),
            (WeatherMotion.Cinematic, "Cinematic"),
            (WeatherMotion.Static, "Static"),
        }, () => s.WeatherMotion, v => s.WeatherMotion = v);
        Note(weather, "Applies to every sky (clear, cloudy, rain, snow, fog, thunder). Lively = busy & fast. Cinematic = sparse & slow. Static = rich still frame (lowest CPU). Also under Animation.");
        Note(weather, "You can leave the Weather page off and still get the forecast on Home / the idle pill. Forecasts from Open-Meteo (free, no account), and your town's name from OpenStreetMap. \"My location\" uses Windows location, rounded to about 1 km before it's sent.");

        var quickApps = Section("QUICK APPS");
        Note(quickApps, $"The Apps page. Up to {AppSettings.MaxQuickApps} apps from the Start menu.");
        Slider(quickApps, "Icon size", 16, 48, 2, () => s.QuickAppIconSize, v => s.QuickAppIconSize = v, v => $"{v:0} px");
        _quickAppsPanel = new StackPanel();
        quickApps.Children.Add(_quickAppsPanel);
        BuildQuickApps();

        NavGroup("System");
        var alerts = Section("ALERTS");
        Check(alerts, "Show when a device connects or disconnects (USB, Bluetooth, monitors)",
            () => s.DeviceAlerts, v => s.DeviceAlerts = v);
        Check(alerts, "Caps Lock / Num Lock", () => s.LockKeyAlerts, v => s.LockKeyAlerts = v);
        Check(alerts, "Microphone muted, Energy Saver, Wi-Fi and VPN changes", () => s.StatusAlerts, v => s.StatusAlerts = v);
        Check(alerts, "Do Not Disturb turning on or off", () => s.FocusAlerts, v => s.FocusAlerts = v);
        Check(alerts, "Copied to clipboard", () => s.CopyAlerts, v => s.CopyAlerts = v);
        Check(alerts, "Show the copied text in the alert", () => s.ClipboardPreview, v => s.ClipboardPreview = v);
        Check(alerts, "Pasted (Ctrl+V or Shift+Insert)", () => s.PasteAlerts, v => s.PasteAlerts = v);
        Note(alerts, "Password managers mark copied passwords as private; those are never shown. Pasting " +
                     "from a right-click menu can't be detected.");
        Slider(alerts, "Volume / brightness", 1, 5, 0.5, () => s.OsdSeconds, v => s.OsdSeconds = v, v => $"{v:0.0} s");
        Slider(alerts, "Battery & device alerts", 1, 8, 0.5, () => s.AlertSeconds, v => s.AlertSeconds = v, v => $"{v:0.0} s");

        var position = Section("POSITION");
        Check(position, "With several screens, follow the cursor to the screen it stays on", () => s.FollowCursorMonitor, v => s.FollowCursorMonitor = v);
        Slider(position, "Top offset", 0, 120, 1, () => s.TopOffset, v => s.TopOffset = v, v => $"{v:0} px");

        var system = Section("SYSTEM");
        Check(system, "Hide the Windows volume flyout", () => s.HideVolumeFlyout, v => s.HideVolumeFlyout = v);
        var startup = new CheckBox { Content = "Start with Windows", IsChecked = StartupManager.IsEnabled };
        startup.Click += (_, _) =>
        {
            try { StartupManager.SetEnabled(startup.IsChecked == true); }
            catch (Exception) { /* registry write blocked by policy */ }
            startup.IsChecked = StartupManager.IsEnabled;
        };
        system.Children.Add(startup);

        var updates = Section("UPDATES");
        Check(updates, "Check for updates automatically (once a day)", () => s.CheckForUpdates, v => s.CheckForUpdates = v);
        Check(updates, "Download and install updates when the island is idle", () => s.AutoInstallUpdates, v => s.AutoInstallUpdates = v);
        Note(updates,
            "Installed copies (setup.exe) talk to github.com/vibhoram/lumen-app. When you ship a new " +
            "Lumen-Setup-x.y.z.exe + .sha256, friends get a pill alert and — if auto-install is on — the " +
            "update installs itself when nothing's running. Loose Debug folders can't self-update.");
        UpdateControls(updates);

        var about = Section("ABOUT");
        var aboutHead = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        var webserAbout = WebserMark.Create(40);
        webserAbout.Margin = new Thickness(0, 0, 12, 0);
        webserAbout.Cursor = Cursors.Hand;
        webserAbout.MouseLeftButtonUp += (_, _) => OpenUrl("https://webser.app");
        aboutHead.Children.Add(webserAbout);
        var aboutTitles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        aboutTitles.Children.Add(new TextBlock { Text = "Lumen", FontSize = 15, FontWeight = FontWeights.SemiBold });
        aboutTitles.Children.Add(new TextBlock { Text = "A Webser studio app", FontSize = 12, Foreground = Secondary, Margin = new Thickness(0, 2, 0, 0) });
        aboutHead.Children.Add(aboutTitles);
        about.Children.Add(aboutHead);
        about.Children.Add(new TextBlock { Text = "A personal island for Windows: music, focus, Clara, clipboard and a little pet.", Foreground = Secondary, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap });
        about.Children.Add(new TextBlock { Text = "Made by Vibhor Maheshwari", FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 0), TextWrapping = TextWrapping.Wrap });
        about.Children.Add(LinkRow("Webser", "https://webser.app", "Studio · webser.app"));
        about.Children.Add(LinkRow("GitHub", $"https://github.com/{UpdateService.Repository}", UpdateService.Repository));
        // D-Island License 1.0 §3(a) requires this exact credit line to stay visible.
        about.Children.Add(new TextBlock { Text = "Based on D-Island by h7 (ibuildrigs) - https://github.com/H7gamer/d-island", FontSize = 11, Foreground = Secondary, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap, Opacity = 0.55 });
        var terms = new TextBlock
        {
            Text = LoadLegalText("TERMS.txt"),
            FontSize = 11.5,
            Foreground = Secondary,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 10, 0, 0),
            Visibility = Visibility.Collapsed,
        };
        var showTerms = new Button { Style = (Style)FindResource("ChipButton"), Content = "Terms of use", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
        showTerms.Click += (_, _) => terms.Visibility = terms.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        about.Children.Add(showTerms);
        about.Children.Add(terms);
        var openLegal = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        void LegalChip(string file, string label)
        {
            var path = System.IO.Path.Combine(AppContext.BaseDirectory, file);
            if (!File.Exists(path)) return;
            var b = new Button { Style = (Style)FindResource("ChipButton"), Content = label, Margin = new Thickness(0, 0, 8, 0) };
            b.Click += (_, _) =>
            {
                try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
                catch (Exception) { /* no association */ }
            };
            openLegal.Children.Add(b);
        }
        LegalChip("TERMS.txt", "Open TERMS.txt");
        LegalChip("PRIVACY.txt", "Open PRIVACY.txt");
        LegalChip("LICENSE.txt", "Open LICENSE.txt");
        about.Children.Add(openLegal);

        CreditText.Text = "Lumen  ·  Webser  ·  webser.app";
        WebserMarkHost.Child = WebserMark.Create(16);

        _loading = false;
        Dispatcher.InvokeAsync(() =>
        {
            UpdateNavSelection();
            if (_pendingJump is { } pending) ApplyJump(pending);
        }, DispatcherPriority.Loaded); // after layout
    }

    /// <summary>One-click looks (built-in and your own), a save box, and the Advanced switch.</summary>
    private void BuildLookPresets()
    {
        var panel = Section("LOOK PRESETS", "Looks");
        var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        void Chip(LookPreset preset, bool custom)
        {
            var chip = new Button { Style = (Style)FindResource("ChipButton"), Content = preset.Name, Margin = new Thickness(0, 0, 6, 6), ToolTip = custom ? "Right-click to delete" : null };
            chip.Click += (_, _) =>
            {
                var offset = SettingsScroller.VerticalOffset;
                Update(() => LookPresets.Apply(_settings, preset));
                Build();
                SettingsScroller.ScrollToVerticalOffset(offset);
            };
            if (custom)
                chip.MouseRightButtonUp += (_, _) =>
                {
                    var offset = SettingsScroller.VerticalOffset;
                    Update(() => _settings.CustomPresets.Remove(preset));
                    Build();
                    SettingsScroller.ScrollToVerticalOffset(offset);
                };
            wrap.Children.Add(chip);
        }
        foreach (var preset in LookPresets.BuiltIn) Chip(preset, false);
        foreach (var preset in _settings.CustomPresets.ToList()) Chip(preset, true);
        panel.Children.Add(wrap);

        var row = new Grid { Margin = new Thickness(0, 2, 0, 6) };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var name = new TextBox { Padding = new Thickness(8, 5, 8, 5), VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Name for your look" };
        var save = new Button { Style = (Style)FindResource("ChipButton"), Content = "Save current look", Margin = new Thickness(8, 0, 0, 0) };
        Grid.SetColumn(save, 1);
        save.Click += (_, _) =>
        {
            var text = name.Text.Trim();
            if (text.Length == 0) { name.Focus(); return; }
            var offset = SettingsScroller.VerticalOffset;
            Update(() =>
            {
                _settings.CustomPresets.RemoveAll(p => p.Name.Equals(text, StringComparison.OrdinalIgnoreCase));
                _settings.CustomPresets.Add(LookPresets.Capture(_settings, text));
            });
            Build();
            SettingsScroller.ScrollToVerticalOffset(offset);
        };
        row.Children.Add(name);
        row.Children.Add(save);
        panel.Children.Add(row);
        Check(panel, "Advanced: show every slider", () => _settings.ShowAdvanced, v =>
        {
            _settings.ShowAdvanced = v;
            Dispatcher.InvokeAsync(() => { var offset = SettingsScroller.VerticalOffset; Build(); SettingsScroller.ScrollToVerticalOffset(offset); });
        });
    }

    private static readonly (string Name, double Blur, double Shine, double Rim, double Vibrancy, double Bend, double Tint)[] GlassPresets =
    {
        ("Crystal", 0.30, 0.95, 0.15, 0.75, 0.70, 0.18),
        ("Frosted", 0.85, 0.70, 0.08, 0.55, 0.40, 0.30),
        ("Clear", 0.05, 1.00, 0.20, 0.50, 0.85, 0.06),
        ("Smoke", 0.60, 0.45, 0.05, 0.30, 0.35, 0.55),
        ("Vivid", 0.40, 0.90, 0.18, 1.00, 0.65, 0.20),
    };

    private void GlassPresetRow(Panel panel)
    {
        var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        foreach (var preset in GlassPresets)
        {
            var chip = new Button { Style = (Style)FindResource("ChipButton"), Content = preset.Name, Margin = new Thickness(0, 0, 6, 4) };
            var captured = preset;
            chip.Click += (_, _) => ApplyGlassPreset(captured);
            wrap.Children.Add(chip);
        }
        panel.Children.Add(wrap);
    }

    /// <summary>A preset sets all the glass sliders at once; null restores the shipped defaults.</summary>
    private void ApplyGlassPreset((string Name, double Blur, double Shine, double Rim, double Vibrancy, double Bend, double Tint)? preset)
    {
        var d = new AppSettings();
        Update(() =>
        {
            _settings.GlassBlur = preset?.Blur ?? d.GlassBlur;
            _settings.GlassShine = preset?.Shine ?? d.GlassShine;
            _settings.GlassRim = preset?.Rim ?? d.GlassRim;
            _settings.GlassVibrancy = preset?.Vibrancy ?? d.GlassVibrancy;
            _settings.GlassRefraction = preset?.Bend ?? d.GlassRefraction;
            _settings.GlassTint = preset?.Tint ?? d.GlassTint;
        });
        BuildMaterialOptions();
    }

    /// <summary>The slider(s) that apply to the chosen material.</summary>
    private void BuildMaterialOptions()
    {
        if (_materialOptions is null) return;
        var wasLoading = _loading;
        _loading = true;
        _materialOptions.Children.Clear();
        var s = _settings;
        switch (s.Material)
        {
            case IslandMaterial.Translucent:
                Slider(_materialOptions, "Opacity", 0.15, 1, 0.05, () => s.BackgroundOpacity, v => s.BackgroundOpacity = v, v => $"{v * 100:0}%");
                break;
            case IslandMaterial.LiquidGlass:
                GlassPresetRow(_materialOptions);
                if (s.ShowAdvanced)
                {
                    Slider(_materialOptions, "Blur", 0, 1, 0.05, () => s.GlassBlur, v => s.GlassBlur = v,
                        v => v == 0 ? "Clear" : v >= 1 ? "Frosted" : $"{v * 100:0}%");
                    Slider(_materialOptions, "Shininess", 0, 1, 0.05, () => s.GlassShine, v => s.GlassShine = v,
                        v => v == 0 ? "Matte" : $"{v * 100:0}%");
                    Slider(_materialOptions, "Edge light", 0, 1, 0.05, () => s.GlassRim, v => s.GlassRim = v, v => v == 0 ? "Off" : $"{v * 100:0}%");
                    Slider(_materialOptions, "Vibrancy", 0, 1, 0.05, () => s.GlassVibrancy, v => s.GlassVibrancy = v, v => v == 0 ? "Natural" : $"{v * 100:0}%");
                    Slider(_materialOptions, "Light bend", 0, 1, 0.05, () => s.GlassRefraction, v => s.GlassRefraction = v,
                        v => v == 0 ? "None" : $"{v * 100:0}%");
                    Slider(_materialOptions, "Tint", 0, 0.9, 0.02, () => s.GlassTint, v => s.GlassTint = v, v => v == 0 ? "None" : $"{v * 100:0}%");
                }
                Choice(_materialOptions, "Blur engine", new[]
                {
                    (GlassEngine.Auto, "Auto"),
                    (GlassEngine.Gpu, "GPU"),
                    (GlassEngine.ScreenCapture, "Screen capture"),
                    (GlassEngine.Lens, "Liquid lens (GPU)"),
                }, () => s.GlassEngine, v => s.GlassEngine = v);
                var resetGlass = new Button { Style = (Style)FindResource("ChipButton"), Content = "Reset glass to defaults", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 2) };
                resetGlass.Click += (_, _) => ApplyGlassPreset(null);
                _materialOptions.Children.Add(resetGlass);
                Note(_materialOptions,
                    "GPU: Windows draws what's behind the island and the GPU blurs it. Near-zero CPU, and the island " +
                    "stays visible in screenshots. It uses an undocumented Windows API, so it's tested on each Windows " +
                    "build before use. Screen capture: works everywhere, but uses more CPU and hides the island from " +
                    "screenshots while blurring. Auto picks GPU when the test passed.");
                break;
            default:
                Note(_materialOptions, "Solid background.");
                break;
        }
        _loading = wasLoading;
    }

    // ---------------------------------------------------------------- updates

    private Action? _updateStatusRefresh;

    /// <summary>Current version, update status, and "Check for updates" / "Install now".</summary>
    private void UpdateControls(Panel panel)
    {
        var status = new TextBlock { Foreground = Secondary, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 6) };
        var check = new Button { Style = (Style)FindResource("ChipButton"), Content = "Check for updates", Margin = new Thickness(0, 0, 8, 0) };
        var install = new Button { Style = (Style)FindResource("ChipButton"), Content = "Install now", Margin = new Thickness(0, 0, 8, 0) };
        var open = new Button { Style = (Style)FindResource("ChipButton"), Content = "Release notes", Margin = new Thickness(0, 0, 8, 0) };
        var whatsNew = new Button { Style = (Style)FindResource("ChipButton"), Content = "What's new", Margin = new Thickness(0) };
        whatsNew.Click += (_, _) => (Application.Current as App)?.ShowWhatsNew(null);
        var row = new WrapPanel { Margin = new Thickness(0, 0, 0, 4), Children = { check, install, open, whatsNew } };
        panel.Children.Add(status);
        panel.Children.Add(row);

        void Refresh()
        {
            var u = App.Updates;
            var current = $"You have version {UpdateService.CurrentVersion}.";
            status.Text = u?.State switch
            {
                UpdateState.Checking => $"{current} Checking…",
                UpdateState.UpToDate => $"{current} It's the latest.",
                UpdateState.Available when !UpdateService.IsInstalled =>
                    $"{current} Version {u.Latest?.Version} is available. This copy wasn't installed with the setup program, so download it from GitHub.",
                UpdateState.Available => $"{current} Version {u.Latest?.Version} is available.",
                UpdateState.Downloading => $"{current} Downloading version {u.Latest?.Version}…",
                UpdateState.ReadyToInstall when !_settings.AutoInstallUpdates =>
                    $"{current} Version {u.Latest?.Version} is downloaded and verified. Click Install now.",
                UpdateState.ReadyToInstall => u.WaitingFor is { } reason
                    ? $"{current} Version {u.Latest?.Version} is downloaded and verified. It installs as soon as nothing is in the way (now: {reason})."
                    : $"{current} Version {u.Latest?.Version} is downloaded and verified, and installs in a moment.",
                UpdateState.Installing => $"Installing version {u.Latest?.Version}…",
                UpdateState.Failed => $"{current} Update check failed: {u.Error}.",
                _ => _settings.LastUpdateCheck is { } last ? $"{current} Last checked {last.ToLocalTime():g}." : current,
            };
            check.IsEnabled = u is not null && u.State is not (UpdateState.Checking or UpdateState.Downloading or UpdateState.Installing);
            install.Visibility = u?.State == UpdateState.ReadyToInstall ? Visibility.Visible : Visibility.Collapsed;
            open.Visibility = u?.Latest is not null && u.Latest.Version > UpdateService.CurrentVersion ? Visibility.Visible : Visibility.Collapsed;
        }

        check.Click += async (_, _) =>
        {
            if (App.Updates is { } u) await u.CheckAsync(manual: true);
        };
        install.Click += (_, _) => App.Updates?.Install();
        open.Click += (_, _) =>
        {
            var url = App.Updates?.Latest?.PageUrl ?? $"https://github.com/{UpdateService.Repository}/releases";
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        };

        if (_updateStatusRefresh is not null && App.Updates is { } previous) previous.Changed -= _updateStatusRefresh;
        _updateStatusRefresh = () => Dispatcher.InvokeAsync(Refresh);
        if (App.Updates is { } updates) updates.Changed += _updateStatusRefresh;
        Refresh();
    }

    // ---------------------------------------------------------------- alarms

    /// <summary>Alarms: time (HH:mm), daily or once, on/off, label; plus "Add alarm".</summary>
    private void AlarmList(Panel panel)
    {
        Note(panel, "Alarms ring in the island (with sound) while Lumen is running. Click the island to stop one.");
        var list = new StackPanel();
        panel.Children.Add(list);

        void Save() => Update(() => _settings.Alarms = _settings.Alarms.ToList()); // notify + save

        void Fill()
        {
            list.Children.Clear();
            foreach (var alarm in _settings.Alarms)
            {
                var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                var remove = SmallButton("", "Delete alarm");
                remove.Click += (_, _) =>
                {
                    SmartTime.RecordAlarmRemoved(_settings, alarm.TimeOfDay);
                    _settings.Alarms.Remove(alarm);
                    Save();
                    Fill();
                };
                DockPanel.SetDock(remove, Dock.Right);
                row.Children.Add(remove);

                var enabled = new CheckBox { IsChecked = alarm.Enabled, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
                enabled.Click += (_, _) => { alarm.Enabled = enabled.IsChecked == true; Save(); };
                DockPanel.SetDock(enabled, Dock.Left);
                row.Children.Add(enabled);

                var time = new TextBox { Text = alarm.Time, Width = 64, ToolTip = "24-hour time, e.g. 07:30" };
                time.LostFocus += (_, _) =>
                {
                    if (TimeSpan.TryParse(time.Text.Trim(), out var t) && t >= TimeSpan.Zero && t < TimeSpan.FromDays(1))
                    {
                        alarm.Time = $"{t.Hours:00}:{t.Minutes:00}";
                        alarm.Enabled = true;
                        enabled.IsChecked = true;
                        Save();
                    }
                    time.Text = alarm.Time;
                };
                DockPanel.SetDock(time, Dock.Left);
                row.Children.Add(time);

                var daily = new CheckBox { Content = "Daily", IsChecked = alarm.Daily, Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
                daily.Click += (_, _) => { alarm.Daily = daily.IsChecked == true; Save(); };
                DockPanel.SetDock(daily, Dock.Left);
                row.Children.Add(daily);

                var label = new TextBox { Text = alarm.Label, ToolTip = "Label (optional)" };
                label.LostFocus += (_, _) => { alarm.Label = label.Text.Trim(); Save(); };
                row.Children.Add(label);
                list.Children.Add(row);
            }
        }
        Fill();

        var add = new Button { Style = (Style)FindResource("ChipButton"), Content = "Add alarm", Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        add.Click += (_, _) =>
        {
            var next = DateTime.Now.AddHours(1);
            _settings.Alarms.Add(new Alarm { Time = $"{next.Hour:00}:00" });
            Save();
            Fill();
        };
        panel.Children.Add(add);
    }

    // ---------------------------------------------------------------- identity & calendar links

    /// <summary>Whether the one-time setup is done, with a button to run it.</summary>
    private void IdentityStatus(Panel panel)
    {
        if (PackageIdentity.HasIdentity)
        {
            string access;
            try
            {
                access = Windows.UI.Notifications.Management.UserNotificationListener.Current.GetAccessStatus() switch
                {
                    Windows.UI.Notifications.Management.UserNotificationListenerAccessStatus.Allowed => "notification access allowed",
                    Windows.UI.Notifications.Management.UserNotificationListenerAccessStatus.Denied =>
                        "notification access denied: allow it in Windows Settings > Privacy & security > Notifications",
                    _ => "Windows will ask for notification access",
                };
            }
            catch (Exception)
            {
                access = "notification access unknown";
            }
            Note(panel, $"Set up ✓ ({access}).");
            return;
        }

        Note(panel, "Windows only lets apps read notifications and the Windows calendar if they have a package " +
                    "identity. The one-time setup registers one for Lumen: it downloads Microsoft's packaging " +
                    "tools (about 100 MB, once), creates a signing certificate, and Windows asks for permission once " +
                    "to trust it. Lumen restarts when it's done.");
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
        var setup = new Button { Style = (Style)FindResource("ChipButton"), Content = "Set up…", Margin = new Thickness(0) };
        setup.Click += (_, _) =>
        {
            PackageIdentity.RunSetup();
            setup.IsEnabled = false;
            setup.Content = "Running… (a console window shows progress)";
        };
        row.Children.Add(setup);
        if (System.IO.File.Exists(PackageIdentity.SetupLog))
        {
            var log = new Button { Style = (Style)FindResource("ChipButton"), Content = "Last setup log", Margin = new Thickness(8, 0, 0, 0) };
            log.Click += (_, _) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(PackageIdentity.SetupLog) { UseShellExecute = true });
            row.Children.Add(log);
        }
        panel.Children.Add(row);
    }

    /// <summary>The list of iCal links with remove buttons, and a box to add one.</summary>
    private void IcsLinks(Panel panel)
    {
        Note(panel, "iCal links: Google Calendar > Settings > your calendar > \"Secret address in iCal format\"; " +
                    "Outlook.com > Settings > Shared calendars > Publish > ICS; iCloud > Share calendar > Public.");
        var list = new StackPanel();
        panel.Children.Add(list);

        void Fill()
        {
            list.Children.Clear();
            foreach (var url in _settings.CalendarIcsUrls)
            {
                var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                var remove = SmallButton("", "Remove");
                remove.Click += (_, _) =>
                {
                    Update(() => _settings.CalendarIcsUrls = _settings.CalendarIcsUrls.Where(u => u != url).ToList());
                    Fill();
                };
                DockPanel.SetDock(remove, Dock.Right);
                row.Children.Add(remove);
                // Show only the host: the rest of a secret address is a password.
                var host = Uri.TryCreate(url.Replace("webcal://", "https://"), UriKind.Absolute, out var uri) ? uri.Host : url;
                row.Children.Add(new TextBlock { Text = $"{host}  (link hidden)", VerticalAlignment = VerticalAlignment.Center, Foreground = Secondary });
                list.Children.Add(row);
            }
        }
        Fill();

        var add = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        add.ColumnDefinitions.Add(new ColumnDefinition());
        add.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var box = new TextBox { ToolTip = "Paste an iCal / webcal link and press Enter" };
        var button = new Button { Style = (Style)FindResource("ChipButton"), Content = "Add", Margin = new Thickness(8, 0, 0, 0) };
        Grid.SetColumn(button, 1);
        add.Children.Add(box);
        add.Children.Add(button);
        panel.Children.Add(add);

        void Add()
        {
            var url = box.Text.Trim();
            if (!(url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)
                  || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                || _settings.CalendarIcsUrls.Contains(url))
                return;
            Update(() => _settings.CalendarIcsUrls = _settings.CalendarIcsUrls.Append(url).ToList());
            box.Text = "";
            Fill();
        }
        button.Click += (_, _) => Add();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter) Add();
        };
    }

    // ---------------------------------------------------------------- weather city

    /// <summary>Search box + results; picking one switches weather to that city.</summary>
    private void CitySearch(Panel panel)
    {
        var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        var current = new TextBlock
        {
            Text = _settings.WeatherPlace is { Length: > 0 } place ? place : "No city chosen",
            Foreground = Secondary,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        row.Children.Add(current);
        var box = new TextBox { ToolTip = "Type a city and press Enter" };
        Grid.SetColumn(box, 1);
        row.Children.Add(box);
        panel.Children.Add(row);

        var results = new StackPanel { Margin = new Thickness(150, 0, 0, 0) };
        panel.Children.Add(results);
        CancellationTokenSource? pending = null;

        async void Search()
        {
            var query = box.Text.Trim();
            if (query.Length < 2) return;
            pending?.Cancel();
            var cancel = pending = new CancellationTokenSource();
            results.Children.Clear();
            results.Children.Add(new TextBlock { Text = "Searching…", Foreground = Faint });
            IReadOnlyList<Place> places;
            try
            {
                places = await WeatherService.SearchAsync(query, cancel.Token);
            }
            catch (Exception)
            {
                if (cancel.IsCancellationRequested) return;
                places = Array.Empty<Place>();
            }
            if (cancel.IsCancellationRequested) return;
            results.Children.Clear();
            if (places.Count == 0) results.Children.Add(new TextBlock { Text = "No places found", Foreground = Faint });
            foreach (var p in places)
            {
                var item = new Border
                {
                    Background = Brushes.Transparent,
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(8, 4, 8, 4),
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Child = new TextBlock
                    {
                        Inlines =
                        {
                            new System.Windows.Documents.Run(p.Name),
                            new System.Windows.Documents.Run($"  {p.Detail}") { Foreground = Secondary },
                        },
                    },
                };
                item.MouseEnter += (_, _) => item.Background = Hover;
                item.MouseLeave += (_, _) => item.Background = Brushes.Transparent;
                item.MouseLeftButtonUp += (_, _) =>
                {
                    Update(() =>
                    {
                        _settings.WeatherPlace = p.Name;
                        _settings.WeatherLatitude = p.Latitude;
                        _settings.WeatherLongitude = p.Longitude;
                        _settings.WeatherUseDeviceLocation = false;
                    });
                    Build(); // reflect "A city" and the new name
                };
                results.Children.Add(item);
            }
        }

        box.KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter) Search();
        };
    }

    // ---------------------------------------------------------------- hide / show shortcut

    /// <summary>Click the box and press a combination; Backspace or Delete clears it.</summary>
    private void HotkeyRow(Panel panel, string label, Func<string> get, Action<string> set, bool showProblem = false)
    {
        var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.2, GridUnitType.Star) });
        row.Children.Add(new TextBlock
        {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 12, 0),
        });

        var box = new TextBox
        {
            Text = string.IsNullOrEmpty(get()) ? "None" : get(),
            IsReadOnly = true,
            IsReadOnlyCaretVisible = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MinWidth = 140,
            Cursor = Cursors.Hand,
            ToolTip = "Click, then press a shortcut (with Ctrl, Alt, Shift or Win). Backspace clears it.",
        };
        var problem = new TextBlock { Foreground = Faint, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        void ShowProblem()
        {
            problem.Text = showProblem ? _settings.HotkeyProblem ?? "" : "";
            problem.Visibility = showProblem && _settings.HotkeyProblem is not null ? Visibility.Visible : Visibility.Collapsed;
        }

        box.GotKeyboardFocus += (_, _) => box.Text = "Press a shortcut…";
        box.LostKeyboardFocus += (_, _) =>
            box.Text = string.IsNullOrEmpty(get()) ? "None" : get();
        box.PreviewKeyDown += (_, e) =>
        {
            e.Handled = true;
            var key = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
            string? text;
            if (key is System.Windows.Input.Key.Back or System.Windows.Input.Key.Delete)
                text = "";
            else if (key is System.Windows.Input.Key.LeftCtrl or System.Windows.Input.Key.RightCtrl
                     or System.Windows.Input.Key.LeftAlt or System.Windows.Input.Key.RightAlt
                     or System.Windows.Input.Key.LeftShift or System.Windows.Input.Key.RightShift
                     or System.Windows.Input.Key.LWin or System.Windows.Input.Key.RWin)
                return; // wait for the actual key
            else if (System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.None)
                return; // a bare key would take over normal typing everywhere
            else
                text = Hotkey.Format(System.Windows.Input.Keyboard.Modifiers, key);

            Update(() => set(text));
            box.Text = text.Length == 0 ? "None" : text;
            ShowProblem();
            System.Windows.Input.Keyboard.ClearFocus();
        };
        Grid.SetColumn(box, 1);
        row.Children.Add(box);
        panel.Children.Add(row);
        panel.Children.Add(problem);
        ShowProblem();
    }

    // ---------------------------------------------------------------- quick apps

    private StackPanel? _quickAppsPanel;
    private IReadOnlyList<InstalledApp>? _installedApps;

    /// <summary>The chosen apps (reorder / remove) and an "Add app" picker.</summary>
    private void BuildQuickApps()
    {
        if (_quickAppsPanel is null) return;
        _quickAppsPanel.Children.Clear();
        var apps = _settings.QuickApps;

        for (var i = 0; i < apps.Count; i++)
        {
            var index = i;
            var id = apps[i];
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };

            var remove = SmallButton("", "Remove");
            remove.Click += (_, _) => EditQuickApps(list => list.RemoveAt(index));
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);

            var up = SmallButton("", "Move left");
            up.IsEnabled = index > 0;
            up.Click += (_, _) => EditQuickApps(list => (list[index - 1], list[index]) = (list[index], list[index - 1]));
            DockPanel.SetDock(up, Dock.Right);
            row.Children.Add(up);

            var icon = new Image { Source = QuickAppsService.GetIcon(id, 32), Width = 20, Height = 20, Margin = new Thickness(0, 0, 10, 0) };
            DockPanel.SetDock(icon, Dock.Left);
            row.Children.Add(icon);
            row.Children.Add(new TextBlock
            {
                Text = QuickAppsService.GetName(id) ?? "(not installed)",
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            _quickAppsPanel.Children.Add(row);
        }

        if (apps.Count >= AppSettings.MaxQuickApps) return;

        var picker = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0) };
        var add = new Button
        {
            Style = (Style)FindResource("ChipButton"),
            Content = "Add app…",
            Margin = new Thickness(0, 6, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        add.Click += async (_, _) =>
        {
            add.Visibility = Visibility.Collapsed;
            picker.Visibility = Visibility.Visible;
            await BuildPickerAsync(picker);
        };
        _quickAppsPanel.Children.Add(add);
        _quickAppsPanel.Children.Add(picker);
    }

    private async Task BuildPickerAsync(StackPanel picker)
    {
        var search = new TextBox { Margin = new Thickness(0, 0, 0, 6) };
        var results = new StackPanel();
        picker.Children.Add(search);
        var resultsScroller = new ScrollViewer
        {
            MaxHeight = 260,
            Style = (Style)FindResource("SlimScroll"),
            Content = results,
        };
        WheelScrolling.Attach(resultsScroller, pixelsPerNotch: 36);
        picker.Children.Add(resultsScroller);
        results.Children.Add(new TextBlock { Text = "Loading apps…", Foreground = Faint });
        search.Focus();

        _installedApps ??= await QuickAppsService.ListAsync();

        void Fill()
        {
            results.Children.Clear();
            var query = search.Text.Trim();
            // Icons are extracted per row, so cap the list; typing narrows it.
            var matches = _installedApps
                .Where(a => !_settings.QuickApps.Contains(a.Id)
                            && (query.Length == 0 || a.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)))
                .Take(40)
                .ToList();
            if (matches.Count == 0) results.Children.Add(new TextBlock { Text = "No matching apps", Foreground = Faint });
            foreach (var app in matches)
            {
                // A plain row rather than a Button: the shared button template centers its content.
                var item = new Border
                {
                    Background = Brushes.Transparent,
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(8, 4, 8, 4),
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Child = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Children =
                        {
                            new Image { Source = QuickAppsService.GetIcon(app.Id, 32), Width = 20, Height = 20, Margin = new Thickness(0, 0, 10, 0) },
                            new TextBlock { Text = app.Name, VerticalAlignment = VerticalAlignment.Center },
                        },
                    },
                };
                item.MouseEnter += (_, _) => item.Background = Hover;
                item.MouseLeave += (_, _) => item.Background = Brushes.Transparent;
                item.MouseLeftButtonUp += (_, _) => EditQuickApps(list => list.Add(app.Id));
                results.Children.Add(item);
            }
        }

        search.TextChanged += (_, _) => Fill();
        Fill();
    }

    private void EditQuickApps(Action<List<string>> edit)
    {
        var list = new List<string>(_settings.QuickApps);
        edit(list);
        Update(() => _settings.QuickApps = list.Take(AppSettings.MaxQuickApps).ToList());
        BuildQuickApps();
    }

    private Button SmallButton(string glyph, string tooltip) => new()
    {
        Style = (Style)FindResource("IconButton"),
        Width = 30,
        Height = 26,
        ToolTip = tooltip,
        Content = new TextBlock { Style = (Style)FindResource("Glyph"), Text = glyph, FontSize = 11 },
    };

    private void CustomColorRow(Panel panel)
    {
        var row = new WrapPanel { Margin = new Thickness(0, 4, 0, 4) };
        foreach (var hex in Swatches)
        {
            var color = (Color)ColorConverter.ConvertFromString(hex);
            var swatch = new Button
            {
                Style = (Style)FindResource("IconButton"),
                Width = 28,
                Height = 28,
                Margin = new Thickness(0, 0, 6, 0),
                ToolTip = hex,
                Content = new Ellipse { Width = 18, Height = 18, Fill = new SolidColorBrush(color) },
            };
            swatch.Click += (_, _) => SetCustomColor(hex);
            row.Children.Add(swatch);
        }

        var box = new TextBox { Text = _settings.CustomAccent, Width = 90, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        box.TextChanged += (_, _) =>
        {
            if (_loading) return;
            try
            {
                if (ColorConverter.ConvertFromString(box.Text.Trim()) is Color)
                    SetCustomColor(box.Text.Trim(), updateBox: false);
            }
            catch (FormatException) { /* still typing */ }
        };
        row.Children.Add(box);
        _customColorBox = box;
        panel.Children.Add(row);
    }

    private TextBox? _customColorBox;
    private TextBox? _lyricsColorBox;
    private TextBox? _lyricsColorBoxB;

    private void SetCustomColor(string hex, bool updateBox = true)
    {
        Update(() =>
        {
            _settings.CustomAccent = hex;
            _settings.AccentSource = AccentSource.Custom;
        });
        if (updateBox && _customColorBox is not null)
        {
            _loading = true;
            _customColorBox.Text = hex;
            _loading = false;
        }
        // Reflect the switch to "Custom" in the accent choice.
        Build();
    }

    /// <summary>Swatches + hex for lyrics custom / custom-gradient colours (Green default stays untouched).</summary>
    private void LyricsColorRow(StackPanel panel)
    {
        var mode = _settings.LyricsColorMode;
        if (mode is not (LyricsColorMode.Custom or LyricsColorMode.CustomGradient)) return;

        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 2) };
        void AddSwatch(StackPanel into, string hex, bool second)
        {
            Color color;
            try { color = (Color)ColorConverter.ConvertFromString(hex)!; }
            catch { return; }
            var btn = new Button
            {
                Style = (Style)FindResource("IconButton"),
                Width = 28, Height = 28, Margin = new Thickness(0, 0, 6, 0), ToolTip = hex,
                Content = new Ellipse { Width = 18, Height = 18, Fill = new SolidColorBrush(color) },
            };
            btn.Click += (_, _) =>
            {
                Update(() =>
                {
                    if (second) _settings.LyricsCustomColorB = hex;
                    else _settings.LyricsCustomColor = hex;
                });
                Build();
            };
            into.Children.Add(btn);
        }

        foreach (var hex in new[] { "#FF30D158", "#FFFF375F", "#FFFF9F0A", "#FF64D2FF", "#FFBF5AF2", "#FFFFFFFF", "#FFFFD60A", "#FFFF6482" })
            AddSwatch(row, hex, second: false);

        TextBox Box(string value, Action<string> set)
        {
            var box = new TextBox { Text = value, Width = 90, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
            box.TextChanged += (_, _) =>
            {
                if (_loading) return;
                try
                {
                    if (ColorConverter.ConvertFromString(box.Text.Trim()) is Color)
                        Update(() => set(box.Text.Trim()));
                }
                catch (FormatException) { }
            };
            return box;
        }

        _lyricsColorBox = Box(_settings.LyricsCustomColor, v => _settings.LyricsCustomColor = v);
        row.Children.Add(_lyricsColorBox);
        panel.Children.Add(row);

        if (mode == LyricsColorMode.CustomGradient)
        {
            var rowB = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };
            rowB.Children.Add(new TextBlock { Text = "→", Opacity = 0.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            foreach (var hex in new[] { "#FF64D2FF", "#FFBF5AF2", "#FFFF9F0A", "#FF30D158", "#FFFFFFFF", "#FFFF375F" })
                AddSwatch(rowB, hex, second: true);
            _lyricsColorBoxB = Box(_settings.LyricsCustomColorB, v => _settings.LyricsCustomColorB = v);
            rowB.Children.Add(_lyricsColorBoxB);
            panel.Children.Add(rowB);
        }
    }

    // ---------------------------------------------------------------- builders

    private readonly List<(TextBlock Header, Border Item)> _nav = new();
    private readonly Dictionary<string, (TextBlock Header, Border Card)> _sectionJump = new(StringComparer.OrdinalIgnoreCase);
    private Border? _navSelected;
    private string? _pendingJump;

    private StackPanel Section(string title, string? navLabel = null)
    {
        var header = new TextBlock
        {
            Text = title,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = Secondary,
            Margin = new Thickness(0, 18, 0, 6),
        };
        Sections.Children.Add(header);
        var panel = new StackPanel();
        // Each section sits on a rounded card.
        var card = new Border
        {
            // a glass card: light gathered at the top, a thin lit rim
            Background = _backdropOn ? (Brush)FindResource("GlassFill") : Frozen(Color.FromArgb(0xFF, 0x1F, 0x1F, 0x23)),
            BorderBrush = _backdropOn ? (Brush)FindResource("GlassRim") : Frozen(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(18, 10, 18, 10),
            Child = panel,
        };
        Sections.Children.Add(card);
        // "WALLPAPER ENGINE" → "Wallpaper Engine"
        var label = navLabel ?? System.Globalization.CultureInfo.CurrentCulture.TextInfo.ToTitleCase(title.ToLowerInvariant());
        AddNavItem(label, header);
        _sectionJump[label] = (header, card);
        _sectionJump[title] = (header, card);
        return panel;
    }

    /// <summary>Scrolls to a section (nav label or title) and briefly highlights the card.</summary>
    public void JumpTo(string section)
    {
        _pendingJump = section;
        if (!IsLoaded || !_sectionJump.ContainsKey(section))
        {
            // Build may not have run yet — retry after layout.
            Dispatcher.InvokeAsync(() =>
            {
                if (_pendingJump is { } pending) ApplyJump(pending);
            }, DispatcherPriority.Loaded);
            return;
        }
        Dispatcher.InvokeAsync(() => ApplyJump(section), DispatcherPriority.Loaded);
    }

    private void ApplyJump(string section)
    {
        if (!_sectionJump.TryGetValue(section, out var target)) return;
        _pendingJump = null;
        Sections.UpdateLayout();
        var y = target.Header.TransformToAncestor(Sections).Transform(new Point(0, 0)).Y - target.Header.Margin.Top + 4;
        SettingsScroller.ScrollToVerticalOffset(Math.Max(0, y));
        UpdateNavSelection();

        // One pulse on the card rim so the deep-link target is obvious without fighting glass fills.
        var rim = new SolidColorBrush(Color.FromRgb(0x0A, 0x84, 0xFF));
        var priorBrush = target.Card.BorderBrush;
        var priorThickness = target.Card.BorderThickness;
        target.Card.BorderBrush = rim;
        target.Card.BorderThickness = new Thickness(2);
        var fade = new ColorAnimation(Color.FromRgb(0x0A, 0x84, 0xFF), Color.FromArgb(0x00, 0x0A, 0x84, 0xFF), TimeSpan.FromMilliseconds(1600))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        fade.Completed += (_, _) =>
        {
            target.Card.BorderBrush = priorBrush;
            target.Card.BorderThickness = priorThickness;
        };
        rim.BeginAnimation(SolidColorBrush.ColorProperty, fade);
    }

    /// <summary>Quiet group label in the sidebar (Appearance / Behavior / …).</summary>
    private void NavGroup(string title)
    {
        Nav.Children.Add(new TextBlock
        {
            Text = title.ToUpperInvariant(),
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            Foreground = Faint,
            Margin = new Thickness(10, _nav.Count == 0 && Nav.Children.Count == 0 ? 4 : 14, 10, 4),
            IsHitTestVisible = false,
        });
    }

    /// <summary>A sidebar entry with a small vector icon; scrolls its section to the top.</summary>
    private void AddNavItem(string title, TextBlock header)
    {
        var scale = new ScaleTransform(1, 1);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(NavIcon(title));
        row.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        var item = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 0, 0, 2),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            Child = row,
            RenderTransform = scale,
            RenderTransformOrigin = new Point(0.5, 0.5),
        };
        item.MouseEnter += (_, _) =>
        {
            if (item != _navSelected) item.Background = Hover;
            AnimateScale(scale, 1.03);
        };
        item.MouseLeave += (_, _) =>
        {
            if (item != _navSelected) item.Background = Brushes.Transparent;
            AnimateScale(scale, 1);
        };
        item.MouseLeftButtonUp += (_, _) =>
        {
            var y = header.TransformToAncestor(Sections).Transform(new Point(0, 0)).Y - header.Margin.Top + 4;
            SettingsScroller.ScrollToVerticalOffset(Math.Max(0, y));
            AnimateScale(scale, 0.97, 1);
        };
        Nav.Children.Add(item);
        _nav.Add((header, item));
    }

    private static void AnimateScale(ScaleTransform scale, double to, double? then = null)
    {
        var anim = new DoubleAnimation(to, TimeSpan.FromMilliseconds(120))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        if (then is { } back)
        {
            anim.Completed += (_, _) =>
            {
                var settle = new DoubleAnimation(back, TimeSpan.FromMilliseconds(140))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                };
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, settle);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, settle);
            };
        }
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
    }

    /// <summary>Tiny stroked icons (Path geometry) — no asset files, crisp at any DPI.</summary>
    private static FrameworkElement NavIcon(string title)
    {
        var key = title.Trim().ToLowerInvariant();
        var data = key switch
        {
            "looks" => "M12,3 L14.5,9 L21,9.5 L16,14 L17.5,21 L12,17.5 L6.5,21 L8,14 L3,9.5 L9.5,9 Z",
            "style" => "M4,7 H20 M4,12 H20 M4,17 H14",
            "material" => "M4,16 L12,4 L20,16 Z M8,16 H16",
            "adaptive background" => "M4,6 H20 V18 H4 Z M4,12 H20",
            "colors" => "M12,4 A8,8 0 1 1 11.9,4 M12,8 A4,4 0 1 0 12.1,8",
            "text & clock" => "M12,4 V12 L17,15 M12,2 A10,10 0 1 1 11.9,2",
            "interaction" => "M9,4 L15,12 L11,12 L13,20 L7,12 L11,12 Z",
            "shortcuts" => "M4,8 H8 V12 H4 Z M10,8 H14 V12 H10 Z M16,8 H20 V12 H16 Z M7,14 H17 V18 H7 Z",
            "animation" => "M4,12 Q8,4 12,12 Q16,20 20,12",
            "media" => "M6,6 H14 V18 H6 Z M14,9 L20,6 V18 L14,15 Z",
            "activities" or "alarms" or "focus" => "M12,4 A8,8 0 1 1 11.9,4 M12,8 V12 L15,14",
            "wallpaper engine" => "M4,6 H20 V18 H4 Z M8,14 L11,10 L14,13 L16,11 L20,16 H4 Z",
            "expanded island" or "page order" => "M6,8 H18 A4,4 0 0 1 18,16 H6 A4,4 0 0 1 6,8 Z",
            "notifications" => "M8,17 H16 M12,3 A5,5 0 0 1 17,8 V13 L19,16 H5 L7,13 V8 A5,5 0 0 1 12,3",
            "calendar" => "M5,6 H19 V19 H5 Z M5,10 H19 M9,4 V8 M15,4 V8",
            "companion" => "M8,14 C8,10 10,8 12,8 C14,8 16,10 16,14 M9,18 H15 M10,11 H10.2 M14,11 H14.2",
            "clipboard" => "M9,4 H15 V6 H19 V20 H5 V6 H9 Z",
            "system" or "vitals" or "system vitals" => "M6,8 H18 V16 H6 Z M9,16 V19 H15 V16 M10,11 H14",
            "clara" => "M12,4 A6,6 0 0 1 18,10 V14 A6,6 0 0 1 6,14 V10 A6,6 0 0 1 12,4 M9,18 H15",
            "to-do & notes" => "M6,6 H18 V20 H6 Z M9,10 H15 M9,14 H13",
            "file shelf" => "M4,8 H10 L12,10 H20 V18 H4 Z",
            "weather" => "M8,14 A4,4 0 1 1 14,10 A3.5,3.5 0 1 1 16,16 H8",
            "quick apps" => "M5,5 H10 V10 H5 Z M14,5 H19 V10 H14 Z M5,14 H10 V19 H5 Z M14,14 H19 V19 H14 Z",
            "alerts" => "M12,4 L20,18 H4 Z M12,10 V14 M12,16 V17",
            "position" => "M12,4 A6,6 0 0 1 18,12 C18,16 12,21 12,21 C12,21 6,16 6,12 A6,6 0 0 1 12,4 M12,10 A2,2 0 1 0 12.1,10",
            "about" => "M12,3 A9,9 0 1 1 11.9,3 M11,10 H13 V17 H11 Z M11,7 H13 V9 H11 Z",
            "updates" => "M12,4 V8 M12,4 A8,8 0 1 1 6,8 M10,6 L12,4 L14,6",
            _ => "M6,8 H18 A4,4 0 0 1 18,16 H6 A4,4 0 0 1 6,8 Z",
        };
        return new Viewbox
        {
            Width = 14,
            Height = 14,
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(data),
                Stroke = Frozen(Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF)),
                StrokeThickness = 1.4,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Fill = Brushes.Transparent,
                Width = 24,
                Height = 24,
                Stretch = Stretch.Uniform,
            },
        };
    }

    /// <summary>Highlights the sidebar entry of the section at the top of the view.</summary>
    private void UpdateNavSelection()
    {
        if (_nav.Count == 0 || !IsLoaded) return;
        var current = _nav[0].Item;
        foreach (var (header, item) in _nav)
        {
            if (!header.IsVisible) continue; // not laid out (yet)
            var y = header.TransformToAncestor(Sections).Transform(new Point(0, 0)).Y;
            if (y - SettingsScroller.VerticalOffset > 60) break;
            current = item;
        }
        // At the very bottom the last sections can't reach the top; pick the last one.
        if (SettingsScroller.VerticalOffset >= SettingsScroller.ScrollableHeight - 1) current = _nav[^1].Item;
        if (current == _navSelected) return;
        if (_navSelected is not null) _navSelected.Background = Brushes.Transparent;
        _navSelected = current;
        current.Background = Selected;
    }

    private static void Note(Panel panel, string text) =>
        panel.Children.Add(new TextBlock
        {
            Text = text,
            Foreground = Faint,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 4),
        });

    /// <summary>Set by the island so Settings can wipe the clipboard history.</summary>
    internal static Action? _clipboardHistoryClear;

    private static readonly (string Key, string Label)[] OrderablePages =
    {
        ("Lyrics", "Lyrics"), ("Assistant", "Clara"), ("Clipboard", "Clipboard"), ("Focus", "Focus"), ("Notifications", "Notifications"), ("Calendar", "Calendar"),
        ("Todo", "To-Do"), ("Notes", "Notes"), ("Shelf", "Shelf"), ("Weather", "Weather"), ("Vitals", "System"), ("Apps", "Apps"),
    };

    private List<string> CurrentOrder()
    {
        var saved = _settings.PageOrder;
        return OrderablePages.Select(p => p.Key).OrderBy(k => { var i = saved.IndexOf(k); return i < 0 ? int.MaxValue : i; }).ToList();
    }

    /// <summary>Which setting switches each page on (the same ones as the "Show the ... page" checkboxes elsewhere in Settings).</summary>
    private static readonly Dictionary<string, string> PageSwitch = new()
    {
        ["Lyrics"] = nameof(AppSettings.LyricsPageEnabled), ["Assistant"] = nameof(AppSettings.AssistantEnabled),
        ["Clipboard"] = nameof(AppSettings.ClipboardPageEnabled), ["Focus"] = nameof(AppSettings.FocusEnabled),
        ["Notifications"] = nameof(AppSettings.NotificationsEnabled), ["Calendar"] = nameof(AppSettings.CalendarEnabled),
        ["Todo"] = nameof(AppSettings.TodoEnabled), ["Notes"] = nameof(AppSettings.NotesEnabled),
        ["Shelf"] = nameof(AppSettings.ShelfEnabled), ["Weather"] = nameof(AppSettings.WeatherEnabled),
        ["Vitals"] = nameof(AppSettings.VitalsEnabled),
    };

    /// <summary>
    /// A reorderable list: grab a row anywhere on its left side and drag (the others slide out of the way as you go),
    /// or use the arrows. Each row has the page's on/off switch, wired to the same setting as everywhere else.
    /// </summary>
    private void BuildPageOrder(Panel host)
    {
        var list = new StackPanel();
        host.Children.Add(list);

        void Move(int from, int to)
        {
            var order = CurrentOrder();
            if (to < 0 || to >= order.Count || from == to) return;
            var item = order[from];
            order.RemoveAt(from);
            order.Insert(to, item);
            Update(() => _settings.PageOrder = order);
            Rebuild();
        }

        void Rebuild()
        {
            list.Children.Clear();
            var order = CurrentOrder();
            var shifts = new TranslateTransform[order.Count];
            var offsets = new double[order.Count];
            var rows = new Border[order.Count];

            void Slide(int j, double to)
            {
                if (Math.Abs(offsets[j] - to) < 0.5) return;
                offsets[j] = to;
                shifts[j].BeginAnimation(TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(to, TimeSpan.FromMilliseconds(150))
                    { EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } });
            }

            for (var i = 0; i < order.Count; i++)
            {
                var index = i;
                var key = order[i];
                var label = OrderablePages.First(p => p.Key == key).Label;
                shifts[i] = new TranslateTransform();
                var row = new Border
                {
                    CornerRadius = new CornerRadius(12),
                    Background = Frozen(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)),
                    Padding = new Thickness(10, 5, 8, 5),
                    Margin = new Thickness(0, 2, 0, 2),
                    RenderTransform = shifts[i],
                };
                rows[i] = row;
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition());
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var grip = new Border { Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.SizeAll, Padding = new Thickness(0, 4, 0, 4) };
                var gripRow = new StackPanel { Orientation = Orientation.Horizontal };
                gripRow.Children.Add(new TextBlock { Text = "\u2630", FontSize = 14, Opacity = 0.55, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center });
                var name = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
                gripRow.Children.Add(name);
                grip.Child = gripRow;
                grid.Children.Add(grip);

                // the page's own on/off switch (Apps is always on)
                if (PageSwitch.TryGetValue(key, out var propertyName))
                {
                    var property = typeof(AppSettings).GetProperty(propertyName)!;
                    var toggle = new CheckBox { IsChecked = (bool)property.GetValue(_settings)!, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Show this page" };
                    toggle.Click += (_, _) =>
                    {
                        Update(() => property.SetValue(_settings, toggle.IsChecked == true));
                        // the matching "Show the ... page" checkboxes elsewhere in Settings pick up the new value
                        Dispatcher.InvokeAsync(() => { var offset = SettingsScroller.VerticalOffset; Build(); SettingsScroller.ScrollToVerticalOffset(offset); });
                    };
                    Grid.SetColumn(toggle, 1);
                    grid.Children.Add(toggle);
                    name.Opacity = toggle.IsChecked == true ? 1 : 0.45;
                }

                var arrows = new StackPanel { Orientation = Orientation.Horizontal };
                foreach (var (glyph, delta) in new[] { ("\u2191", -1), ("\u2193", 1) })
                {
                    var b = new Button { Style = (Style)FindResource("ChipButton"), Content = glyph, Margin = new Thickness(4, 0, 0, 0), MinWidth = 30 };
                    b.Click += (_, _) => Move(index, index + delta);
                    arrows.Children.Add(b);
                }
                Grid.SetColumn(arrows, 2);
                grid.Children.Add(arrows);
                row.Child = grid;

                // ---- drag: the row follows the pointer 1:1, the others slide aside
                var dragging = false;
                double startY = 0, rowH = 0;
                var target = index;
                grip.MouseLeftButtonDown += (_, e) =>
                {
                    dragging = true;
                    startY = e.GetPosition(list).Y;
                    rowH = row.ActualHeight + row.Margin.Top + row.Margin.Bottom;
                    target = index;
                    System.Windows.Controls.Panel.SetZIndex(row, 10);
                    row.Background = Frozen(Color.FromArgb(0x38, 0x0A, 0x84, 0xFF));
                    grip.CaptureMouse();
                    e.Handled = true;
                };
                grip.MouseMove += (_, e) =>
                {
                    if (!dragging) return;
                    var dy = Math.Clamp(e.GetPosition(list).Y - startY, -index * rowH, (order.Count - 1 - index) * rowH);
                    shifts[index].BeginAnimation(TranslateTransform.YProperty, null);
                    shifts[index].Y = dy;
                    target = Math.Clamp((int)Math.Round(index + dy / rowH), 0, order.Count - 1);
                    for (var j = 0; j < order.Count; j++)
                    {
                        if (j == index) continue;
                        var to = 0.0;
                        if (j > index && j <= target) to = -rowH;
                        else if (j < index && j >= target) to = rowH;
                        Slide(j, to);
                    }
                };
                grip.MouseLeftButtonUp += (_, _) =>
                {
                    if (!dragging) return;
                    dragging = false;
                    grip.ReleaseMouseCapture();
                    var settle = new System.Windows.Media.Animation.DoubleAnimation((target - index) * rowH, TimeSpan.FromMilliseconds(130))
                        { EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } };
                    settle.Completed += (_, _) => { if (target != index) Move(index, target); else Rebuild(); };
                    shifts[index].BeginAnimation(TranslateTransform.YProperty, settle);
                };
                list.Children.Add(row);
            }
        }
        Rebuild();
    }

    private void TextRow(Panel panel, string label, Func<string> get, Action<string> set)
    {
        // Label above the field — long Clara labels were overflowing under a 150 px column.
        var stack = new StackPanel { Margin = new Thickness(0, 6, 0, 4) };
        stack.Children.Add(new TextBlock
        {
            Text = label,
            Foreground = Secondary,
            FontSize = 12,
            Margin = new Thickness(2, 0, 0, 4),
            TextWrapping = TextWrapping.Wrap,
        });
        var box = new TextBox { Text = get(), HorizontalAlignment = HorizontalAlignment.Stretch };
        box.TextChanged += (_, _) => Update(() => set(box.Text));
        stack.Children.Add(box);
        panel.Children.Add(stack);
    }

    private void Check(Panel panel, string label, Func<bool> get, Action<bool> set)
    {
        var box = new CheckBox { IsChecked = get(), Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap } };
        box.Click += (_, _) => Update(() => set(box.IsChecked == true));
        panel.Children.Add(box);
    }

    private void Choice<T>(Panel panel, string? label, (T Value, string Text)[] options, Func<T> get, Action<T> set,
        bool rebuildMaterialOptions = false)
    {
        var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = label is null ? new GridLength(0) : new GridLength(140) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (label is not null)
            row.Children.Add(new TextBlock
            {
                Text = label,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 10, 0),
            });

        var group = $"g{_groupId++}";
        var wrap = new WrapPanel();
        foreach (var (value, text) in options)
        {
            var radio = new RadioButton
            {
                GroupName = group,
                Content = text,
                IsChecked = EqualityComparer<T>.Default.Equals(get(), value),
            };
            radio.Checked += (_, _) =>
            {
                if (_loading) return;
                Update(() => set(value));
                if (rebuildMaterialOptions) BuildMaterialOptions();
            };
            wrap.Children.Add(radio);
        }
        Grid.SetColumn(wrap, 1);
        row.Children.Add(wrap);
        panel.Children.Add(row);
    }

    private void Slider(Panel panel, string label, double min, double max, double step,
        Func<double> get, Action<double> set, Func<double, string> format)
    {
        var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });

        var slider = new Slider
        {
            Minimum = min,
            Maximum = max,
            Value = get(),
            TickFrequency = step,
            IsSnapToTickEnabled = true,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 8, 0),
        };
        var value = new TextBlock
        {
            Text = format(slider.Value),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Secondary,
        };
        slider.ValueChanged += (_, e) =>
        {
            value.Text = format(e.NewValue);
            Update(() => set(e.NewValue));
        };

        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(slider, 1);
        Grid.SetColumn(value, 2);
        row.Children.Add(text);
        row.Children.Add(slider);
        row.Children.Add(value);
        panel.Children.Add(row);
    }

    private void Update(Action apply)
    {
        if (_loading) return;
        apply();
        _settings.NotifyChanged();
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static UIElement LinkRow(string label, string url, string display)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        row.Children.Add(new TextBlock { Text = $"{label}: ", Foreground = Secondary, FontSize = 12 });
        var link = new TextBlock
        {
            Text = display,
            FontSize = 12,
            Foreground = Frozen(Color.FromRgb(0x64, 0xD2, 0xFF)),
            TextDecorations = TextDecorations.Underline,
            Cursor = Cursors.Hand,
        };
        link.MouseLeftButtonUp += (_, _) => OpenUrl(url);
        row.Children.Add(link);
        return row;
    }

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception) { /* no browser */ }
    }

    private static string LoadLegalText(string fileName)
    {
        try
        {
            var path = System.IO.Path.Combine(AppContext.BaseDirectory, fileName);
            if (File.Exists(path)) return File.ReadAllText(path).Trim();
        }
        catch (Exception) { /* missing from output */ }
        return "Terms file missing from this install. See LICENSE.txt and PRIVACY.txt next to Lumen, or https://webser.app.";
    }

    private void OnResetClick(object sender, RoutedEventArgs e)
    {
        _settings.ResetToDefaults();
        Build();
        _settings.NotifyChanged();
        _settings.Save();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnWebserClick(object sender, MouseButtonEventArgs e) => OpenUrl("https://webser.app");
}
