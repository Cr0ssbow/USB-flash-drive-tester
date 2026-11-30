using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using FlashTest.Core.Diagnostics;
using FlashTest.Core.Models;
using FlashTest.Core.Partitioning;
using FlashTest.Core.Windows;

namespace FlashTest.App;

public partial class MainWindow : Window
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private static readonly SolidColorBrush PendingBrush = Freeze(Color.FromArgb(140, 30, 41, 59));
    private static readonly SolidColorBrush WrittenBrush = Freeze(Color.FromRgb(56, 189, 248));
    private static readonly SolidColorBrush HealthyBrush = Freeze(Color.FromRgb(52, 211, 153));
    private static readonly SolidColorBrush BadBrush = Freeze(Color.FromRgb(248, 113, 113));
    private static readonly SolidColorBrush FakeWrapBrush = Freeze(Color.FromRgb(251, 191, 36));

    private readonly WindowsDriveEnumerator _enumerator = new();
    private readonly FlashScanner _scanner = new();
    private readonly ObservableCollection<BlockTileItem> _blockTiles = [];
    private readonly List<ChunkResult?> _liveChunks = [];
    private readonly DispatcherTimer _liveTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly Stopwatch _scanStopwatch = new();
    private readonly Stopwatch _blockStopwatch = new();

    private CancellationTokenSource? _scanCts;
    private ScanReport? _lastReport;
    private ScanMode? _lastScanMode;
    private PartitionPlan? _currentPlan;
    private bool _isBusy;

    public MainWindow()
    {
        InitializeComponent();
        BlockMapItems.ItemsSource = _blockTiles;
        _liveTimer.Tick += LiveTimer_Tick;
        RefreshDrives(preserveSelection: false);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                int dark = 1;
                DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
                int corner = DwmwcpRound;
                DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref corner, sizeof(int));
            }
        }
        catch
        {
            // Ignore on older Windows builds that do not support these DWM attributes
        }
    }

    private static SolidColorBrush Freeze(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }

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
            DriveNoticeText.Text = $"Найдено USB-дисков: {drives.Count}. Выберите диск вручную (системные диски скрыты).";
        }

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
            DriveNoticeText.Text = $"Выбран вручную: Диск {drive.DiskNumber}, сектор {drive.SectorSize} Б, буквы: {drive.LettersDisplay}";
        }
        UpdateControlStates();
    }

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
        _currentPlan = null;
        _liveChunks.Clear();
        _blockTiles.Clear();
        RangesDataGrid.ItemsSource = null;
        PlannedPartitionsGrid.ItemsSource = null;
        PartitionWarningText.Text = string.Empty;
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
            _blockTiles.Add(new BlockTileItem(PendingBrush, $"Блок #{t * tileStep} — ожидание"));
        }

        _scanStopwatch.Restart();
        _blockStopwatch.Restart();
        _liveTimer.Start();

        ScanProgressBar.Value = 0;
        StatusTextBlock.Text = "Открытие накопителя...";
        LiveStatsTextBlock.Text = "Время: 00:00";
        VerdictText.Text = "Идёт проверка...";
        VerdictText.Foreground = Brushes.LightGray;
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
        _scanCts?.Cancel();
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
            VerdictText.Text = $"Битые участки ({report.BadRanges.Count})";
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

    private void PartitionOptionChanged(object sender, RoutedEventArgs e)
    {
        RebuildPartitionPlanPreview();
    }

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
                Stroke = new SolidColorBrush(Color.FromRgb(33, 38, 45)),
                StrokeThickness = 1
            });

            var label = new TextBlock
            {
                Text = $"{val:F0}",
                Foreground = new SolidColorBrush(Color.FromRgb(139, 148, 158)),
                FontSize = 10
            };
            Canvas.SetLeft(label, 4);
            Canvas.SetTop(label, y - 7);
            SpeedChartCanvas.Children.Add(label);
        }

        int totalCount = Math.Max(_blockTiles.Count, _liveChunks.Count);
        var writeLine = new Polyline { Stroke = new SolidColorBrush(Color.FromRgb(56, 189, 248)), StrokeThickness = 2.2 };
        var readLine = new Polyline { Stroke = new SolidColorBrush(Color.FromRgb(52, 211, 153)), StrokeThickness = 2.2 };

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
        _ = totalCount;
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

        bool canApply = !_isBusy &&
                        hasDrive &&
                        _currentPlan is { Partitions.Count: > 0 };
        ApplyPartitionsButton.IsEnabled = canApply;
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

    private static SolidColorBrush GetChunkBrush(ChunkHealth health) => health switch
    {
        ChunkHealth.Written => WrittenBrush,
        ChunkHealth.Healthy => HealthyBrush,
        ChunkHealth.FakeWrap => FakeWrapBrush,
        ChunkHealth.Pending => PendingBrush,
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

    private sealed class BlockTileItem : INotifyPropertyChanged
    {
        private Brush _brush;
        private string _tooltip;

        public BlockTileItem(Brush brush, string tooltip)
        {
            _brush = brush;
            _tooltip = tooltip;
        }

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
