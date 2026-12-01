using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using FlashTest.Core.Diagnostics;
using FlashTest.Core.Downloads;
using FlashTest.Core.Iso;
using FlashTest.Core.Models;
using FlashTest.Core.Partitioning;
using FlashTest.Core.Themes;
using FlashTest.Core.Windows;

namespace FlashTest.App;

public partial class MainWindow : Window
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private static readonly SolidColorBrush DarkPendingBrush = Freeze(Color.FromArgb(140, 30, 41, 59));
    private static readonly SolidColorBrush LightPendingBrush = Freeze(Color.FromArgb(130, 203, 213, 225));
    private static readonly SolidColorBrush WrittenBrush = Freeze(Color.FromRgb(56, 189, 248));
    private static readonly SolidColorBrush HealthyBrush = Freeze(Color.FromRgb(16, 185, 129));
    private static readonly SolidColorBrush BadBrush = Freeze(Color.FromRgb(239, 68, 68));
    private static readonly SolidColorBrush FakeWrapBrush = Freeze(Color.FromRgb(245, 158, 11));

    private readonly WindowsDriveEnumerator _enumerator = new();
    private readonly FlashScanner _scanner = new();
    private readonly ObservableCollection<BlockTileItem> _blockTiles = [];
    private readonly List<ChunkResult?> _liveChunks = [];
    private readonly DispatcherTimer _liveTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly DispatcherTimer _ambientTimer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly DispatcherTimer _tempTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly Stopwatch _ambientStopwatch = Stopwatch.StartNew();
    private readonly Stopwatch _scanStopwatch = new();
    private readonly Stopwatch _blockStopwatch = new();

    private readonly string _downloadsRoot = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "Downloads",
        "FlashTest");

    private readonly ObservableCollection<DownloadItemViewModel> _visibleDownloads = [];
    private readonly List<DownloadItemViewModel> _allDownloads = [];
    private string _currentDownloadFilter = "All";

    private readonly ObservableCollection<ThemeCardViewModel> _visibleThemes = [];
    private readonly WeatherParticleEngine _weatherEngine;
    private string _currentThemeId = ThemeCatalog.DefaultThemeId;
    private string _currentThemeFilter = "All";

    private CancellationTokenSource? _scanCts;
    private CancellationTokenSource? _downloadCts;
    private ScanReport? _lastReport;
    private int? _lastScannedDiskNumber;
    private ScanMode? _lastScanMode;
    private PartitionPlan? _currentPlan;
    private bool _isBusy;
    private bool _isDownloading;
    private bool _isLightTheme;
    private bool _isDrawerCollapsed;
    private bool _ovgorskiyLoaded;

    public MainWindow()
    {
        InitializeComponent();
        InitializeVectorIcons();
        _weatherEngine = new WeatherParticleEngine(WeatherEffectsCanvas);
        BlockMapItems.ItemsSource = _blockTiles;
        DownloadCatalogItems.ItemsSource = _visibleDownloads;
        ThemeCardsItems.ItemsSource = _visibleThemes;

        _liveTimer.Tick += LiveTimer_Tick;
        _ambientTimer.Tick += AmbientTimer_Tick;
        _tempTimer.Tick += TempTimer_Tick;
        _ambientTimer.Start();
        _tempTimer.Start();

        ApplyTheme(_isLightTheme);
        HighlightActiveThemeFilterButton("All");
        InitializeDownloadCatalog();
        RefreshDrives(preserveSelection: false);
        UpdateDownloadSafetyBanner();
    }

    private void InitializeVectorIcons()
    {
        ToggleDrawerIconPath.Data = ThemeVectorIcons.CollapseArrow;
        DiagnosticsNavIconPath.Data = ThemeVectorIcons.Diagnostics;
        DownloadsNavIconPath.Data = ThemeVectorIcons.Downloads;
        ThemesNavIconPath.Data = ThemeVectorIcons.Palette;
        TemperatureIconPath.Data = ThemeVectorIcons.Thermometer;
        ThemesHeaderIconPath.Data = ThemeVectorIcons.Palette;
        PolarityDarkIconPath.Data = ThemeVectorIcons.Moon;
        PolarityLightIconPath.Data = ThemeVectorIcons.Sun;
        FilterAllIconPath.Data = ThemeVectorIcons.GridAll;
        FilterSeasonsIconPath.Data = ThemeVectorIcons.Leaf;
        FilterCustomIconPath.Data = ThemeVectorIcons.Sparkles;
        FilterBaseIconPath.Data = ThemeVectorIcons.Crystal;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyDwmTheme(_isLightTheme);
    }

    private void ApplyDwmTheme(bool isLight)
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                int dark = isLight ? 0 : 1;
                DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
                int corner = DwmwcpRound;
                DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref corner, sizeof(int));
            }
        }
        catch
        {
            // Ignore on older Windows builds
        }
    }

    // ==================== NAVIGATION TABS ====================

    private void TabDiagnosticsButton_Click(object sender, RoutedEventArgs e) => SwitchSection(0);
    private void TabDownloadsButton_Click(object sender, RoutedEventArgs e) => SwitchSection(1);
    private void TabThemesButton_Click(object sender, RoutedEventArgs e) => SwitchSection(2);
    private void GoToDiagnosticsButton_Click(object sender, RoutedEventArgs e) => SwitchSection(0);

    private void ToggleDrawerButton_Click(object sender, RoutedEventArgs e)
    {
        _isDrawerCollapsed = !_isDrawerCollapsed;
        var textVis = _isDrawerCollapsed ? Visibility.Collapsed : Visibility.Visible;

        NavDrawerBorder.Width = _isDrawerCollapsed ? 76 : 244;
        DrawerLogoBorder.Visibility = textVis;
        DrawerBrandTextPanel.Visibility = textVis;
        DrawerNavHeaderText.Visibility = textVis;
        NavDiagnosticsLabel.Visibility = textVis;
        NavDownloadsLabel.Visibility = textVis;
        NavThemesLabel.Visibility = textVis;
        TemperatureHelpBadge.Visibility = textVis;

        var navAlign = _isDrawerCollapsed ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        TabDiagnosticsButton.HorizontalContentAlignment = navAlign;
        TabDownloadsButton.HorizontalContentAlignment = navAlign;
        TabThemesButton.HorizontalContentAlignment = navAlign;

        if (_isDrawerCollapsed)
        {
            Grid.SetColumn(ToggleDrawerButton, 0);
            Grid.SetColumnSpan(ToggleDrawerButton, 3);
            ToggleDrawerButton.Width = double.NaN;
            ToggleDrawerButton.Height = 40;
            ToggleDrawerButton.HorizontalAlignment = HorizontalAlignment.Stretch;
            ToggleDrawerButton.HorizontalContentAlignment = HorizontalAlignment.Center;
            ToggleDrawerIconPath.Data = ThemeVectorIcons.MenuLines;
            TemperatureBadgePanel.HorizontalAlignment = HorizontalAlignment.Center;
            TemperatureIconBox.Margin = new Thickness(0, 0, 4, 0);
        }
        else
        {
            Grid.SetColumn(ToggleDrawerButton, 2);
            Grid.SetColumnSpan(ToggleDrawerButton, 1);
            ToggleDrawerButton.Width = 34;
            ToggleDrawerButton.Height = 34;
            ToggleDrawerButton.HorizontalAlignment = HorizontalAlignment.Right;
            ToggleDrawerButton.HorizontalContentAlignment = HorizontalAlignment.Center;
            ToggleDrawerIconPath.Data = ThemeVectorIcons.CollapseArrow;
            TemperatureBadgePanel.HorizontalAlignment = HorizontalAlignment.Left;
            TemperatureIconBox.Margin = new Thickness(0, 0, 6, 0);
        }

        UpdateThemeButtonLabel();
    }

    private void UpdateThemeButtonLabel()
    {
        ThemeToggleIconPath.Data = _isLightTheme ? ThemeVectorIcons.Moon : ThemeVectorIcons.Sun;
        ThemeToggleLabel.Visibility = _isDrawerCollapsed ? Visibility.Collapsed : Visibility.Visible;
        ThemeToggleLabel.Text = _isLightTheme ? "Тёмная тема" : "Светлая тема";
    }

    private void SwitchSection(int index)
    {
        DiagnosticsSection.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        DownloadCenterSection.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        ThemesSection.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;

        HighlightActiveButton(TabDiagnosticsButton, index == 0);
        HighlightActiveButton(TabDownloadsButton, index == 1);
        HighlightActiveButton(TabThemesButton, index == 2);

        if (index == 1)
        {
            UpdateDownloadSafetyBanner();
            if (!_ovgorskiyLoaded)
            {
                _ = LoadOvgorskiyBuildsAsync();
            }
        }
    }

    private void HighlightActiveButton(Button btn, bool active)
    {
        if (active)
        {
            btn.SetResourceReference(BackgroundProperty, "ActiveTabBgBrush");
            btn.SetResourceReference(BorderBrushProperty, "ActiveTabBorderBrush");
        }
        else
        {
            btn.SetResourceReference(BackgroundProperty, "SecondaryBtnBgBrush");
            btn.SetResourceReference(BorderBrushProperty, "ControlBorderBrush");
        }
    }

    // ==================== THEME, WEATHER & AMBIENT ORBS ====================

    private void ThemeToggleButton_Click(object sender, RoutedEventArgs e)
    {
        _isLightTheme = !_isLightTheme;
        ApplyTheme(_isLightTheme);
    }

    private void PolarityDarkButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_isLightTheme) return;
        _isLightTheme = false;
        ApplyTheme(_isLightTheme);
    }

    private void PolarityLightButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isLightTheme) return;
        _isLightTheme = true;
        ApplyTheme(_isLightTheme);
    }

    private void WeatherAnimationCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_weatherEngine == null) return;
        var theme = ThemeCatalog.FindById(_currentThemeId);
        bool animate = WeatherAnimationCheckBox.IsChecked != false;
        _weatherEngine.Configure(theme.WeatherEffect, _isLightTheme, animate);
        AmbientOrbCanvas.Visibility = animate ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ThemeFilterButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string filter)
        {
            _currentThemeFilter = filter;
            HighlightActiveThemeFilterButton(filter);
            RefreshThemeCards();
        }
    }

    private void HighlightActiveThemeFilterButton(string activeFilter)
    {
        Button[] buttons =
        [
            ThemeFilterAllButton,
            ThemeFilterSeasonsButton,
            ThemeFilterCustomButton,
            ThemeFilterBaseButton
        ];

        foreach (var btn in buttons)
        {
            bool active = string.Equals(btn.Tag as string, activeFilter, StringComparison.Ordinal);
            if (active)
            {
                btn.SetResourceReference(BackgroundProperty, "ActiveTabBgBrush");
                btn.SetResourceReference(BorderBrushProperty, "ActiveTabBorderBrush");
            }
            else
            {
                btn.SetResourceReference(BackgroundProperty, "SecondaryBtnBgBrush");
                btn.SetResourceReference(BorderBrushProperty, "ControlBorderBrush");
            }
        }
    }

    private void SelectThemeCard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string themeId)
        {
            SelectTheme(themeId);
        }
    }

    private void ThemeCard_MouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string themeId)
        {
            SelectTheme(themeId);
        }
    }

    private void SelectTheme(string themeId)
    {
        if (string.Equals(_currentThemeId, themeId, StringComparison.Ordinal))
            return;

        _currentThemeId = themeId;
        ApplyTheme(_isLightTheme);
    }

    private void ApplyTheme(bool isLight)
    {
        var theme = ThemeCatalog.FindById(_currentThemeId);
        var p = theme.GetPalette(isLight);

        Resources["WindowBgBrush"] = Freeze(ParseHexColor(p.WindowBgTop));
        Resources["PrimaryTextBrush"] = Freeze(ParseHexColor(p.PrimaryText));
        Resources["SecondaryTextBrush"] = Freeze(ParseHexColor(p.SecondaryText));
        Resources["DisabledTextBrush"] = Freeze(ParseHexColor(p.DisabledText));

        Resources["GlassCardBackground"] = CreateGradient(
            ParseHexColor(p.GlassCardTop),
            ParseHexColor(p.GlassCardMid),
            ParseHexColor(p.GlassCardBottom));
        Resources["GlassCardBorder"] = CreateGradient(
            ParseHexColor(p.GlassBorderTop),
            ParseHexColor(p.GlassBorderMid),
            ParseHexColor(p.GlassBorderBottom));
        Resources["GlassInnerBackground"] = CreateVerticalGradient(
            ParseHexColor(p.GlassInnerTop),
            ParseHexColor(p.GlassInnerBottom));
        Resources["GlassInnerBorder"] = Freeze(ParseHexColor(p.GlassInnerBorder));

        Resources["ControlBgBrush"] = Freeze(ParseHexColor(p.ControlBg));
        Resources["ControlHoverBgBrush"] = Freeze(ParseHexColor(p.ControlHoverBg));
        Resources["ControlDisabledBgBrush"] = Freeze(ParseHexColor(p.ControlDisabledBg));
        Resources["ControlBorderBrush"] = Freeze(ParseHexColor(p.ControlBorder));
        Resources["ControlHoverBorderBrush"] = Freeze(ParseHexColor(p.ControlHoverBorder));
        Resources["ControlDisabledBorderBrush"] = Freeze(ParseHexColor(p.ControlDisabledBorder));
        Resources["ControlArrowBrush"] = Freeze(ParseHexColor(p.ControlArrow));

        Resources["PopupBgBrush"] = Freeze(ParseHexColor(p.PopupBg));
        Resources["PopupBorderBrush"] = Freeze(ParseHexColor(p.PopupBorder));
        Resources["ItemHoverBrush"] = Freeze(ParseHexColor(p.ItemHover));
        Resources["ItemSelectedBrush"] = Freeze(ParseHexColor(p.ItemSelected));

        Resources["GridHeaderBgBrush"] = Freeze(ParseHexColor(p.GridHeaderBg));
        Resources["GridAltRowBrush"] = Freeze(ParseHexColor(p.GridAltRow));
        Resources["GridLineBrush"] = Freeze(ParseHexColor(p.GridLine));

        Resources["ToolTipBgBrush"] = Freeze(ParseHexColor(p.ToolTipBg));
        Resources["ToolTipFgBrush"] = Freeze(ParseHexColor(p.ToolTipFg));
        Resources["ToolTipBorderBrush"] = Freeze(ParseHexColor(p.PopupBorder));
        Resources["SpeedBadgeBgBrush"] = Freeze(ParseHexColor(p.SpeedBadgeBg));

        Resources["SecondaryBtnBgBrush"] = Freeze(ParseHexColor(p.SecondaryBtnBg));
        Resources["SecondaryBtnHoverBgBrush"] = Freeze(ParseHexColor(p.SecondaryBtnHoverBg));
        Resources["ActiveTabBgBrush"] = Freeze(ParseHexColor(p.ActiveTabBg));
        Resources["ActiveTabBorderBrush"] = Freeze(ParseHexColor(p.ActiveTabBorder));

        Resources["ProgressFillBrush"] = CreateHorizontalGradient(
            ParseHexColor(p.AccentPrimary),
            ParseHexColor(p.AccentSecondary));

        UpdateThemeButtonLabel();
        HighlightActiveButton(PolarityDarkButton, !isLight);
        HighlightActiveButton(PolarityLightButton, isLight);
        ActiveThemeSummaryText.Text = $"Активна: {theme.Name} ({theme.WeatherLabel}) · {(isLight ? "Светлая версия" : "Тёмная версия")}";

        bool animate = WeatherAnimationCheckBox.IsChecked != false;
        _weatherEngine.Configure(theme.WeatherEffect, isLight, animate);
        AmbientOrbCanvas.Visibility = animate ? Visibility.Visible : Visibility.Collapsed;

        RefreshThemeCards();
        ApplyDwmTheme(isLight);

        var pending = GetPendingBrush();
        for (int i = 0; i < _blockTiles.Count; i++)
        {
            if (_blockTiles[i].Brush == DarkPendingBrush || _blockTiles[i].Brush == LightPendingBrush)
            {
                _blockTiles[i].Brush = pending;
            }
        }
        RedrawSpeedChart();
    }

    private void RefreshThemeCards()
    {
        _visibleThemes.Clear();
        foreach (var theme in ThemeCatalog.GetThemes())
        {
            if (_currentThemeFilter != "All" &&
                !string.Equals(theme.Category, _currentThemeFilter, StringComparison.Ordinal))
            {
                continue;
            }

            bool isSelected = string.Equals(theme.Id, _currentThemeId, StringComparison.Ordinal);
            var previewPalette = theme.GetPalette(_isLightTheme);

            var bgBrush = CreateGradient(
                ParseHexColor(previewPalette.GlassInnerTop),
                ParseHexColor(previewPalette.GlassCardMid),
                ParseHexColor(previewPalette.GlassCardBottom));
            Brush borderBrush = isSelected
                ? CreateHorizontalGradient(ParseHexColor(previewPalette.AccentPrimary), ParseHexColor(previewPalette.AccentSecondary))
                : Freeze(ParseHexColor(previewPalette.GlassInnerBorder));

            _visibleThemes.Add(new ThemeCardViewModel(
                Id: theme.Id,
                Name: theme.Name,
                Category: theme.Category,
                WeatherLabel: theme.WeatherLabel,
                WeatherIcon: ThemeVectorIcons.GetWeatherIcon(theme.WeatherEffect),
                Description: theme.Description,
                IsSelected: isSelected,
                CardBackgroundBrush: bgBrush,
                CardBorderBrush: borderBrush,
                Swatch0Brush: Freeze(ParseHexColor(theme.PreviewHexColors[0])),
                Swatch1Brush: Freeze(ParseHexColor(theme.PreviewHexColors[1])),
                Swatch2Brush: Freeze(ParseHexColor(theme.PreviewHexColors[2]))));
        }
    }

    private void AmbientTimer_Tick(object? sender, EventArgs e)
    {
        bool animate = WeatherAnimationCheckBox?.IsChecked != false;
        if (!animate)
            return;

        double t = _ambientStopwatch.Elapsed.TotalSeconds;
        double w = Math.Max(900, ActualWidth);
        double h = Math.Max(650, ActualHeight);

        Orb1Transform.X = -160 + Math.Sin(t * 0.23) * (w * 0.24) + w * 0.14;
        Orb1Transform.Y = -200 + Math.Cos(t * 0.19) * (h * 0.20) + h * 0.12;

        Orb2Transform.X = w * 0.55 + Math.Cos(t * 0.21) * (w * 0.22);
        Orb2Transform.Y = -140 + Math.Sin(t * 0.17) * (h * 0.24) + h * 0.16;

        Orb3Transform.X = w * 0.22 + Math.Sin(t * 0.16 + 1.4) * (w * 0.26);
        Orb3Transform.Y = h * 0.48 + Math.Cos(t * 0.22 + 0.8) * (h * 0.20);

        Orb4Transform.X = w * 0.62 + Math.Cos(t * 0.18 + 2.2) * (w * 0.20);
        Orb4Transform.Y = h * 0.45 + Math.Sin(t * 0.25 + 1.1) * (h * 0.22);

        var palette = ThemeCatalog.FindById(_currentThemeId).GetPalette(_isLightTheme);
        double drift = palette.OrbHueDrift;
        double sat = palette.OrbSaturation;
        double lit = palette.OrbLightness;

        SetOrbColor(Orb1Stop0, Orb1Stop1, (palette.OrbHue1 + Math.Sin(t * 0.30) * drift + 360.0) % 360.0, sat, lit);
        SetOrbColor(Orb2Stop0, Orb2Stop1, (palette.OrbHue2 + Math.Cos(t * 0.26) * drift + 360.0) % 360.0, sat, lit);
        SetOrbColor(Orb3Stop0, Orb3Stop1, (palette.OrbHue3 + Math.Sin(t * 0.22 + 1.2) * drift + 360.0) % 360.0, sat, lit);
        SetOrbColor(Orb4Stop0, Orb4Stop1, (palette.OrbHue4 + Math.Cos(t * 0.28 + 2.1) * drift + 360.0) % 360.0, sat, lit);

        _weatherEngine.Update(t, w, h);
    }

    private static Color ParseHexColor(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    private static LinearGradientBrush CreateHorizontalGradient(Color c0, Color c1)
    {
        var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        g.GradientStops.Add(new GradientStop(c0, 0));
        g.GradientStops.Add(new GradientStop(c1, 1));
        g.Freeze();
        return g;
    }

    private static void SetOrbColor(GradientStop centerStop, GradientStop edgeStop, double hue, double sat, double lit)
    {
        var c = HslToColor(hue, sat, lit);
        centerStop.Color = c;
        edgeStop.Color = Color.FromArgb(0, c.R, c.G, c.B);
    }

    private static Color HslToColor(double h, double s, double l)
    {
        double c = (1.0 - Math.Abs(2.0 * l - 1.0)) * s;
        double x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
        double m = l - c / 2.0;
        double r = 0, g = 0, b = 0;

        if (h < 60) { r = c; g = x; }
        else if (h < 120) { r = x; g = c; }
        else if (h < 180) { g = c; b = x; }
        else if (h < 240) { g = x; b = c; }
        else if (h < 300) { r = x; b = c; }
        else { r = c; b = x; }

        return Color.FromRgb(
            (byte)Math.Clamp((r + m) * 255, 0, 255),
            (byte)Math.Clamp((g + m) * 255, 0, 255),
            (byte)Math.Clamp((b + m) * 255, 0, 255));
    }

    private static LinearGradientBrush CreateGradient(Color c0, Color c1, Color c2)
    {
        var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        g.GradientStops.Add(new GradientStop(c0, 0));
        g.GradientStops.Add(new GradientStop(c1, 0.48));
        g.GradientStops.Add(new GradientStop(c2, 1));
        g.Freeze();
        return g;
    }

    private static LinearGradientBrush CreateVerticalGradient(Color c0, Color c1)
    {
        var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        g.GradientStops.Add(new GradientStop(c0, 0));
        g.GradientStops.Add(new GradientStop(c1, 1));
        g.Freeze();
        return g;
    }

    private SolidColorBrush GetPendingBrush() => _isLightTheme ? LightPendingBrush : DarkPendingBrush;

    private static SolidColorBrush Freeze(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }

    // ==================== MANUAL DRIVE SELECTION & TEMPERATURE ====================

    private PhysicalDriveInfo? SelectedDrive => DriveComboBox.SelectedItem as PhysicalDriveInfo;

    private void RefreshDrives(bool preserveSelection)
    {
        int? previousDiskNumber = preserveSelection ? SelectedDrive?.DiskNumber : null;
        var drives = _enumerator.GetUsbFlashDrives();

        DriveComboBox.ItemsSource = drives;

        // Strict manual disk selection policy: never auto-select on initial load.
        if (previousDiskNumber.HasValue)
        {
            DriveComboBox.SelectedItem = drives.FirstOrDefault(d => d.DiskNumber == previousDiskNumber.Value);
        }
        else
        {
            DriveComboBox.SelectedItem = null;
        }

        if (drives.Count == 0)
        {
            DriveNoticeText.Text = "USB-накопители не найдены. Подключите флешку и нажмите «Обновить список».";
        }
        else if (SelectedDrive is null)
        {
            DriveNoticeText.Text = $"Найдено USB-дисков: {drives.Count}. Выберите диск вручную (системные скрыты).";
        }

        UpdateSelectedDriveTemperature();
        UpdateDownloadSafetyBanner();
        UpdateControlStates();
    }

    private void RefreshDrivesButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshDrives(preserveSelection: true);
    }

    private void DriveComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SelectedDrive is { } drive)
        {
            DriveNoticeText.Text = $"Диск {drive.DiskNumber}, сектор {drive.SectorSize} Б, буквы: {drive.LettersDisplay}";
            if (_lastScannedDiskNumber != drive.DiskNumber)
            {
                _lastReport = null;
                _lastScanMode = null;
                AdviceBanner.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            _lastReport = null;
            _lastScanMode = null;
            AdviceBanner.Visibility = Visibility.Collapsed;
        }

        UpdateSelectedDriveTemperature();
        UpdateDownloadSafetyBanner();
        UpdateControlStates();
    }

    private void TempTimer_Tick(object? sender, EventArgs e)
    {
        // Only poll the manually selected drive when not actively writing raw disk sectors
        if (!_isBusy && SelectedDrive is not null)
        {
            UpdateSelectedDriveTemperature();
        }
    }

    private void UpdateSelectedDriveTemperature()
    {
        if (SelectedDrive is not { } drive)
        {
            TemperatureBadgeText.Text = "—";
            TemperatureBadgeText.SetResourceReference(ForegroundProperty, "SecondaryTextBrush");
            TemperatureIconPath.SetResourceReference(Shape.StrokeProperty, "SecondaryTextBrush");
            return;
        }

        try
        {
            var reading = WindowsDriveTemperatureReader.Read(drive);
            TemperatureBadgeText.Text = reading.DisplayText;
            if (reading.IsSupported && reading.Celsius is int c)
            {
                var statusBrush = reading.CriticalCelsius.HasValue && c >= reading.CriticalCelsius.Value
                    ? BadBrush
                    : reading.WarningCelsius.HasValue && c >= reading.WarningCelsius.Value
                        ? FakeWrapBrush
                        : HealthyBrush;
                TemperatureBadgeText.Foreground = statusBrush;
                TemperatureIconPath.Stroke = statusBrush;
            }
            else
            {
                TemperatureBadgeText.SetResourceReference(ForegroundProperty, "SecondaryTextBrush");
                TemperatureIconPath.SetResourceReference(Shape.StrokeProperty, "SecondaryTextBrush");
            }
        }
        catch
        {
            TemperatureBadgeText.Text = "Н/Д";
            TemperatureBadgeText.SetResourceReference(ForegroundProperty, "SecondaryTextBrush");
            TemperatureIconPath.SetResourceReference(Shape.StrokeProperty, "SecondaryTextBrush");
        }
    }

    // ==================== SECTION 1: DIAGNOSTICS & PARTITIONS ====================

    private async void StartScanButton_Click(object sender, RoutedEventArgs e)
    {
        var drive = SelectedDrive;
        if (drive is null) return;

        var mode = GetSelectedScanMode();
        int chunkSizeBytes = GetSelectedChunkSizeMB() * 1024 * 1024;

        if (mode == ScanMode.FullReadWriteVerify)
        {
            var confirm = MessageBox.Show(
                $"ВНИМАНИЕ!\n\nВыбран накопитель:\n{drive.DisplayName}\n\n" +
                "Полная проверка перезапишет ВСЕ сектора на этой флешке для определения реального объёма и битых областей.\n" +
                "Все текущие файлы на флешке будут БЕЗВОЗВРАТНО УДАЛЕНЫ.\n\nПродолжить?",
                "Подтверждение полной проверки",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (confirm != MessageBoxResult.Yes) return;
        }

        _isBusy = true;
        _scanCts = new CancellationTokenSource();
        _lastReport = null;
        _lastScannedDiskNumber = drive.DiskNumber;
        _currentPlan = null;
        _liveChunks.Clear();
        _blockTiles.Clear();
        RangesDataGrid.ItemsSource = null;
        PlannedPartitionsGrid.ItemsSource = null;
        PartitionWarningText.Text = string.Empty;
        AdviceBanner.Visibility = Visibility.Collapsed;
        DiagnosticLogBox.Clear();
        CapacityValueText.Text = $"— / {drive.SizeGB:F2} ГБ";
        WriteSpeedText.Text = "— МБ/с";
        ReadSpeedText.Text = "— МБ/с";
        CurrentSpeedBadge.Text = "0.0 МБ/с";
        UpdateControlStates();

        int expectedTiles = (int)Math.Max(1, drive.SizeBytes / chunkSizeBytes);
        int tileStep = Math.Max(1, (expectedTiles + 1199) / 1200);
        int tileCount = (expectedTiles + tileStep - 1) / tileStep;
        for (int t = 0; t < tileCount; t++)
        {
            _blockTiles.Add(new BlockTileItem(GetPendingBrush(), $"Блок #{t * tileStep} — ожидание"));
        }

        _scanStopwatch.Restart();
        _blockStopwatch.Restart();
        _liveTimer.Start();

        ScanProgressBar.Value = 0;
        StatusTextBlock.Text = "Открытие накопителя...";
        LiveStatsTextBlock.Text = "Время: 00:00";
        VerdictText.Text = "Идёт проверка...";
        VerdictText.SetResourceReference(ForegroundProperty, "SecondaryTextBrush");
        AppendLog($"Выбран диск: {drive.DisplayName} (блок {chunkSizeBytes / (1024 * 1024)} МБ)");

        var progress = new Progress<ScanProgress>(p =>
        {
            double pct = p.TotalSteps > 0 ? (p.CompletedSteps * 100.0 / p.TotalSteps) : 0;
            ScanProgressBar.Value = pct;
            StatusTextBlock.Text = $"{p.StatusMessage} ({pct:F1}%)";
            if (p.CurrentSpeedMBps > 0)
            {
                CurrentSpeedBadge.Text = $"{p.CurrentSpeedMBps:F1} МБ/с";
            }

            if (!string.IsNullOrWhiteSpace(p.LogEntry))
            {
                AppendLog(p.LogEntry);
            }

            if (p.LatestChunk is null)
            {
                _blockStopwatch.Restart();
            }
            else
            {
                _blockStopwatch.Restart();
                UpsertLiveChunk(p.LatestChunk, tileStep);
                UpdateLiveMetrics();
                RedrawSpeedChart();
            }
        });

        try
        {
            bool writeAccess = mode == ScanMode.FullReadWriteVerify;
            var report = await Task.Run(async () =>
            {
                await using var rawDevice = Win32BlockDevice.Open(drive, writeAccess);
                return await _scanner.ScanAsync(rawDevice, new ScanOptions(mode, chunkSizeBytes), progress, _scanCts.Token);
            });

            _lastReport = report;
            _lastScanMode = mode;
            ApplyFinalReport(report, tileStep);
        }
        catch (Exception ex)
        {
            StatusTextBlock.Text = $"Ошибка: {ex.Message}";
            VerdictText.Text = "Ошибка доступа";
            VerdictText.Foreground = BadBrush;
            AppendLog($"КРИТИЧЕСКАЯ ОШИБКА: {ex.Message}");
            MessageBox.Show(ex.Message, "Ошибка диагностики", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _liveTimer.Stop();
            _scanStopwatch.Stop();
            _blockStopwatch.Stop();
            UpdateLiveStatsLabel();
            _scanCts?.Dispose();
            _scanCts = null;
            _isBusy = false;
            UpdateSelectedDriveTemperature();
            UpdateDownloadSafetyBanner();
            UpdateControlStates();
        }
    }

    private void StopScanButton_Click(object sender, RoutedEventArgs e)
    {
        if (_scanCts is { IsCancellationRequested: false })
        {
            _scanCts.Cancel();
            StatusTextBlock.Text = "Остановка проверки...";
            AppendLog("Запрошена остановка проверки пользователем...");
            UpdateControlStates();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _ambientTimer.Stop();
        _liveTimer.Stop();
        _tempTimer.Stop();
        _scanCts?.Cancel();
        _downloadCts?.Cancel();
        base.OnClosed(e);
    }

    private void UpsertLiveChunk(ChunkResult chunk, int tileStep)
    {
        while (_liveChunks.Count <= chunk.Index)
        {
            _liveChunks.Add(null);
        }
        _liveChunks[chunk.Index] = chunk;

        int tileIdx = chunk.Index / tileStep;
        if (tileIdx >= 0 && tileIdx < _blockTiles.Count)
        {
            int startIdx = tileIdx * tileStep;
            int endIdx = Math.Min(_liveChunks.Count, startIdx + tileStep);
            var aggregateHealth = AggregateTileHealth(startIdx, endIdx);

            ChunkResult? first = null;
            ChunkResult? last = null;
            for (int i = startIdx; i < endIdx; i++)
            {
                if (_liveChunks[i] is { } item)
                {
                    first ??= item;
                    last = item;
                }
            }

            if (first is null || last is null) return;

            var tile = _blockTiles[tileIdx];
            tile.Brush = GetChunkBrush(aggregateHealth);
            double startGb = first.OffsetBytes / (1024.0 * 1024.0 * 1024.0);
            double endGb = (last.OffsetBytes + last.LengthBytes) / (1024.0 * 1024.0 * 1024.0);
            tile.Tooltip = $"{startGb:F2} – {endGb:F2} ГБ | {FormatHealth(aggregateHealth)}" +
                           (chunk.WriteSpeedMBps is double ws ? $" | Запись: {ws:F1} МБ/с" : "") +
                           (chunk.ReadSpeedMBps is double rs ? $" | Чтение: {rs:F1} МБ/с" : "") +
                           (!string.IsNullOrWhiteSpace(chunk.Details) ? $" | {chunk.Details}" : "");
        }
    }

    private ChunkHealth AggregateTileHealth(int startIdx, int endIdx)
    {
        var result = ChunkHealth.Pending;
        for (int i = startIdx; i < endIdx; i++)
        {
            if (_liveChunks[i] is not { } item) continue;
            var h = item.Health;
            if (GetHealthSeverity(h) > GetHealthSeverity(result))
            {
                result = h;
            }
        }
        return result;
    }

    private void LiveTimer_Tick(object? sender, EventArgs e) => UpdateLiveStatsLabel();

    private void UpdateLiveStatsLabel()
    {
        int written = 0, healthy = 0, bad = 0;
        foreach (var c in _liveChunks)
        {
            if (c is null) continue;
            switch (c.Health)
            {
                case ChunkHealth.Written: written++; break;
                case ChunkHealth.Healthy: healthy++; break;
                case ChunkHealth.BadWrite:
                case ChunkHealth.BadRead:
                case ChunkHealth.BadVerify:
                case ChunkHealth.FakeWrap:
                    bad++;
                    break;
            }
        }

        string totalElapsed = _scanStopwatch.Elapsed.ToString(@"mm\:ss");
        string blockElapsed = _isBusy ? $" | Текущий блок: {_blockStopwatch.Elapsed.TotalSeconds:F1} с" : "";
        LiveStatsTextBlock.Text = $"Записано: {written} | Живых: {healthy} | Битых: {bad} | Время: {totalElapsed}{blockElapsed}";
    }

    private void UpdateLiveMetrics()
    {
        double wSum = 0, wPeak = 0, rSum = 0, rPeak = 0;
        int wc = 0, rc = 0;
        long verifiedBytes = 0;
        foreach (var c in _liveChunks)
        {
            if (c is null) continue;
            if (c.WriteSpeedMBps is double ws) { wSum += ws; wc++; if (ws > wPeak) wPeak = ws; }
            if (c.ReadSpeedMBps is double rs) { rSum += rs; rc++; if (rs > rPeak) rPeak = rs; }
            if (c.Health == ChunkHealth.Healthy) verifiedBytes += c.LengthBytes;
        }

        if (wc > 0) WriteSpeedText.Text = $"{wSum / wc:F1} / {wPeak:F1} МБ/с";
        if (rc > 0) ReadSpeedText.Text = $"{rSum / rc:F1} / {rPeak:F1} МБ/с";
        if (SelectedDrive is { } d && verifiedBytes > 0)
        {
            CapacityValueText.Text = $"{verifiedBytes / (1024.0 * 1024.0 * 1024.0):F2} ГБ / {d.SizeGB:F2} ГБ";
        }
        UpdateLiveStatsLabel();
    }

    private void AppendLog(string message)
    {
        string line = $"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}";
        DiagnosticLogBox.AppendText(line);
        if (DiagnosticLogBox.LineCount > 600)
        {
            DiagnosticLogBox.Text = DiagnosticLogBox.Text[^Math.Min(DiagnosticLogBox.Text.Length, 24000)..];
        }
        DiagnosticLogBox.ScrollToEnd();
    }

    private static int GetHealthSeverity(ChunkHealth h) => h switch
    {
        ChunkHealth.Pending => 0,
        ChunkHealth.Written => 1,
        ChunkHealth.Healthy => 2,
        ChunkHealth.FakeWrap => 3,
        _ => 4
    };

    private void ApplyFinalReport(ScanReport report, int tileStep)
    {
        _liveChunks.Clear();
        _liveChunks.AddRange(report.Chunks);

        for (int t = 0; t < _blockTiles.Count; t++)
        {
            int startIdx = t * tileStep;
            int endIdx = Math.Min(report.Chunks.Count, startIdx + tileStep);
            if (startIdx >= endIdx) break;

            var worstHealth = ChunkHealth.Pending;
            double? avgWrite = null;
            double? avgRead = null;
            int wc = 0, rc = 0;
            double wSum = 0, rSum = 0;

            for (int i = startIdx; i < endIdx; i++)
            {
                var c = report.Chunks[i];
                if (GetHealthSeverity(c.Health) > GetHealthSeverity(worstHealth))
                {
                    worstHealth = c.Health;
                }
                if (c.WriteSpeedMBps is double ws) { wSum += ws; wc++; }
                if (c.ReadSpeedMBps is double rs) { rSum += rs; rc++; }
            }

            if (wc > 0) avgWrite = wSum / wc;
            if (rc > 0) avgRead = rSum / rc;

            double startGb = report.Chunks[startIdx].OffsetBytes / (1024.0 * 1024.0 * 1024.0);
            double endGb = (report.Chunks[endIdx - 1].OffsetBytes + report.Chunks[endIdx - 1].LengthBytes) / (1024.0 * 1024.0 * 1024.0);

            _blockTiles[t].Brush = GetChunkBrush(worstHealth);
            _blockTiles[t].Tooltip = $"{startGb:F2} – {endGb:F2} ГБ | {FormatHealth(worstHealth)}" +
                                     (avgWrite is double w ? $" | Запись: {w:F1} МБ/с" : "") +
                                     (avgRead is double r ? $" | Чтение: {r:F1} МБ/с" : "");
        }

        double realGb = report.RealUsableBytes / (1024.0 * 1024.0 * 1024.0);
        double reportedGb = report.ReportedCapacityBytes / (1024.0 * 1024.0 * 1024.0);
        CapacityValueText.Text = $"{realGb:F2} ГБ / {reportedGb:F2} ГБ";
        WriteSpeedText.Text = report.AverageWriteMBps > 0
            ? $"{report.AverageWriteMBps:F1} / {report.PeakWriteMBps:F1} МБ/с"
            : "Только чтение";
        ReadSpeedText.Text = report.AverageReadMBps > 0
            ? $"{report.AverageReadMBps:F1} / {report.PeakReadMBps:F1} МБ/с"
            : "—";

        var advice = DriveHealthAdvisor.Analyze(report);
        ShowAdviceBanner(advice);

        if (report.WasCancelled)
        {
            StatusTextBlock.Text = "Проверка остановлена пользователем.";
            VerdictText.Text = "Прервано пользователем";
            VerdictText.Foreground = FakeWrapBrush;
            AppendLog($"Проверка остановлена. Проверено живых: {realGb:F2} ГБ.");
        }
        else if (report.IsFakeWrapDetected)
        {
            VerdictText.Text = $"Поддельный объём! Реально: {realGb:F2} ГБ";
            VerdictText.Foreground = FakeWrapBrush;
        }
        else if (report.BadRanges.Count > 0)
        {
            VerdictText.Text = advice.RecommendStopUsing
                ? $"Опасно: бито {100 - advice.HealthyPercent:F0}%"
                : $"Битые участки ({report.BadRanges.Count})";
            VerdictText.Foreground = BadBrush;
        }
        else
        {
            VerdictText.Text = "Накопитель полностью исправен";
            VerdictText.Foreground = HealthyBrush;
        }

        var allRanges = report.HealthyRanges
            .Concat(report.BadRanges)
            .OrderBy(r => r.StartBytes)
            .Select(r => new RangeRowViewModel(
                $"{r.StartGB:F2}",
                $"{r.EndGB:F2}",
                $"{r.LengthGB:F2} ГБ",
                FormatHealth(r.Health),
                r.Health == ChunkHealth.Healthy
                    ? "Можно использовать под раздел"
                    : "Повреждённая или фальшивая область"))
            .ToList();

        RangesDataGrid.ItemsSource = allRanges;
        RedrawSpeedChart();
        RebuildPartitionPlanPreview();
    }

    private void ShowAdviceBanner(DriveHealthAdvice advice)
    {
        AdviceBanner.Visibility = Visibility.Visible;
        AdviceTitleText.Text = advice.Title;
        AdviceBodyText.Text = advice.Recommendation;

        AdviceTitleText.Foreground = advice.Severity switch
        {
            DriveHealthSeverity.Healthy => HealthyBrush,
            DriveHealthSeverity.SevereDamageReplace => BadBrush,
            DriveHealthSeverity.FakeCapacity => advice.RecommendStopUsing ? BadBrush : FakeWrapBrush,
            _ => FakeWrapBrush
        };
    }

    private void PartitionOptionChanged(object sender, RoutedEventArgs e) => RebuildPartitionPlanPreview();

    private void RebuildPartitionPlanPreview()
    {
        if (PlannedPartitionsGrid is null || PartitionWarningText is null) return;

        if (_lastReport is null || SelectedDrive is null)
        {
            PlannedPartitionsGrid.ItemsSource = null;
            _currentPlan = null;
            UpdateControlStates();
            return;
        }

        var mode = AllHealthyRadio.IsChecked == true
            ? PartitionSelectionMode.AllHealthyRegions
            : PartitionSelectionMode.SingleLargestHealthy;

        var tableStyle = GetSelectedTableStyle();
        var fs = GetSelectedFileSystem();

        _currentPlan = PartitionPlanner.BuildPlan(
            SelectedDrive.SizeBytes,
            SelectedDrive.SectorSize,
            _lastReport.HealthyRanges,
            new PartitionPlanOptions(mode, tableStyle, fs));

        PlannedPartitionsGrid.ItemsSource = _currentPlan.Partitions.Select(p => new PlannedPartitionRow(
            p.Index,
            p.Label,
            $"{p.OffsetGB:F2}",
            $"{p.EndGB:F2}",
            $"{p.SizeGB:F2}",
            p.FileSystem.ToString().ToUpperInvariant())).ToList();

        var warnings = _currentPlan.Warnings.ToList();
        if (_lastScanMode == ScanMode.ReadOnlySpeedTest)
        {
            warnings.Insert(0, "Внимание: выполнен только тест чтения — запись не проверялась.");
        }

        PartitionWarningText.Text = warnings.Count > 0
            ? string.Join(" ", warnings)
            : $"Итого полезного объёма в томах: {_currentPlan.TotalPlannedBytes / (1024.0 * 1024.0 * 1024.0):F2} ГБ.";

        UpdateControlStates();
    }

    private async void ApplyPartitionsButton_Click(object sender, RoutedEventArgs e)
    {
        var drive = SelectedDrive;
        var plan = _currentPlan;
        if (drive is null || plan is null || plan.Partitions.Count == 0) return;

        string summary = string.Join("\n", plan.Partitions.Select(p =>
            $"  • {p.Label}: {p.OffsetGB:F2} – {p.EndGB:F2} ГБ ({p.SizeGB:F2} ГБ, {p.FileSystem})"));

        var confirm = MessageBox.Show(
            $"Переразметить и отформатировать:\n{drive.DisplayName}\n\n" +
            $"Таблица разделов: {plan.TableStyle}\n" +
            $"Будут созданы разделы:\n{summary}\n\n" +
            "Все существующие данные на флешке будут уничтожены. Продолжить?",
            "Подтверждение разметки диска",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes) return;

        _isBusy = true;
        UpdateControlStates();
        ScanProgressBar.IsIndeterminate = true;

        var statusProgress = new Progress<string>(msg => StatusTextBlock.Text = msg);

        try
        {
            await WindowsDiskPartitioner.ApplyPlanAsync(drive, plan, statusProgress);
            RefreshDrives(preserveSelection: true);
            MessageBox.Show(
                "Живые разделы успешно созданы и отформатированы!",
                "Разметка завершена",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            StatusTextBlock.Text = $"Ошибка разметки: {ex.Message}";
            MessageBox.Show(ex.Message, "Ошибка разметки", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            ScanProgressBar.IsIndeterminate = false;
            _isBusy = false;
            UpdateControlStates();
        }
    }

    // ==================== SECTION 2: DOWNLOAD CENTER & PRE-ISO SAFETY CHECK ====================

    private void UpdateDownloadSafetyBanner()
    {
        if (DownloadSafetyTitleText is null || DownloadSafetyBodyText is null) return;

        var eval = IsoSafetyGate.Evaluate(SelectedDrive, _lastReport, _lastScanMode);
        DownloadSafetyTitleText.Text = eval.Title;
        DownloadSafetyBodyText.Text = eval.Message.Replace("\n\n", " ");

        switch (eval.Action)
        {
            case IsoGateAction.SafeToProceed:
                DownloadSafetyTitleText.Foreground = HealthyBrush;
                GoToDiagnosticsButton.Visibility = Visibility.Collapsed;
                break;
            case IsoGateAction.SuggestScanFirst:
                DownloadSafetyTitleText.Foreground = FakeWrapBrush;
                GoToDiagnosticsButton.Visibility = Visibility.Visible;
                break;
            case IsoGateAction.WarnBadDrive:
                DownloadSafetyTitleText.Foreground = BadBrush;
                GoToDiagnosticsButton.Visibility = Visibility.Visible;
                break;
        }
    }

    private bool ConfirmBeforeIsoOrMctDownload(DownloadCatalogItem item)
    {
        var eval = IsoSafetyGate.Evaluate(SelectedDrive, _lastReport, _lastScanMode);

        if (eval.Action == IsoGateAction.SuggestScanFirst)
        {
            var choice = MessageBox.Show(
                $"{eval.Message}\n\n" +
                $"Вы собираетесь открыть/скачать: «{item.Title}».\n\n" +
                "Перейти во вкладку «Проверка и разделы», чтобы сначала полностью проверить флешку?\n" +
                "(Да — проверить флешку, Нет — всё равно скачать)",
                eval.Title,
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Warning);

            if (choice == MessageBoxResult.Yes)
            {
                SwitchSection(0);
                return false;
            }
            return choice == MessageBoxResult.No;
        }

        if (eval.Action == IsoGateAction.WarnBadDrive)
        {
            var choice = MessageBox.Show(
                $"{eval.Message}\n\n" +
                "Всё равно продолжить скачивание?",
                eval.Title,
                MessageBoxButton.YesNo,
                MessageBoxImage.Error);

            return choice == MessageBoxResult.Yes;
        }

        return true;
    }

    private void InitializeDownloadCatalog()
    {
        _allDownloads.Clear();
        foreach (var item in DownloadCatalogService.GetCatalog())
        {
            _allDownloads.Add(new DownloadItemViewModel(item));
        }
        ApplyDownloadFilter("All");
    }

    private void DownloadFilter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string filter)
        {
            ApplyDownloadFilter(filter);
        }
    }

    private void ApplyDownloadFilter(string filter)
    {
        _currentDownloadFilter = filter;
        HighlightActiveButton(FilterAllBtn, filter == "All");
        HighlightActiveButton(FilterWindowsBtn, filter == "WindowsIso");
        HighlightActiveButton(FilterOvgorskiyBtn, filter == "OvgorskiyBuilds");
        HighlightActiveButton(FilterUbuntuBtn, filter == "UbuntuIso");
        HighlightActiveButton(FilterToolsBtn, filter == "FlashUtility");

        _visibleDownloads.Clear();
        foreach (var vm in _allDownloads)
        {
            if (filter == "All" || vm.Item.Category.ToString() == filter)
            {
                _visibleDownloads.Add(vm);
            }
        }
    }

    private async void RefreshOvgorskiyButton_Click(object sender, RoutedEventArgs e)
    {
        await LoadOvgorskiyBuildsAsync();
    }

    private async Task LoadOvgorskiyBuildsAsync()
    {
        try
        {
            RefreshOvgorskiyButton.IsEnabled = false;
            DownloadStatusText.Text = "Загрузка списка актуальных сборок с ovgorskiy.ru...";
            var builds = await DownloadCatalogService.FetchOvgorskiyBuildsAsync();

            if (builds.Count > 0)
            {
                _allDownloads.RemoveAll(d => d.Item.IsForumMirrorLookup);
                int insertAt = _allDownloads.FindIndex(d => d.Item.Id == "ovg-home");
                if (insertAt < 0) insertAt = _allDownloads.Count;

                int idx = 0;
                foreach (var b in builds)
                {
                    var item = new DownloadCatalogItem(
                        $"ovg-build-{idx++}",
                        b.Title,
                        "Сборка OVGorskiy — нажмите, чтобы получить ссылки на Яндекс.Диск / Облако Mail.ru с форума",
                        DownloadCategory.OvgorskiyBuilds,
                        IsDirectDownload: false,
                        b.ForumTopicUrl,
                        "ovgorskiy.iso",
                        IsIsoImage: false,
                        IsForumMirrorLookup: true);
                    _allDownloads.Insert(insertAt++, new DownloadItemViewModel(item));
                }

                _ovgorskiyLoaded = true;
                ApplyDownloadFilter(_currentDownloadFilter);
                DownloadStatusText.Text = $"Загружено сборок с ovgorskiy.ru: {builds.Count}. Выберите нужную для открытия зеркал Яндекс.Диск / Mail.ru.";
            }
            else
            {
                DownloadStatusText.Text = "Не удалось распознать список сборок на ovgorskiy.ru — используйте прямую ссылку на сайт или форум.";
            }
        }
        catch (Exception ex)
        {
            DownloadStatusText.Text = $"Не удалось загрузить ovgorskiy.ru ({ex.Message}) — доступна прямая ссылка на сайт и форум.";
        }
        finally
        {
            RefreshOvgorskiyButton.IsEnabled = true;
        }
    }

    private async void DownloadCatalogItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: DownloadItemViewModel vm }) return;

        if (!ConfirmBeforeIsoOrMctDownload(vm.Item))
        {
            return;
        }

        if (vm.Item.IsForumMirrorLookup)
        {
            await OpenOvgorskiyMirrorsAsync(vm.Item);
            return;
        }

        if (!vm.Item.IsDirectDownload)
        {
            try
            {
                Process.Start(new ProcessStartInfo(vm.Item.FallbackUrl) { UseShellExecute = true });
                DownloadStatusText.Text = $"Открыта ссылка «{vm.Item.Title}». После загрузки ISO запишите его на проверенную флешку через Rufus или Ventoy.";
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Не удалось открыть браузер: {ex.Message}", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            return;
        }

        if (_isDownloading)
        {
            MessageBox.Show("Дождитесь завершения или отмените текущую загрузку.", "Загрузка уже идёт", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _isDownloading = true;
        _downloadCts = new CancellationTokenSource();
        DownloadProgressBar.Value = 0;
        DownloadStatusText.Text = $"Поиск актуальной ссылки для «{vm.Item.Title}»...";
        UpdateControlStates();

        try
        {
            var (url, fileName) = await DownloadCatalogService.ResolveLatestDirectUrlAsync(vm.Item, _downloadCts.Token);
            string destPath = System.IO.Path.Combine(_downloadsRoot, fileName);

            DownloadStatusText.Text = $"Загрузка {fileName}...";
            var progress = new Progress<(long Received, long? Total)>(p =>
            {
                double mb = p.Received / (1024.0 * 1024.0);
                if (p.Total is long total && total > 0)
                {
                    double pct = Math.Clamp(p.Received * 100.0 / total, 0, 100);
                    DownloadProgressBar.Value = pct;
                    DownloadStatusText.Text = $"Загрузка {fileName}: {mb:F1} / {total / (1024.0 * 1024.0):F1} МБ ({pct:F1}%)";
                }
                else
                {
                    DownloadProgressBar.IsIndeterminate = true;
                    DownloadStatusText.Text = $"Загрузка {fileName}: {mb:F1} МБ...";
                }
            });

            await DownloadCatalogService.DownloadFileAsync(url, destPath, progress, _downloadCts.Token);

            vm.LocalFilePath = destPath;
            DownloadProgressBar.IsIndeterminate = false;
            DownloadProgressBar.Value = 100;
            DownloadStatusText.Text = $"Скачано: {destPath}";
            ApplyDownloadFilter(_currentDownloadFilter);
        }
        catch (OperationCanceledException)
        {
            DownloadProgressBar.IsIndeterminate = false;
            DownloadStatusText.Text = "Загрузка отменена.";
        }
        catch (Exception ex)
        {
            DownloadProgressBar.IsIndeterminate = false;
            DownloadStatusText.Text = $"Ошибка загрузки: {ex.Message}";
            MessageBox.Show(ex.Message, "Ошибка загрузки", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _downloadCts?.Dispose();
            _downloadCts = null;
            _isDownloading = false;
            UpdateControlStates();
        }
    }

    private async Task OpenOvgorskiyMirrorsAsync(DownloadCatalogItem item)
    {
        try
        {
            DownloadStatusText.Text = $"Поиск ссылок на Яндекс.Диск / Mail.ru для «{item.Title}»...";
            var mirrors = await DownloadCatalogService.FetchOvgorskiyMirrorsAsync(item.FallbackUrl);
            ShowMirrorPickerDialog(item.Title, item.FallbackUrl, mirrors);
            DownloadStatusText.Text = mirrors.Count > 0
                ? $"Найдено облачных зеркал: {mirrors.Count}. Скачайте ISO в браузере и выберите его во вкладке «Установка ISO»."
                : "Открыта тема форума ovgorskiy.ru со ссылками.";
        }
        catch (Exception ex)
        {
            DownloadStatusText.Text = $"Ошибка чтения темы форума ({ex.Message}) — открываю тему в браузере.";
            Process.Start(new ProcessStartInfo(item.FallbackUrl) { UseShellExecute = true });
        }
    }

    private void ShowMirrorPickerDialog(string buildTitle, string forumUrl, IReadOnlyList<CloudMirrorLink> mirrors)
    {
        var dlg = new Window
        {
            Title = "Зеркала скачивания (OVGorskiy)",
            Owner = this,
            Width = 520,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Background = (Brush)FindResource("WindowBgBrush"),
            Foreground = (Brush)FindResource("PrimaryTextBrush")
        };

        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock
        {
            Text = buildTitle,
            FontWeight = FontWeights.Bold,
            FontSize = 14,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        });
        panel.Children.Add(new TextBlock
        {
            Text = mirrors.Count > 0
                ? "Найдены ссылки с форума ovgorskiy.ru. Нажмите, чтобы открыть скачивание в браузере, затем выберите скачанный .ISO во вкладке «Установка ISO»:"
                : "Прямые ссылки на облако не найдены в шапке темы — откройте тему форума в браузере:",
            Foreground = (Brush)FindResource("SecondaryTextBrush"),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Margin = new Thickness(0, 0, 0, 12)
        });

        foreach (var m in mirrors)
        {
            var btn = new Button
            {
                Content = $"☁ Открыть {m.Provider}  ({m.Url})",
                Style = (Style)FindResource("PrimaryButton"),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 0, 8)
            };
            btn.Click += (_, _) =>
            {
                Process.Start(new ProcessStartInfo(m.Url) { UseShellExecute = true });
                dlg.Close();
            };
            panel.Children.Add(btn);
        }

        var forumBtn = new Button
        {
            Content = "💬 Открыть тему на форуме ovgorskiy.ru ↗",
            Style = (Style)FindResource("SecondaryButton"),
            Margin = new Thickness(0, 4, 0, 0)
        };
        forumBtn.Click += (_, _) =>
        {
            Process.Start(new ProcessStartInfo(forumUrl) { UseShellExecute = true });
            dlg.Close();
        };
        panel.Children.Add(forumBtn);

        dlg.Content = panel;
        dlg.ShowDialog();
    }

    private void CancelDownloadButton_Click(object sender, RoutedEventArgs e)
    {
        if (_downloadCts is { IsCancellationRequested: false })
        {
            _downloadCts.Cancel();
            DownloadStatusText.Text = "Отмена загрузки...";
            UpdateControlStates();
        }
    }

    private void OpenDownloadsFolderButton_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_downloadsRoot);
        Process.Start(new ProcessStartInfo(_downloadsRoot) { UseShellExecute = true });
    }

    // ==================== CHART & CONTROL STATES ====================

    private void SpeedChartCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => RedrawSpeedChart();

    private void RedrawSpeedChart()
    {
        SpeedChartCanvas.Children.Clear();
        double w = SpeedChartCanvas.ActualWidth;
        double h = SpeedChartCanvas.ActualHeight;
        if (w < 40 || h < 40 || _liveChunks.Count == 0) return;

        double maxSpeed = 10;
        foreach (var c in _liveChunks)
        {
            if (c is null) continue;
            if (c.WriteSpeedMBps is double ws && ws > maxSpeed) maxSpeed = ws;
            if (c.ReadSpeedMBps is double rs && rs > maxSpeed) maxSpeed = rs;
        }
        maxSpeed = Math.Ceiling(maxSpeed / 10.0) * 10.0;

        const double padLeft = 44;
        const double padRight = 10;
        const double padTop = 10;
        const double padBottom = 20;
        double plotW = Math.Max(1, w - padLeft - padRight);
        double plotH = Math.Max(1, h - padTop - padBottom);

        for (int g = 0; g <= 4; g++)
        {
            double y = padTop + plotH * g / 4.0;
            double val = maxSpeed * (4 - g) / 4.0;

            SpeedChartCanvas.Children.Add(new Line
            {
                X1 = padLeft,
                X2 = padLeft + plotW,
                Y1 = y,
                Y2 = y,
                Stroke = new SolidColorBrush(_isLightTheme
                    ? Color.FromArgb(70, 148, 163, 184)
                    : Color.FromArgb(40, 255, 255, 255)),
                StrokeThickness = 1
            });

            var label = new TextBlock
            {
                Text = $"{val:F0}",
                Foreground = new SolidColorBrush(_isLightTheme
                    ? Color.FromRgb(71, 85, 105)
                    : Color.FromRgb(148, 163, 184)),
                FontSize = 10
            };
            Canvas.SetLeft(label, 4);
            Canvas.SetTop(label, y - 7);
            SpeedChartCanvas.Children.Add(label);
        }

        var writeLine = new Polyline { Stroke = new SolidColorBrush(Color.FromRgb(56, 189, 248)), StrokeThickness = 2.2 };
        var readLine = new Polyline { Stroke = new SolidColorBrush(Color.FromRgb(16, 185, 129)), StrokeThickness = 2.2 };

        int step = Math.Max(1, _liveChunks.Count / 400);
        for (int i = 0; i < _liveChunks.Count; i += step)
        {
            if (_liveChunks[i] is not { } c) continue;
            double x = padLeft + (_liveChunks.Count <= 1 ? 0 : (i / (double)(Math.Max(_liveChunks.Count - 1, 1))) * plotW);

            if (c.WriteSpeedMBps is double ws)
            {
                double y = padTop + plotH * (1.0 - Math.Clamp(ws / maxSpeed, 0, 1));
                writeLine.Points.Add(new Point(x, y));
            }

            if (c.ReadSpeedMBps is double rs)
            {
                double y = padTop + plotH * (1.0 - Math.Clamp(rs / maxSpeed, 0, 1));
                readLine.Points.Add(new Point(x, y));
            }
        }

        if (writeLine.Points.Count > 1) SpeedChartCanvas.Children.Add(writeLine);
        if (readLine.Points.Count > 1) SpeedChartCanvas.Children.Add(readLine);
    }

    private void UpdateControlStates()
    {
        bool hasDrive = SelectedDrive is not null;

        DriveComboBox.IsEnabled = !_isBusy;
        RefreshDrivesButton.IsEnabled = !_isBusy;
        ScanModeComboBox.IsEnabled = !_isBusy;
        ChunkSizeComboBox.IsEnabled = !_isBusy;
        StartScanButton.IsEnabled = !_isBusy && hasDrive;
        StopScanButton.IsEnabled = _isBusy && _scanCts is { IsCancellationRequested: false };

        ApplyPartitionsButton.IsEnabled = !_isBusy && hasDrive && _currentPlan is { Partitions.Count: > 0 };

        if (CancelDownloadButton is not null)
        {
            CancelDownloadButton.IsEnabled = _isDownloading && _downloadCts is { IsCancellationRequested: false };
        }
    }

    private ScanMode GetSelectedScanMode()
        => (ScanModeComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() == "ReadOnly"
            ? ScanMode.ReadOnlySpeedTest
            : ScanMode.FullReadWriteVerify;

    private int GetSelectedChunkSizeMB()
        => int.TryParse((ChunkSizeComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int mb) ? mb : 16;

    private PartitionTableStyle GetSelectedTableStyle()
        => (TableStyleComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() == "MBR"
            ? PartitionTableStyle.Mbr
            : PartitionTableStyle.Gpt;

    private FileSystemKind GetSelectedFileSystem() =>
        (FileSystemComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() switch
        {
            "NTFS" => FileSystemKind.Ntfs,
            "FAT32" => FileSystemKind.Fat32,
            _ => FileSystemKind.ExFat
        };

    private SolidColorBrush GetChunkBrush(ChunkHealth health) => health switch
    {
        ChunkHealth.Written => WrittenBrush,
        ChunkHealth.Healthy => HealthyBrush,
        ChunkHealth.FakeWrap => FakeWrapBrush,
        ChunkHealth.Pending => GetPendingBrush(),
        _ => BadBrush
    };

    private static string FormatHealth(ChunkHealth health) => health switch
    {
        ChunkHealth.Written => "Записано (ждёт проверки)",
        ChunkHealth.Healthy => "Живой",
        ChunkHealth.BadWrite => "Битый (ошибка записи)",
        ChunkHealth.BadRead => "Битый (ошибка чтения)",
        ChunkHealth.BadVerify => "Битый (ошибка данных)",
        ChunkHealth.FakeWrap => "Поддельный (перезапись по кругу)",
        _ => "Ожидание"
    };

    private sealed class BlockTileItem(Brush brush, string tooltip) : INotifyPropertyChanged
    {
        private Brush _brush = brush;
        private string _tooltip = tooltip;

        public Brush Brush
        {
            get => _brush;
            set { _brush = value; OnPropertyChanged(); }
        }

        public string Tooltip
        {
            get => _tooltip;
            set { _tooltip = value; OnPropertyChanged(); }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    private sealed class DownloadItemViewModel(DownloadCatalogItem item) : INotifyPropertyChanged
    {
        private string? _localFilePath;

        public DownloadCatalogItem Item { get; } = item;
        public string Title => Item.Title;
        public string Subtitle => Item.Subtitle;

        public string ActionButtonText => Item.IsDirectDownload
            ? (string.IsNullOrWhiteSpace(LocalFilePath) ? "Скачать" : "Скачать снова")
            : Item.IsForumMirrorLookup
                ? "Яндекс / Mail.ru ↗"
                : Item.FallbackUrl.Contains("t.me/", StringComparison.OrdinalIgnoreCase)
                    ? "Открыть Telegram ↗"
                    : Item.Category == DownloadCategory.OvgorskiyBuilds
                        ? "Открыть сайт ↗"
                        : "Открыть сайт Microsoft ↗";

        public string? LocalFilePath
        {
            get => _localFilePath;
            set
            {
                _localFilePath = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LocalFilePath)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ActionButtonText)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private sealed record RangeRowViewModel(
        string StartGBText,
        string EndGBText,
        string LengthGBText,
        string StatusText,
        string Details);

    private sealed record PlannedPartitionRow(
        int Index,
        string Label,
        string OffsetGBText,
        string EndGBText,
        string SizeGBText,
        string FileSystemText);

    private sealed record ThemeCardViewModel(
        string Id,
        string Name,
        string Category,
        string WeatherLabel,
        Geometry WeatherIcon,
        string Description,
        bool IsSelected,
        Brush CardBackgroundBrush,
        Brush CardBorderBrush,
        Brush Swatch0Brush,
        Brush Swatch1Brush,
        Brush Swatch2Brush)
    {
        public Thickness CardBorderThickness => IsSelected ? new Thickness(2) : new Thickness(1);
        public Visibility ActiveBadgeVisibility => IsSelected ? Visibility.Visible : Visibility.Collapsed;
        public string ActionText => IsSelected ? "Текущая тема" : "Применить тему";
        public bool CanApply => !IsSelected;
    }
}
