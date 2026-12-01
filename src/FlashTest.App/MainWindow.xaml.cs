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
using FlashTest.Core.Windows;
using Microsoft.Win32;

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

    private CancellationTokenSource? _scanCts;
    private CancellationTokenSource? _isoCts;
    private CancellationTokenSource? _downloadCts;
    private ScanReport? _lastReport;
    private int? _lastScannedDiskNumber;
    private ScanMode? _lastScanMode;
    private PartitionPlan? _currentPlan;
    private bool _isBusy;
    private bool _isIsoBusy;
    private bool _isDownloading;
    private bool _isLightTheme;
    private bool _isDrawerCollapsed;
    private bool _ovgorskiyLoaded;

    public MainWindow()
    {
        InitializeComponent();
        BlockMapItems.ItemsSource = _blockTiles;
        DownloadCatalogItems.ItemsSource = _visibleDownloads;

        _liveTimer.Tick += LiveTimer_Tick;
        _ambientTimer.Tick += AmbientTimer_Tick;
        _tempTimer.Tick += TempTimer_Tick;
        _ambientTimer.Start();
        _tempTimer.Start();

        InitializeDownloadCatalog();
        RefreshDrives(preserveSelection: false);
        UpdateIsoSafetyBanner();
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
    private void TabIsoInstallButton_Click(object sender, RoutedEventArgs e) => SwitchSection(1);
    private void TabDownloadsButton_Click(object sender, RoutedEventArgs e) => SwitchSection(2);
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
        NavIsoLabel.Visibility = textVis;
        NavDownloadsLabel.Visibility = textVis;
        TemperatureHelpBadge.Visibility = textVis;

        var navAlign = _isDrawerCollapsed ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        TabDiagnosticsButton.HorizontalContentAlignment = navAlign;
        TabIsoInstallButton.HorizontalContentAlignment = navAlign;
        TabDownloadsButton.HorizontalContentAlignment = navAlign;

        if (_isDrawerCollapsed)
        {
            Grid.SetColumn(ToggleDrawerButton, 0);
            Grid.SetColumnSpan(ToggleDrawerButton, 3);
            ToggleDrawerButton.Width = double.NaN;
            ToggleDrawerButton.Height = 40;
            ToggleDrawerButton.HorizontalAlignment = HorizontalAlignment.Stretch;
            ToggleDrawerButton.HorizontalContentAlignment = HorizontalAlignment.Center;
            ToggleDrawerButton.Content = "☰";
            TemperatureBadgeText.HorizontalAlignment = HorizontalAlignment.Center;
        }
        else
        {
            Grid.SetColumn(ToggleDrawerButton, 2);
            Grid.SetColumnSpan(ToggleDrawerButton, 1);
            ToggleDrawerButton.Width = 34;
            ToggleDrawerButton.Height = 34;
            ToggleDrawerButton.HorizontalAlignment = HorizontalAlignment.Right;
            ToggleDrawerButton.HorizontalContentAlignment = HorizontalAlignment.Center;
            ToggleDrawerButton.Content = "◀";
            TemperatureBadgeText.HorizontalAlignment = HorizontalAlignment.Left;
        }

        UpdateThemeButtonLabel();
    }

    private void UpdateThemeButtonLabel()
    {
        ThemeToggleButton.Content = _isDrawerCollapsed
            ? (_isLightTheme ? "🌙" : "☀")
            : (_isLightTheme ? "🌙 Тёмная тема" : "☀ Светлая тема");
    }

    private void SwitchSection(int index)
    {
        DiagnosticsSection.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        IsoInstallerSection.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        DownloadCenterSection.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;

        HighlightActiveButton(TabDiagnosticsButton, index == 0);
        HighlightActiveButton(TabIsoInstallButton, index == 1);
        HighlightActiveButton(TabDownloadsButton, index == 2);

        if (index == 1)
        {
            UpdateIsoSafetyBanner();
        }
        else if (index == 2 && !_ovgorskiyLoaded)
        {
            _ = LoadOvgorskiyBuildsAsync();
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

    // ==================== THEME & AMBIENT ORBS ====================

    private void ThemeToggleButton_Click(object sender, RoutedEventArgs e)
    {
        _isLightTheme = !_isLightTheme;
        ApplyTheme(_isLightTheme);
    }

    private void ApplyTheme(bool isLight)
    {
        if (isLight)
        {
            Resources["WindowBgBrush"] = Freeze(Color.FromRgb(232, 240, 250));
            Resources["PrimaryTextBrush"] = Freeze(Color.FromRgb(15, 23, 42));
            Resources["SecondaryTextBrush"] = Freeze(Color.FromRgb(71, 85, 105));
            Resources["DisabledTextBrush"] = Freeze(Color.FromRgb(148, 163, 184));

            Resources["GlassCardBackground"] = CreateGradient(
                Color.FromArgb(202, 255, 255, 255),
                Color.FromArgb(164, 241, 245, 249),
                Color.FromArgb(188, 248, 250, 252));
            Resources["GlassCardBorder"] = CreateGradient(
                Color.FromArgb(235, 255, 255, 255),
                Color.FromArgb(120, 148, 163, 184),
                Color.FromArgb(180, 125, 211, 252));
            Resources["GlassInnerBackground"] = CreateVerticalGradient(
                Color.FromArgb(150, 255, 255, 255),
                Color.FromArgb(125, 241, 245, 249));
            Resources["GlassInnerBorder"] = Freeze(Color.FromArgb(95, 148, 163, 184));

            Resources["ControlBgBrush"] = Freeze(Color.FromArgb(175, 255, 255, 255));
            Resources["ControlHoverBgBrush"] = Freeze(Color.FromArgb(225, 255, 255, 255));
            Resources["ControlDisabledBgBrush"] = Freeze(Color.FromArgb(115, 226, 232, 240));
            Resources["ControlBorderBrush"] = Freeze(Color.FromArgb(140, 148, 163, 184));
            Resources["ControlHoverBorderBrush"] = Freeze(Color.FromArgb(200, 14, 165, 233));
            Resources["ControlDisabledBorderBrush"] = Freeze(Color.FromArgb(75, 148, 163, 184));
            Resources["ControlArrowBrush"] = Freeze(Color.FromRgb(71, 85, 105));

            Resources["PopupBgBrush"] = Freeze(Color.FromArgb(245, 255, 255, 255));
            Resources["PopupBorderBrush"] = Freeze(Color.FromArgb(160, 56, 189, 248));
            Resources["ItemHoverBrush"] = Freeze(Color.FromArgb(65, 56, 189, 248));
            Resources["ItemSelectedBrush"] = Freeze(Color.FromArgb(95, 14, 165, 233));

            Resources["GridHeaderBgBrush"] = Freeze(Color.FromArgb(150, 226, 232, 240));
            Resources["GridAltRowBrush"] = Freeze(Color.FromArgb(55, 226, 232, 240));
            Resources["GridLineBrush"] = Freeze(Color.FromArgb(65, 148, 163, 184));

            Resources["ToolTipBgBrush"] = Freeze(Color.FromArgb(245, 255, 255, 255));
            Resources["ToolTipFgBrush"] = Freeze(Color.FromRgb(15, 23, 42));
            Resources["ToolTipBorderBrush"] = Freeze(Color.FromArgb(160, 56, 189, 248));
            Resources["SpeedBadgeBgBrush"] = Freeze(Color.FromArgb(175, 255, 255, 255));

            Resources["SecondaryBtnBgBrush"] = Freeze(Color.FromArgb(175, 255, 255, 255));
            Resources["SecondaryBtnHoverBgBrush"] = Freeze(Color.FromArgb(230, 240, 249, 255));
            Resources["ActiveTabBgBrush"] = Freeze(Color.FromArgb(130, 56, 189, 248));
            Resources["ActiveTabBorderBrush"] = Freeze(Color.FromArgb(220, 2, 132, 199));

            UpdateThemeButtonLabel();
        }
        else
        {
            Resources["WindowBgBrush"] = Freeze(Color.FromRgb(6, 10, 20));
            Resources["PrimaryTextBrush"] = Freeze(Color.FromRgb(241, 245, 249));
            Resources["SecondaryTextBrush"] = Freeze(Color.FromRgb(148, 163, 184));
            Resources["DisabledTextBrush"] = Freeze(Color.FromRgb(100, 116, 139));

            Resources["GlassCardBackground"] = CreateGradient(
                Color.FromArgb(136, 20, 30, 51),
                Color.FromArgb(102, 14, 22, 40),
                Color.FromArgb(124, 24, 38, 64));
            Resources["GlassCardBorder"] = CreateGradient(
                Color.FromArgb(98, 255, 255, 255),
                Color.FromArgb(30, 255, 255, 255),
                Color.FromArgb(56, 125, 211, 252));
            Resources["GlassInnerBackground"] = CreateVerticalGradient(
                Color.FromArgb(88, 10, 17, 32),
                Color.FromArgb(68, 7, 12, 24));
            Resources["GlassInnerBorder"] = Freeze(Color.FromArgb(36, 255, 255, 255));

            Resources["ControlBgBrush"] = Freeze(Color.FromArgb(88, 26, 37, 58));
            Resources["ControlHoverBgBrush"] = Freeze(Color.FromArgb(114, 35, 50, 77));
            Resources["ControlDisabledBgBrush"] = Freeze(Color.FromArgb(48, 30, 41, 59));
            Resources["ControlBorderBrush"] = Freeze(Color.FromArgb(66, 255, 255, 255));
            Resources["ControlHoverBorderBrush"] = Freeze(Color.FromArgb(112, 125, 211, 252));
            Resources["ControlDisabledBorderBrush"] = Freeze(Color.FromArgb(30, 255, 255, 255));
            Resources["ControlArrowBrush"] = Freeze(Color.FromRgb(148, 163, 184));

            Resources["PopupBgBrush"] = Freeze(Color.FromArgb(242, 15, 23, 42));
            Resources["PopupBorderBrush"] = Freeze(Color.FromArgb(85, 125, 211, 252));
            Resources["ItemHoverBrush"] = Freeze(Color.FromArgb(69, 56, 189, 248));
            Resources["ItemSelectedBrush"] = Freeze(Color.FromArgb(102, 2, 132, 199));

            Resources["GridHeaderBgBrush"] = Freeze(Color.FromArgb(68, 22, 32, 51));
            Resources["GridAltRowBrush"] = Freeze(Color.FromArgb(22, 255, 255, 255));
            Resources["GridLineBrush"] = Freeze(Color.FromArgb(24, 255, 255, 255));

            Resources["ToolTipBgBrush"] = Freeze(Color.FromArgb(236, 15, 23, 42));
            Resources["ToolTipFgBrush"] = Freeze(Color.FromRgb(226, 232, 240));
            Resources["ToolTipBorderBrush"] = Freeze(Color.FromArgb(85, 125, 211, 252));
            Resources["SpeedBadgeBgBrush"] = Freeze(Color.FromArgb(72, 10, 17, 32));

            Resources["SecondaryBtnBgBrush"] = Freeze(Color.FromArgb(96, 34, 48, 71));
            Resources["SecondaryBtnHoverBgBrush"] = Freeze(Color.FromArgb(132, 49, 68, 99));
            Resources["ActiveTabBgBrush"] = Freeze(Color.FromArgb(117, 2, 132, 199));
            Resources["ActiveTabBorderBrush"] = Freeze(Color.FromArgb(153, 125, 211, 252));

            UpdateThemeButtonLabel();
        }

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

    private void AmbientTimer_Tick(object? sender, EventArgs e)
    {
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

        double sat = _isLightTheme ? 0.86 : 0.84;
        double lit = _isLightTheme ? 0.62 : 0.56;

        SetOrbColor(Orb1Stop0, Orb1Stop1, (215 + t * 14) % 360.0, sat, lit);
        SetOrbColor(Orb2Stop0, Orb2Stop1, (185 + t * 18) % 360.0, sat, lit);
        SetOrbColor(Orb3Stop0, Orb3Stop1, (155 + t * 12) % 360.0, sat, lit);
        SetOrbColor(Orb4Stop0, Orb4Stop1, (265 + t * 16) % 360.0, sat, lit);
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
        UpdateIsoSafetyBanner();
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
        UpdateIsoSafetyBanner();
        UpdateControlStates();
    }

    private void TempTimer_Tick(object? sender, EventArgs e)
    {
        // Only poll the manually selected drive when not actively writing raw disk sectors
        if (!_isBusy && !_isIsoBusy && SelectedDrive is not null)
        {
            UpdateSelectedDriveTemperature();
        }
    }

    private void UpdateSelectedDriveTemperature()
    {
        if (SelectedDrive is not { } drive)
        {
            TemperatureBadgeText.Text = "🌡 —";
            TemperatureBadgeText.SetResourceReference(ForegroundProperty, "SecondaryTextBrush");
            return;
        }

        try
        {
            var reading = WindowsDriveTemperatureReader.Read(drive);
            TemperatureBadgeText.Text = $"🌡 {reading.DisplayText}";
            if (reading.IsSupported && reading.Celsius is int c)
            {
                if (reading.CriticalCelsius.HasValue && c >= reading.CriticalCelsius.Value)
                    TemperatureBadgeText.Foreground = BadBrush;
                else if (reading.WarningCelsius.HasValue && c >= reading.WarningCelsius.Value)
                    TemperatureBadgeText.Foreground = FakeWrapBrush;
                else
                    TemperatureBadgeText.Foreground = HealthyBrush;
            }
            else
            {
                TemperatureBadgeText.SetResourceReference(ForegroundProperty, "SecondaryTextBrush");
            }
        }
        catch
        {
            TemperatureBadgeText.Text = "🌡 Н/Д";
            TemperatureBadgeText.SetResourceReference(ForegroundProperty, "SecondaryTextBrush");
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
            UpdateIsoSafetyBanner();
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
        _isoCts?.Cancel();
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

    // ==================== SECTION 2: ISO INSTALLER ====================

    private void BrowseIsoButton_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Выберите ISO-образ (Windows 10/11/Server или Ubuntu)",
            Filter = "ISO-образы (*.iso)|*.iso|Все файлы (*.*)|*.*",
            InitialDirectory = Directory.Exists(_downloadsRoot) ? _downloadsRoot : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };

        if (dlg.ShowDialog(this) == true)
        {
            IsoPathTextBox.Text = dlg.FileName;
        }
    }

    private void IsoPathTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateIsoSafetyBanner();
        UpdateControlStates();
    }

    private void UpdateIsoSafetyBanner()
    {
        if (IsoSafetyTitleText is null || IsoSafetyBodyText is null) return;

        if (SelectedDrive is not { } drive)
        {
            IsoSafetyTitleText.Text = "Выберите USB-накопитель в списке выше";
            IsoSafetyTitleText.SetResourceReference(ForegroundProperty, "PrimaryTextBrush");
            IsoSafetyBodyText.Text = "После выбора флешки мы проверим, проходила ли она диагностику на битые участки.";
            GoToDiagnosticsButton.Visibility = Visibility.Visible;
            return;
        }

        long isoSize = File.Exists(IsoPathTextBox.Text) ? new FileInfo(IsoPathTextBox.Text).Length : 0;
        var eval = IsoSafetyGate.Evaluate(drive, _lastReport, _lastScanMode, isoSize);

        IsoSafetyTitleText.Text = eval.Title;
        IsoSafetyBodyText.Text = eval.Message.Replace("\n\n", " ");

        switch (eval.Action)
        {
            case IsoGateAction.SafeToProceed:
                IsoSafetyTitleText.Foreground = HealthyBrush;
                GoToDiagnosticsButton.Visibility = Visibility.Collapsed;
                break;
            case IsoGateAction.SuggestScanFirst:
                IsoSafetyTitleText.Foreground = FakeWrapBrush;
                GoToDiagnosticsButton.Visibility = Visibility.Visible;
                break;
            case IsoGateAction.WarnBadDrive:
                IsoSafetyTitleText.Foreground = BadBrush;
                GoToDiagnosticsButton.Visibility = Visibility.Visible;
                break;
        }
    }

    private async void WriteIsoButton_Click(object sender, RoutedEventArgs e)
    {
        var drive = SelectedDrive;
        string isoPath = IsoPathTextBox.Text.Trim();
        if (drive is null || !File.Exists(isoPath)) return;

        long isoSize = new FileInfo(isoPath).Length;
        var eval = IsoSafetyGate.Evaluate(drive, _lastReport, _lastScanMode, isoSize);

        if (eval.Action == IsoGateAction.SuggestScanFirst)
        {
            var checkChoice = MessageBox.Show(
                $"{eval.Message}\n\nПерейти во вкладку «Проверка и разделы», чтобы сначала проверить флешку?\n" +
                "(Да — проверить флешку, Нет — всё равно продолжить запись ISO)",
                eval.Title,
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Warning);

            if (checkChoice == MessageBoxResult.Yes)
            {
                SwitchSection(0);
                return;
            }
            if (checkChoice != MessageBoxResult.No)
            {
                return;
            }
        }
        else if (eval.Action == IsoGateAction.WarnBadDrive)
        {
            var riskChoice = MessageBox.Show(
                $"{eval.Message}\n\nВы уверены, что хотите всё равно записать ISO на эту флешку?",
                eval.Title,
                MessageBoxButton.YesNo,
                MessageBoxImage.Error);

            if (riskChoice != MessageBoxResult.Yes)
            {
                return;
            }
        }

        var finalConfirm = MessageBox.Show(
            $"ВНИМАНИЕ!\n\nНакопитель: {drive.DisplayName}\nОбраз: {System.IO.Path.GetFileName(isoPath)} ({isoSize / (1024.0 * 1024.0 * 1024.0):F2} ГБ)\n\n" +
            "Все текущие файлы на выбранной флешке будут БЕЗВОЗВРАТНО УДАЛЕНЫ!\nНачать запись загрузочного образа?",
            "Подтверждение записи ISO",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (finalConfirm != MessageBoxResult.Yes) return;

        var mode = (IsoWriteModeComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() switch
        {
            "Windows" => IsoWriteMode.WindowsUefiFat32,
            "Raw" => IsoWriteMode.RawHybridImage,
            _ => IsoWriteMode.Auto
        };

        _isIsoBusy = true;
        _isoCts = new CancellationTokenSource();
        IsoLogBox.Clear();
        IsoProgressBar.Value = 0;
        IsoSpeedBadge.Text = "0.0 МБ/с";
        AppendIsoLog($"Старт записи {System.IO.Path.GetFileName(isoPath)} на Диск {drive.DiskNumber} ({drive.Model})");
        UpdateControlStates();

        string? lastLoggedMsg = null;
        var progress = new Progress<IsoWriteProgress>(p =>
        {
            IsoProgressBar.Value = p.Percent;
            IsoStatusTextBlock.Text = $"{p.StatusMessage} ({p.Percent:F1}%)";
            if (p.SpeedMBps > 0)
            {
                IsoSpeedBadge.Text = $"{p.SpeedMBps:F1} МБ/с";
            }

            if (!p.StatusMessage.StartsWith("Копирование:", StringComparison.Ordinal) &&
                !p.StatusMessage.StartsWith("Запись образа:", StringComparison.Ordinal) &&
                p.StatusMessage != lastLoggedMsg)
            {
                lastLoggedMsg = p.StatusMessage;
                AppendIsoLog(p.StatusMessage);
            }
        });

        try
        {
            await Task.Run(() => UsbIsoWriter.FlashIsoAsync(
                drive,
                isoPath,
                mode,
                _lastReport?.HealthyRanges,
                progress,
                _isoCts.Token));

            AppendIsoLog("УСПЕХ: Загрузочная флешка полностью готова!");
            RefreshDrives(preserveSelection: true);
            MessageBox.Show("Загрузочная флешка успешно создана!", "Готово", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException)
        {
            IsoStatusTextBlock.Text = "Запись ISO отменена пользователем.";
            AppendIsoLog("Запись отменена пользователем.");
        }
        catch (Exception ex)
        {
            IsoStatusTextBlock.Text = $"Ошибка: {ex.Message}";
            AppendIsoLog($"ОШИБКА: {ex.Message}");
            MessageBox.Show(ex.Message, "Ошибка записи ISO", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isoCts?.Dispose();
            _isoCts = null;
            _isIsoBusy = false;
            UpdateControlStates();
        }
    }

    private void CancelIsoWriteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isoCts is { IsCancellationRequested: false })
        {
            _isoCts.Cancel();
            IsoStatusTextBlock.Text = "Отмена записи ISO...";
            AppendIsoLog("Запрошена отмена записи...");
            UpdateControlStates();
        }
    }

    private void AppendIsoLog(string message)
    {
        IsoLogBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
        IsoLogBox.ScrollToEnd();
    }

    // ==================== SECTION 3: DOWNLOAD CENTER ====================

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
                DownloadStatusText.Text = $"Открыта страница «{vm.Item.Title}». После скачивания .ISO выберите файл во вкладке «Установка ISO».";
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

    private void UseDownloadedIso_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: DownloadItemViewModel vm } && !string.IsNullOrWhiteSpace(vm.LocalFilePath))
        {
            IsoPathTextBox.Text = vm.LocalFilePath;
            SwitchSection(1);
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
        bool anyDiskBusy = _isBusy || _isIsoBusy;
        bool hasDrive = SelectedDrive is not null;

        DriveComboBox.IsEnabled = !anyDiskBusy;
        RefreshDrivesButton.IsEnabled = !anyDiskBusy;
        ScanModeComboBox.IsEnabled = !anyDiskBusy;
        ChunkSizeComboBox.IsEnabled = !anyDiskBusy;
        StartScanButton.IsEnabled = !anyDiskBusy && hasDrive;
        StopScanButton.IsEnabled = _isBusy && _scanCts is { IsCancellationRequested: false };

        ApplyPartitionsButton.IsEnabled = !anyDiskBusy && hasDrive && _currentPlan is { Partitions.Count: > 0 };

        bool hasIsoFile = !string.IsNullOrWhiteSpace(IsoPathTextBox?.Text) && File.Exists(IsoPathTextBox.Text.Trim());
        if (WriteIsoButton is not null)
        {
            WriteIsoButton.IsEnabled = !anyDiskBusy && hasDrive && hasIsoFile;
            CancelIsoWriteButton.IsEnabled = _isIsoBusy && _isoCts is { IsCancellationRequested: false };
            BrowseIsoButton.IsEnabled = !_isIsoBusy;
            IsoWriteModeComboBox.IsEnabled = !_isIsoBusy;
        }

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
                : Item.Category == DownloadCategory.OvgorskiyBuilds
                    ? "Открыть сайт ↗"
                    : "Открыть сайт Microsoft ↗";

        public Visibility FlashButtonVisibility =>
            Item.IsIsoImage && !string.IsNullOrWhiteSpace(LocalFilePath) && File.Exists(LocalFilePath)
                ? Visibility.Visible
                : Visibility.Collapsed;

        public string? LocalFilePath
        {
            get => _localFilePath;
            set
            {
                _localFilePath = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LocalFilePath)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ActionButtonText)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FlashButtonVisibility)));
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
}
