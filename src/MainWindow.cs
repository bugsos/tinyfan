using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
[assembly: AssemblyVersion("3.0.0.0")]
[assembly: AssemblyProduct("TinyFan")]

namespace TinyFan
{
    public sealed class MainWindow : UiBase
    {
        // Root & top navigation
        readonly Grid _root = G("*", "a * a");
        readonly Grid _top = G("* a *");
        readonly Grid _footerGrid = G("*");
        readonly Button[] _tabBtns = new Button[2];
        Button _btnReadHw, _btnAllOff, _btnService;
        TextBlock _boardBadge;

        // === Tab 0: Fan Control ===
        readonly Grid _fanPage = G("*", "a *");
        readonly Grid _metrics = G("* 12 * 12 * 12 *", "a");
        readonly Grid _fanBody = G("186 14 * 14 308", "*");
        readonly TextBlock[] _metricNames = new TextBlock[4];
        readonly TextBlock[] _metricVals = new TextBlock[4];
        readonly Polyline[] _sparklines = new Polyline[4];
        readonly List<double>[] _history = Enumerable.Range(0, 4).Select(_ => new List<double>()).ToArray();
        readonly Border[] _fanCards = new Border[7];
        readonly TextBlock[] _fanNameTexts = new TextBlock[7];
        readonly TextBlock[] _fanRpmTexts = new TextBlock[7];
        readonly TextBlock[] _fanEqTags = new TextBlock[7];
        readonly TextBlock _chartTitle = T("CPU Fan", 18, Ink, true);
        readonly TextBlock _chartLive = T("", 13, Sub);
        readonly TextBlock _chartTarget = T("", 13, Orange, true);
        readonly TextBlock _eqLegend = T("", 12, Mint, true);
        readonly CurveCanvas _curve = new CurveCanvas { Focusable = true, MinHeight = 230 };
        readonly Slider[] _smoothSliders = new Slider[2];
        readonly TextBlock[] _smoothBadges = new TextBlock[2];
        readonly bool[] _smoothDragging = new bool[2];
        readonly bool[] _smoothDragDirty = new bool[2];
        readonly Button[] _modeBtns = new Button[2];
        readonly Button[] _presetBtns = new Button[4];
        readonly Button[] _pointBtns = new Button[4];
        Button _eqSwitchBtn;
        TextBlock _eqSubLabel, _panelHint;
        StackPanel _smartPanel, _fixedPanel;
        Stepper _ptTempStep, _ptRpmStep, _fixedRpmStep;
        Slider _fixedRpmSlider;
        bool _fixedSliderDragging, _fixedSliderDirty;

        // === Tab 1: RGB Lighting Control ===
        readonly Grid _rgbPage = G("*", "a *");
        readonly Grid _rgbCards = G("* 12 * 12 * 12 *", "a");
        readonly Grid _rgbBody = G("194 14 * 14 308", "*");
        readonly TextBlock[] _rgbStatMain = new TextBlock[4];
        readonly TextBlock[] _rgbStatSub = new TextBlock[4];
        readonly Border[] _zoneCards = new Border[7];
        readonly TextBlock[] _zoneNameTexts = new TextBlock[7];
        readonly TextBlock[] _zoneBadgeTexts = new TextBlock[7];
        readonly Ellipse[] _zoneDots = new Ellipse[7];
        readonly TextBlock _rgbZoneTitle = T("全部同步灯效", 18, Ink, true);
        readonly TextBlock _rgbZoneBadge = T("", 12.5, Sub);
        readonly RgbPreviewStrip _rgbPreview = new RgbPreviewStrip { Height = 52 };
        readonly HsvColorPad _colorPad = new HsvColorPad { MinHeight = 148, Cursor = Cursors.Hand };
        readonly HueBar _hueBar = new HueBar { Height = 26, Cursor = Cursors.Hand };
        readonly Border[] _swatchBorders = new Border[8];
        Border _hexColorDot;
        TextBox _hexBox;
        readonly Slider[] _rgbSliders = new Slider[2]; // 0 = Brightness, 1 = Speed
        readonly TextBlock[] _rgbSliderBadges = new TextBlock[2];
        readonly bool[] _rgbSliderDragging = new bool[2];
        readonly bool[] _rgbSliderDirty = new bool[2];
        Button _syncSwitchBtn, _auraDirectBtn, _auraBiosBtn;
        TextBlock _syncSubLabel, _rgbHint;
        readonly Button[] _rgbModeBtns = new Button[8];
        Grid _dirRow, _argbRow, _gpuSyncRow;
        readonly Button[] _dirBtns = new Button[2];
        Stepper _argbLedStep;
        Button _gpuSyncSwitchBtn;
        TextBlock _gpuSyncSub;

        // Footer (status-only; every change applies and persists automatically)
        readonly TextBlock _statusDot = T("●", 11, Mint);
        readonly TextBlock _statusMain = T("正在连接主板硬件...", 13, Ink, true);
        readonly TextBlock _statusSub = T("便携独立运行 · 零奥创依赖", 11.5, Sub);

        // State
        readonly AppConfig _config;
        readonly SystemMeter _sysMeter = new SystemMeter();
        readonly bool _forcePreview;
        int _activeTab;
        int _selectedFan;
        int _selectedPoint;
        int _activePreset = -1;
        bool _syncingUi;
        bool _isPreview;
        ServiceInstallState _serviceState;
        bool _usingService;
        bool _hwInitDone;
        bool _serviceBusy;
        ushort _chipId;
        string _backendName = "连接中...";
        LiveTelemetry _telemetry = new LiveTelemetry();
        RgbHardwareInventory _rgbInv = new RgbHardwareInventory();
        FanProfile[] _fanCommitted;
        readonly Stack<FanProfile>[] _fanUndo = Enumerable.Range(0, 7).Select(_ => new Stack<FanProfile>()).ToArray();
        RgbConfig _rgbCommitted;
        readonly Stack<RgbConfig> _rgbUndo = new Stack<RgbConfig>();

        // Unified background hardware worker (Service Named-Pipe IPC or parallel direct hardware)
        ConcurrentQueue<Action<NuvotonDriver, RgbHardwareCoordinator, TinyFanPipeClient>> _hwQueue =
            new ConcurrentQueue<Action<NuvotonDriver, RgbHardwareCoordinator, TinyFanPipeClient>>();
        readonly AutoResetEvent _wakePoll = new AutoResetEvent(false);
        readonly object _workerLifecycleLock = new object();
        readonly int[] _fanJobGen = new int[7];
        int _rgbJobGen;
        Thread _hwThread;
        volatile bool _workerStop;
        volatile bool _closing;
        int _lastCpuTempPushed = -999;
        RgbConfig _appliedRgb;

        // Tray, timers & single instance
        Forms.NotifyIcon _tray;
        System.Drawing.Icon _trayIcon;
        Forms.ContextMenu _trayMenu;
        static EventWaitHandle _singleWake;
        RegisteredWaitHandle _wakeReg;
        bool _quitting;
        DispatcherTimer _uiTick;
        DispatcherTimer _rgbAnimTick;
        readonly Stopwatch _animClock = Stopwatch.StartNew();

        const int SW_RESTORE = 9;
        const uint ASFW_ANY = 0xFFFFFFFF;

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);

        [DllImport("user32.dll")]
        static extern bool AllowSetForegroundWindow(uint dwProcessId);

        [DllImport("user32.dll")]
        static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        static extern bool IsIconic(IntPtr hWnd);

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    int dark = 1;
                    DwmSetWindowAttribute(hwnd, 20, ref dark, 4);
                    DwmSetWindowAttribute(hwnd, 19, ref dark, 4);
                    int captionBgr = 0x00281B14; // #141B28 HeaderBg seamless caption
                    DwmSetWindowAttribute(hwnd, 35, ref captionBgr, 4);
                }
            }
            catch { }
        }

        public MainWindow(AppConfig config, string initNotice, bool forcePreview, bool startInTray)
        {
            _config = config;
            _forcePreview = forcePreview;
            _activeTab = config.ActiveTab;
            _selectedFan = config.SelectedFan;
            _fanCommitted = config.Fans.Select(f => f.Clone()).ToArray();
            _rgbCommitted = config.Rgb.Clone();
            _serviceState = forcePreview ? ServiceInstallState.NotInstalled : ServiceManager.QueryState();

            Title = "TinyFan  ·  风扇与灯效控制";
            Icon = FanLogo();
            FontFamily = BodyFont;
            FontSize = 14;
            Background = C(Bg);
            Foreground = C(Ink);
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);
            TextOptions.SetTextFormattingMode(_root, TextFormattingMode.Ideal);
            TextOptions.SetTextRenderingMode(_root, TextRenderingMode.Grayscale);

            var wa = SystemParameters.WorkArea;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            MinWidth = Math.Min(980, wa.Width - 20);
            MinHeight = Math.Min(650, wa.Height - 30);
            Width = Math.Min(1180, wa.Width - 30);
            Height = Math.Min(748, wa.Height - 36);

            _root.Background = C(Bg);
            Content = _root;
            BuildUi();
            SwitchTab(_activeTab, false);
            SyncControlsFromProfile();
            SyncRgbControls();

            if (!string.IsNullOrEmpty(initNotice))
                SetStatus(Mint, initNotice, "配置保存在程序同目录 tinyfan.json");

            KeyDown += (s, e) =>
            {
                if ((Keyboard.Modifiers & ModifierKeys.Control) == 0 || e.OriginalSource is TextBox) return;
                if (e.Key == Key.Z) { UndoCurrentTab(); e.Handled = true; }
            };
            Closing += OnWindowClosing;
            StateChanged += delegate
            {
                if (WindowState == WindowState.Minimized && ShouldHideToTrayOnMinimize)
                    Hide();
            };

            if (!forcePreview)
            {
                Loaded += delegate
                {
                    InitSingleInstanceWake();
                    InitTray();
                    SyncTrayVisibility();
                    StartHardwareWorker();
                    StartTimers();
                    if (startInTray && !IsServiceManagedMode && _tray != null)
                        Dispatcher.BeginInvoke((Action)Hide, DispatcherPriority.ApplicationIdle);
                };
            }
            else
            {
                _isPreview = true;
                _chipId = 0xD42B;
                _backendName = "预览模式";
                _telemetry = new LiveTelemetry
                {
                    ChipId = 0xD42B,
                    FanRpms = new ushort[] { 448, 0, 0, 0, 0, 0, 0 },
                    FanDuties = new byte[] { 53, 0, 0, 0, 0, 0, 0 },
                    TempsC = new int?[] { 41, 44, 33, 42, null, null }
                };
                _rgbInv = new RgbHardwareInventory
                {
                    HasAura = true, AuraName = "AURA LED Controller", AuraFirmware = "AULA3-AR32-0309", AuraArgbCount = 3,
                    HasDram = true, DramName = "PawnIO I801 (8086:7AA3)", DramStickCount = 4, DramTotalLeds = 32,
                    HasGpu = true, GpuName = "影驰 RTX 4080 SUPER", GpuAddr = 0x50, GpuExternalSync = false
                };
                SetStatus(Orange, "预览模式（未连接实时硬件）", "风扇曲线与灯效动画可正常预览");
                UpdateLiveViews(true);
                SyncRgbControls();
            }
        }

        internal bool IsServiceManagedMode
        {
            get { return _usingService || (!_hwInitDone && _serviceState == ServiceInstallState.Running); }
        }

        internal bool ShouldHideToTrayOnClose
        {
            get { return !_quitting && !IsServiceManagedMode && _tray != null && _config.CloseToTray; }
        }

        internal bool ShouldHideToTrayOnMinimize
        {
            get { return !IsServiceManagedMode && _tray != null && _config.MinimizeToTray; }
        }

        FanProfile CurrentProfile { get { return _config.Fans[_selectedFan]; } }
        FanHwDescriptor CurrentFan { get { return BoardZ690A.Fans[_selectedFan]; } }
        RgbZoneId CurrentZoneId { get { return (RgbZoneId)_config.Rgb.SelectedZone; } }
        RgbZoneProfile ActiveRgbProfile
        {
            get { return _config.Rgb.SyncAll || _config.Rgb.SelectedZone == 0 ? _config.Rgb.Global : _config.Rgb.Zones[_config.Rgb.SelectedZone]; }
        }

        // =========================================================================
        // UI Construction
        // =========================================================================

        void BuildUi()
        {
            // === 1. Sleek Top Header with Capsule Tab Switcher ([ 风扇调节 ] [ 灯效控制 ]) ===
            var logo = new Image { Source = FanLogo(), Width = 30, Height = 30, Margin = M(0, 0, 10) };
            var title = T("TinyFan", 20, Ink, true);
            var div = new Border { Width = 1, Height = 16, Background = C(Line), Margin = M(14, 0, 12) };
            _boardBadge = T("Z690-A D4 · 风扇与灯效", 12.5, Sub);
            var leftHdr = Row(logo, title, div, _boardBadge);
            leftHdr.HorizontalAlignment = HorizontalAlignment.Left;
            Put(_top, leftHdr, 0);

            // Center capsule tab switcher
            _tabBtns[0] = Btn("风扇调节", () => SwitchTab(0, true), "\uEC4A", 2);
            _tabBtns[1] = Btn("灯效控制", () => SwitchTab(1, true), "\uE706", 3);
            for (int i = 0; i < 2; i++)
            {
                _tabBtns[i].Height = 32;
                _tabBtns[i].FontSize = 13;
                _tabBtns[i].Padding = M(16, 0, 16);
            }
            _tabBtns[0].Margin = M(0, 0, 4);
            var tabBox = B(Row(_tabBtns[0], _tabBtns[1]), Bg, 10, Line, 3);
            tabBox.HorizontalAlignment = HorizontalAlignment.Center;
            tabBox.VerticalAlignment = VerticalAlignment.Center;
            Put(_top, tabBox, 1);

            // Right quick actions
            _btnReadHw = Btn("读取硬件", RequestReadAllSnapshots, "\uE895", 0);
            _btnReadHw.Height = 32; _btnReadHw.FontSize = 12.5; _btnReadHw.Padding = M(12, 0, 12);
            _btnReadHw.Margin = M(0, 0, 8);

            _btnAllOff = Btn("一键关灯", QuickAllLightsOff, "\uE708", 0);
            _btnAllOff.Height = 32; _btnAllOff.FontSize = 12.5; _btnAllOff.Padding = M(12, 0, 12);
            _btnAllOff.Margin = M(0, 0, 8);

            _btnService = Btn("安装为服务", ToggleWindowsService, "\uE912", 0);
            _btnService.Height = 32; _btnService.FontSize = 12.5; _btnService.Padding = M(12, 0, 12);
            SyncServiceButton();

            var rightHdr = Row(_btnReadHw, _btnAllOff, _btnService);
            rightHdr.HorizontalAlignment = HorizontalAlignment.Right;
            Put(_top, rightHdr, 2);

            _top.Margin = M(22, 0, 22);
            _top.Height = 60;
            var headerBar = B(_top, HeaderBg, 0, Line);
            headerBar.BorderThickness = M(0, 0, 0, 1);
            Put(_root, headerBar, 0, 0);

            // === 2. Dual Workspace Container (same grid cell, zero layout jump) ===
            var host = new Grid { Margin = M(20, 16, 20, 14) };
            BuildFanPage();
            BuildRgbPage();
            host.Children.Add(_fanPage);
            host.Children.Add(_rgbPage);
            Put(_root, host, 0, 1);

            // === 3. Clean Bottom Status Bar (every edit applies & persists automatically) ===
            _footerGrid.Margin = M(22, 0, 22);
            _footerGrid.Height = 48;

            var statusLeft = G("a *");
            _statusDot.Margin = M(0, 0, 10);
            Put(statusLeft, _statusDot, 0);
            var stTexts = Col(_statusMain, _statusSub);
            stTexts.VerticalAlignment = VerticalAlignment.Center;
            _statusSub.Margin = M(0, 2);
            Put(statusLeft, stTexts, 1);
            Put(_footerGrid, statusLeft, 0);

            var footerBar = B(_footerGrid, HeaderBg, 0, Line);
            footerBar.BorderThickness = M(0, 1, 0, 0);
            Put(_root, footerBar, 0, 2);
        }

        void SyncServiceButton()
        {
            if (_btnService == null) return;
            _btnService.IsEnabled = !_serviceBusy;
            string glyph, text, tip;
            int style;
            if (_serviceBusy)
            {
                glyph = "\uE895"; text = "处理服务中..."; style = 0;
                tip = "正在配置 Windows 后台服务，请稍候...";
            }
            else if (_serviceState == ServiceInstallState.Running)
            {
                glyph = "\uE73E"; text = "后台服务: 运行中"; style = 2;
                tip = "TinyFan Windows 后台服务正在运行：\n· 开机自动生效风扇曲线与灯效（无需手动启动）\n· 休眠唤醒后自动恢复\n· 关闭窗口即退出界面进程，仅留后台服务运行（0 占用）\n· 再次打开界面毫秒级秒连\n点击可停止并卸载服务。";
            }
            else if (_serviceState == ServiceInstallState.Stopped || _serviceState == ServiceInstallState.Pending)
            {
                glyph = "\uE768"; text = "后台服务: 已停止"; style = 0;
                tip = "TinyFan 后台服务已安装但未运行。点击可启动或卸载服务。";
            }
            else
            {
                glyph = "\uE912"; text = "安装为服务"; style = 0;
                tip = "安装为 Windows 后台服务：\n· 开机自动应用风扇曲线与灯效（免手动打开）\n· 休眠唤醒自动恢复、后台驱动随温变色/直控动画\n· 打开窗口秒连硬件，退出窗口 0 占用";
            }
            var pair = Pair(glyph, text);
            foreach (TextBlock tb in pair.Children) tb.ClearValue(TextBlock.ForegroundProperty);
            _btnService.Content = pair;
            _btnService.ToolTip = tip;
            ApplyBtnStyle(_btnService, style);
        }

        void SwitchTab(int tab, bool save)
        {
            _activeTab = tab == 1 ? 1 : 0;
            _config.ActiveTab = _activeTab;
            ApplyBtnStyle(_tabBtns[0], _activeTab == 0 ? 2 : 3);
            ApplyBtnStyle(_tabBtns[1], _activeTab == 1 ? 2 : 3);
            Show(_fanPage, _activeTab == 0);
            Show(_rgbPage, _activeTab == 1);
            Show(_btnReadHw, _activeTab == 0);
            Show(_btnAllOff, _activeTab == 1);

            if (_activeTab == 1) SyncRgbControls();
            if (save) { try { _config.Save(); } catch { } }
        }

        // =========================================================================
        // Tab 0: Fan Page
        // =========================================================================

        void BuildFanPage()
        {
            _metrics.Margin = M(0, 0, 0, 14);
            BuildMetricCards();
            Put(_fanPage, _metrics, 0, 0);
            Put(_fanPage, _fanBody, 0, 1);
            BuildFanListCard();
            BuildCurveCard();
            BuildFanControlCard();
        }

        void BuildMetricCards()
        {
            string[] labels = { "CPU 占用", "CPU 温度", "CPU 风扇", "内存占用" };
            string[] units = { "%", "°C", "RPM", "%" };
            string[] glyphs = { "\uEEA1", "\uE9CA", "\uEC4A", "\uE950" };
            string[] cols = { Blue, Orange, Mint, Violet };

            for (int i = 0; i < 4; i++)
            {
                _metricNames[i] = T(labels[i], 12.5, Sub, true);
                var ic = I(glyphs[i], 14.5, cols[i]);
                ic.Margin = M(0, 0, 7);
                var g = G("* a", "a a");
                var head = Row(ic, _metricNames[i]);
                Put(g, head);
                Grid.SetColumnSpan(head, 2);

                _metricVals[i] = T("—", 26, Ink, true);
                var unit = T(units[i], 12.5, Sub, true);
                unit.Margin = M(6, 7);
                var valRow = Row(_metricVals[i], unit);
                valRow.Margin = M(0, 3);
                Put(g, valRow, 0, 1);

                _sparklines[i] = new Polyline
                {
                    Stroke = C(cols[i]),
                    StrokeThickness = 1.8,
                    StrokeLineJoin = PenLineJoin.Round,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round
                };
                var cv = new Canvas { Height = 26, Width = 78, ClipToBounds = true, VerticalAlignment = VerticalAlignment.Center };
                cv.Children.Add(_sparklines[i]);
                Put(g, cv, 1, 1);

                var card = B(g, Card, 12, Line);
                card.Padding = M(16, 11, 16, 9);
                Put(_metrics, card, i * 2);
            }
        }

        void BuildFanListCard()
        {
            var col = Col(T("风扇列表", 15, Ink, true));
            col.Children.Add(new Border { Height = 10 });

            for (int i = 0; i < BoardZ690A.Fans.Length; i++)
            {
                int idx = i;
                var fan = BoardZ690A.Fans[i];
                var rowG = G("* a");
                _fanNameTexts[i] = T(fan.Name, 12.5, Ink, false);
                Put(rowG, _fanNameTexts[i], 0);

                _fanEqTags[i] = T("EQ", 10, Mint, true);
                _fanEqTags[i].Margin = M(0, 0, 6);
                _fanRpmTexts[i] = T("—", 11.5, Sub, false);
                Put(rowG, Row(_fanEqTags[i], _fanRpmTexts[i]), 1);

                var item = B(rowG, "#131926", 8, Line);
                item.Padding = M(10, 9, 10, 9);
                item.Margin = M(0, 0, 0, 7);
                item.Cursor = Cursors.Hand;
                item.MouseLeftButtonDown += delegate { SelectFan(idx); };
                item.MouseEnter += delegate { if (_selectedFan != idx) item.BorderBrush = C("#46597A"); };
                item.MouseLeave += delegate { if (_selectedFan != idx) item.BorderBrush = C(Line); };
                _fanCards[i] = item;
                col.Children.Add(item);
            }

            Put(_fanBody, B(col, Card, 14, Line, 14), 0);
        }

        void BuildCurveCard()
        {
            var plot = G("*", "a a * a");

            var hdr = G("* a");
            Put(hdr, _chartTitle, 0);
            _chartTarget.Margin = M(8, 0, 0);
            Put(hdr, Row(_chartLive, _chartTarget), 1);
            Put(plot, hdr, 0, 0);

            var leg = Row(
                T("●", 11, Blue), T(" 曲线目标    ", 12, Sub),
                T("●", 11, Orange), T(" 实测运行点    ", 12, Sub),
                _eqLegend);
            leg.Margin = M(0, 6, 0, 6);
            Put(plot, leg, 0, 1);

            _curve.PointSelected += idx => { _selectedPoint = idx; SyncPointSteppers(); };
            _curve.CurveChangedLive += delegate
            {
                _activePreset = -1;
                SyncPointSteppers();
                UpdatePresetButtons();
                UpdateChartReadout();
            };
            _curve.CurveCommitted += CommitSelectedFan;
            Put(plot, _curve, 0, 2);

            var lower = G("* 22 *", "a a");
            var rule = Rule();
            rule.Margin = M(0, 6, 0, 0);
            Put(lower, rule, 0, 0);
            Grid.SetColumnSpan(rule, 3);

            for (int i = 0; i < 2; i++)
            {
                int which = i;
                var sg = G("* a", "a a a");
                Put(sg, Pair(i == 0 ? "\uE74A" : "\uE74B", i == 0 ? "风扇加速时间" : "风扇减速时间", Ink, 13), 0, 0);

                _smoothBadges[i] = T("极流畅 12s", 12, Mint, true);
                Put(sg, _smoothBadges[i], 1, 0);

                var sl = _smoothSliders[i] = CreateSleekSlider(0, DualModeMath.SmoothPresets.Length - 1, true);
                AutomationProperties.SetName(sl, i == 0 ? "风扇加速时间" : "风扇减速时间");
                sl.PreviewMouseLeftButtonDown += delegate { _smoothDragging[which] = true; _smoothDragDirty[which] = false; };
                sl.PreviewMouseLeftButtonUp += delegate
                {
                    if (_smoothDragging[which])
                    {
                        bool dirty = _smoothDragDirty[which];
                        _smoothDragging[which] = false; _smoothDragDirty[which] = false;
                        if (dirty) ApplySmoothSliderToProfile(which, true);
                    }
                };
                sl.LostMouseCapture += delegate
                {
                    if (_smoothDragging[which])
                    {
                        bool dirty = _smoothDragDirty[which];
                        _smoothDragging[which] = false; _smoothDragDirty[which] = false;
                        if (dirty) ApplySmoothSliderToProfile(which, true);
                    }
                };
                sl.ValueChanged += delegate
                {
                    if (_syncingUi) return;
                    if (_smoothDragging[which]) _smoothDragDirty[which] = true;
                    ApplySmoothSliderToProfile(which, !_smoothDragging[which]);
                };
                Put(sg, sl, 0, 1);
                Grid.SetColumnSpan(sl, 2);

                Put(sg, T("流畅", 11.5, Sub), 0, 2);
                var rightEnd = T("立即", 11.5, Sub);
                rightEnd.HorizontalAlignment = HorizontalAlignment.Right;
                Put(sg, rightEnd, 1, 2);
                sg.Margin = M(0, 11, 0, 0);
                Put(lower, sg, i * 2, 1);
            }

            Put(plot, lower, 0, 3);
            Put(_fanBody, B(plot, Card, 14, Line, 18), 2);
        }

        void BuildFanControlCard()
        {
            var col = Col();
            var hdr = G("* a");
            Put(hdr, T("调节控制", 16, Ink, true), 0);
            var rst = Btn("重置", ResetSelectedFan, "\uE72C", 3);
            rst.Height = 28; rst.FontSize = 12.5; rst.Padding = M(6, 0, 6);
            Put(hdr, rst, 1);
            col.Children.Add(hdr);

            var modeRow = G("* 6 *");
            modeRow.Margin = M(0, 12, 0, 12);
            for (int i = 0; i < 2; i++)
            {
                int m = i;
                _modeBtns[i] = Btn(i == 0 ? "智能曲线" : "固定转速", () => SetFanMode(m == 1 ? FanControlMode.Fixed : FanControlMode.Smart));
                _modeBtns[i].Height = 34; _modeBtns[i].FontSize = 13; _modeBtns[i].Padding = M(4, 0, 4);
                Put(modeRow, _modeBtns[i], i * 2);
            }
            col.Children.Add(modeRow);

            var eqRow = G("* a");
            eqRow.Margin = M(0, 2, 0, 10);
            _eqSubLabel = T("PWM + DC 双模降压静音", 11.5, Sub);
            _eqSubLabel.Margin = M(22, 2, 0, 0);
            Put(eqRow, Col(Pair("\uE708", "EQ 极安静模式", Mint, 13.5), _eqSubLabel), 0);
            _eqSwitchBtn = Btn("EQ", ToggleEqMode, "", 3);
            _eqSwitchBtn.Height = 28; _eqSwitchBtn.Padding = M(2);
            Put(eqRow, _eqSwitchBtn, 1);
            col.Children.Add(eqRow);

            col.Children.Add(Rule());

            var presetRow = G("* 5 * 5 * 5 *");
            presetRow.Margin = M(0, 12, 0, 12);
            string[] pNames = { "原机", "安静", "标准", "加速" };
            for (int i = 0; i < 4; i++)
            {
                int pi = i;
                var b = _presetBtns[i] = Btn(pNames[i], () => ApplyQuickPreset(pi));
                b.Height = 32; b.FontSize = 12.5; b.Padding = M(2, 0, 2);
                Put(presetRow, b, i * 2);
            }

            var ptRow = G("* 5 * 5 * 5 *");
            ptRow.Margin = M(0, 0, 0, 10);
            for (int i = 0; i < 4; i++)
            {
                int pi = i;
                var b = _pointBtns[i] = Btn("P" + (i + 1), () =>
                {
                    _selectedPoint = pi;
                    _curve.SelectedPoint = pi;
                    _curve.InvalidateVisual();
                    SyncPointSteppers();
                });
                b.Height = 29; b.FontSize = 12; b.Padding = M(2, 0, 2);
                Put(ptRow, b, i * 2);
            }

            _ptTempStep = new Stepper("节点温度", 10, 100, "°C", 1);
            _ptRpmStep = new Stepper("节点转速", 0, 2500, "RPM", 25);
            _ptTempStep.ValueCommitted += OnPointStepperChanged;
            _ptRpmStep.ValueCommitted += OnPointStepperChanged;

            _smartPanel = Col(presetRow, ptRow, MakeField("节点温度", _ptTempStep), MakeField("目标转速", _ptRpmStep));
            col.Children.Add(_smartPanel);

            _fixedRpmStep = new Stepper("固定转速", 0, 2500, "RPM", 25);
            _fixedRpmStep.ValueCommitted += delegate
            {
                if (_syncingUi) return;
                CurrentProfile.FixedRpm = (ushort)_fixedRpmStep.Value;
                UpdateFixedDutyFromRpm();
                SyncFixedControls();
                CommitSelectedFan();
            };

            _fixedRpmSlider = CreateSleekSlider(0, 2500, false);
            _fixedRpmSlider.Margin = M(0, 10, 0, 4);
            _fixedRpmSlider.PreviewMouseLeftButtonDown += delegate { _fixedSliderDragging = true; _fixedSliderDirty = false; };
            _fixedRpmSlider.PreviewMouseLeftButtonUp += delegate
            {
                if (_fixedSliderDragging)
                {
                    bool dirty = _fixedSliderDirty;
                    _fixedSliderDragging = false; _fixedSliderDirty = false;
                    if (dirty) ApplyFixedSlider(true);
                }
            };
            _fixedRpmSlider.LostMouseCapture += delegate
            {
                if (_fixedSliderDragging)
                {
                    bool dirty = _fixedSliderDirty;
                    _fixedSliderDragging = false; _fixedSliderDirty = false;
                    if (dirty) ApplyFixedSlider(true);
                }
            };
            _fixedRpmSlider.ValueChanged += delegate
            {
                if (_syncingUi) return;
                if (_fixedSliderDragging) _fixedSliderDirty = true;
                ApplyFixedSlider(!_fixedSliderDragging);
            };

            _fixedPanel = Col(MakeField("固定目标转速", _fixedRpmStep), _fixedRpmSlider);
            _fixedPanel.Margin = M(0, 8, 0, 0);
            col.Children.Add(_fixedPanel);

            _panelHint = T("拖动左侧曲线节点或调节滑块，松手即刻写入主板；支持 EQ 极安静双模与 10Hz 流畅调速。", 12, Sub);
            _panelHint.TextWrapping = TextWrapping.Wrap;
            _panelHint.LineHeight = 19;
            _panelHint.Margin = M(0, 14, 0, 0);
            col.Children.Add(_panelHint);

            Put(_fanBody, B(col, Card, 14, Line, 16), 4);
        }

        // =========================================================================
        // Tab 1: RGB Lighting Page (Unified TinyFan Dark Aesthetic)
        // =========================================================================

        void BuildRgbPage()
        {
            _rgbCards.Margin = M(0, 0, 0, 14);
            BuildRgbSummaryCards();
            Put(_rgbPage, _rgbCards, 0, 0);
            Put(_rgbPage, _rgbBody, 0, 1);
            BuildRgbZoneListCard();
            BuildRgbColorCard();
            BuildRgbControlCard();
        }

        void BuildRgbSummaryCards()
        {
            string[] titles = { "主板与 ARGB", "芝奇皇家戟内存", "影驰显卡灯效", "当前灯效策略" };
            string[] glyphs = { "\uE950", "\uE964", "\uE7F4", "\uE790" };
            string[] cols = { Mint, Violet, Orange, Blue };

            for (int i = 0; i < 4; i++)
            {
                var ic = I(glyphs[i], 14.5, cols[i]);
                ic.Margin = M(0, 0, 7);
                var head = Row(ic, T(titles[i], 12.5, Sub, true));

                _rgbStatMain[i] = T("探测中...", 18.5, Ink, true);
                _rgbStatMain[i].Margin = M(0, 5, 0, 2);
                _rgbStatSub[i] = T("等待硬件响应", 11.5, Sub);

                var content = Col(head, _rgbStatMain[i], _rgbStatSub[i]);
                var layout = G("*");
                Put(layout, content);
                if (i == 0)
                {
                    _auraDirectBtn = Btn("软件直控", () => {
                        _config.Rgb.AuraDirect = !_config.Rgb.AuraDirect;
                        SyncRgbControls();
                        CommitRgbConfigInternal(true, true, true);
                    }, "", 3);
                    _auraDirectBtn.HorizontalAlignment = HorizontalAlignment.Right;
                    _auraDirectBtn.VerticalAlignment = VerticalAlignment.Top;
                    _auraDirectBtn.Height = 26;
                    _auraDirectBtn.Padding = M(7, 0, 7);
                    _auraDirectBtn.FontSize = 11.5;
                    _auraDirectBtn.ToolTip = "只切换主板和 ARGB 的控制方式。直控动画需要 TinyFan 在后台运行。";
                    Put(layout, _auraDirectBtn);

                    _auraBiosBtn = Btn("开启主板灯", EnableBiosLed, "", 2);
                    _auraBiosBtn.HorizontalAlignment = HorizontalAlignment.Right;
                    _auraBiosBtn.VerticalAlignment = VerticalAlignment.Top;
                    _auraBiosBtn.Height = 26;
                    _auraBiosBtn.Padding = M(7, 0, 7);
                    _auraBiosBtn.FontSize = 11.5;
                    _auraBiosBtn.ToolTip = "修改 BIOS 的 LED lighting 工作状态（奥创中的 RGB LED S0 Switch），重启后生效。";
                    _auraBiosBtn.Visibility = Visibility.Collapsed;
                    Put(layout, _auraBiosBtn);
                }
                var card = B(layout, Card, 12, Line);
                card.Padding = M(16, 11, 16, 10);
                Put(_rgbCards, card, i * 2);
            }
        }

        void BuildRgbZoneListCard()
        {
            string[] names = { "全部同步", "主板板载灯效", "ARGB 接口 1", "ARGB 接口 2", "ARGB 接口 3", "皇家戟内存", "影驰 RTX 4080S" };
            string[] badges = { "统控", "Aura", "5V", "5V", "5V", "SMBus", "GPU" };

            var col = Col(T("灯区列表", 15, Ink, true));
            col.Children.Add(new Border { Height = 10 });

            for (int i = 0; i < 7; i++)
            {
                int idx = i;
                var rowG = G("a * a");
                _zoneDots[i] = new Ellipse { Width = 8, Height = 8, Fill = C(Blue), Margin = M(0, 0, 8), VerticalAlignment = VerticalAlignment.Center };
                Put(rowG, _zoneDots[i], 0);

                _zoneNameTexts[i] = T(names[i], 12.5, Ink, false);
                Put(rowG, _zoneNameTexts[i], 1);

                _zoneBadgeTexts[i] = T(badges[i], 10.5, Sub, true);
                _zoneBadgeTexts[i].Margin = M(6, 0, 0);
                Put(rowG, _zoneBadgeTexts[i], 2);

                var item = B(rowG, "#131926", 8, Line);
                item.Padding = M(10, 9, 10, 9);
                item.Margin = M(0, 0, 0, 7);
                item.Cursor = Cursors.Hand;
                item.MouseLeftButtonDown += delegate { SelectRgbZone(idx); };
                item.MouseEnter += delegate { if (_config.Rgb.SelectedZone != idx) item.BorderBrush = C("#46597A"); };
                item.MouseLeave += delegate { if (_config.Rgb.SelectedZone != idx) item.BorderBrush = C(Line); };
                _zoneCards[i] = item;
                col.Children.Add(item);
            }

            Put(_rgbBody, B(col, Card, 14, Line, 14), 0);
        }

        void BuildRgbColorCard()
        {
            var g = G("*", "a a * a a a");

            // Header
            var hdr = G("* a");
            Put(hdr, _rgbZoneTitle, 0);
            Put(hdr, _rgbZoneBadge, 1);
            Put(g, hdr, 0, 0);

            // Live Animated LED Strip Preview
            _rgbPreview.Margin = M(0, 10, 0, 12);
            Put(g, _rgbPreview, 0, 1);

            // Interactive 2D HSV Color Pad
            _colorPad.ColorChangedLive += c => OnColorPicked(c, false);
            _colorPad.ColorCommitted += c => OnColorPicked(c, true);
            Put(g, _colorPad, 0, 2);

            // Full-Spectrum Hue Slider
            _hueBar.Margin = M(0, 10, 0, 10);
            _hueBar.HueChangedLive += h =>
            {
                _colorPad.SetHsv(h, _colorPad.Saturation, _colorPad.Value);
                OnColorPicked(RgbColor.FromHsv(h, _colorPad.Saturation, _colorPad.Value), false);
            };
            _hueBar.HueCommitted += h =>
            {
                _colorPad.SetHsv(h, _colorPad.Saturation, _colorPad.Value);
                OnColorPicked(RgbColor.FromHsv(h, _colorPad.Saturation, _colorPad.Value), true);
            };
            Put(g, _hueBar, 0, 3);

            // Swatches + HEX Input Row
            var swatchRow = G("* a");
            var swPanel = Row();
            for (int i = 0; i < RgbCatalog.Swatches.Length; i++)
            {
                int si = i;
                var sw = RgbCatalog.Swatches[i];
                var dot = new Border
                {
                    Width = 22, Height = 22,
                    CornerRadius = new CornerRadius(11),
                    Background = new SolidColorBrush(Color.FromRgb(sw.Color.R, sw.Color.G, sw.Color.B)),
                    BorderBrush = C("#2E3A50"),
                    BorderThickness = new Thickness(2),
                    Margin = M(0, 0, 8),
                    Cursor = Cursors.Hand,
                    ToolTip = sw.Name + " (" + sw.Color.ToHex() + ")"
                };
                dot.MouseLeftButtonDown += delegate { ApplySwatchColor(RgbCatalog.Swatches[si].Color); };
                _swatchBorders[i] = dot;
                swPanel.Children.Add(dot);
            }
            Put(swatchRow, swPanel, 0);

            _hexColorDot = new Border
            {
                Width = 18, Height = 18, CornerRadius = new CornerRadius(5),
                Background = C(Blue), Margin = M(0, 0, 8)
            };
            _hexBox = new TextBox
            {
                Width = 76, Height = 28,
                Background = C("#111824"), Foreground = C(Ink), CaretBrush = C(Blue),
                BorderBrush = C(Line), BorderThickness = new Thickness(1),
                FontFamily = BodyFont, FontSize = 12.5, FontWeight = FontWeights.SemiBold,
                TextAlignment = TextAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
                MaxLength = 7, Text = "#629AFF"
            };
            _hexBox.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter) { TryCommitHexInput(); e.Handled = true; }
            };
            _hexBox.LostKeyboardFocus += delegate { TryCommitHexInput(); };
            Put(swatchRow, Row(_hexColorDot, _hexBox), 1);
            swatchRow.Margin = M(0, 2, 0, 6);
            Put(g, swatchRow, 0, 4);

            // Bottom Twin Sliders: Brightness & Speed (identical look to Fan Smooth Sliders!)
            var lower = G("* 22 *", "a a");
            var rule = Rule();
            rule.Margin = M(0, 6, 0, 0);
            Put(lower, rule, 0, 0);
            Grid.SetColumnSpan(rule, 3);

            string[] sTitles = { "灯效亮度", "动画速度" };
            string[] sGlyphs = { "\uE706", "\uEC4A" };
            string[] sLeft = { "暗", "舒缓" };
            string[] sRight = { "最亮", "疾速" };

            for (int i = 0; i < 2; i++)
            {
                int which = i;
                var sg = G("* a", "a a a");
                Put(sg, Pair(sGlyphs[i], sTitles[i], Ink, 13), 0, 0);
                _rgbSliderBadges[i] = T("80%", 12, i == 0 ? Mint : Blue, true);
                Put(sg, _rgbSliderBadges[i], 1, 0);

                var sl = _rgbSliders[i] = CreateSleekSlider(0, 100, false);
                AutomationProperties.SetName(sl, sTitles[i]);
                sl.PreviewMouseLeftButtonDown += delegate { _rgbSliderDragging[which] = true; _rgbSliderDirty[which] = false; };
                sl.PreviewMouseLeftButtonUp += delegate
                {
                    if (_rgbSliderDragging[which])
                    {
                        bool dirty = _rgbSliderDirty[which];
                        _rgbSliderDragging[which] = false; _rgbSliderDirty[which] = false;
                        if (dirty) ApplyRgbSlider(which, true);
                    }
                };
                sl.LostMouseCapture += delegate
                {
                    if (_rgbSliderDragging[which])
                    {
                        bool dirty = _rgbSliderDirty[which];
                        _rgbSliderDragging[which] = false; _rgbSliderDirty[which] = false;
                        if (dirty) ApplyRgbSlider(which, true);
                    }
                };
                sl.ValueChanged += delegate
                {
                    if (_syncingUi) return;
                    if (_rgbSliderDragging[which]) _rgbSliderDirty[which] = true;
                    ApplyRgbSlider(which, !_rgbSliderDragging[which]);
                };
                Put(sg, sl, 0, 1);
                Grid.SetColumnSpan(sl, 2);

                Put(sg, T(sLeft[i], 11.5, Sub), 0, 2);
                var re = T(sRight[i], 11.5, Sub);
                re.HorizontalAlignment = HorizontalAlignment.Right;
                Put(sg, re, 1, 2);
                sg.Margin = M(0, 11, 0, 0);
                Put(lower, sg, i * 2, 1);
            }

            Put(g, lower, 0, 5);
            Put(_rgbBody, B(g, Card, 14, Line, 18), 2);
        }

        void BuildRgbControlCard()
        {
            var col = Col();
            var hdr = G("* a");
            Put(hdr, T("灯效控制", 16, Ink, true), 0);
            var rst = Btn("重置", ResetRgbConfig, "\uE72C", 3);
            rst.Height = 28; rst.FontSize = 12.5; rst.Padding = M(6, 0, 6);
            Put(hdr, rst, 1);
            col.Children.Add(hdr);

            // Global Sync toggle switch (matching EQ toggle style!)
            var syncRow = G("* a");
            syncRow.Margin = M(0, 12, 0, 10);
            _syncSubLabel = T("主板 + ARGB + 皇家戟 + 显卡联动", 11.5, Sub);
            _syncSubLabel.Margin = M(22, 2, 0, 0);
            Put(syncRow, Col(Pair("\uE895", "全设备同步", Mint, 13.5), _syncSubLabel), 0);
            _syncSwitchBtn = Btn("同步", ToggleRgbSyncAll, "", 3);
            _syncSwitchBtn.Height = 28; _syncSwitchBtn.Padding = M(2);
            Put(syncRow, _syncSwitchBtn, 1);
            col.Children.Add(syncRow);

            col.Children.Add(Rule());

            // 2x4 Curated Hardware Mode Grid
            var modeGrid = G("* 6 *", "a 6 a 6 a 6 a");
            modeGrid.Margin = M(0, 12, 0, 12);
            for (int i = 0; i < RgbCatalog.Modes.Length; i++)
            {
                int mi = i;
                var m = RgbCatalog.Modes[i];
                var b = _rgbModeBtns[i] = Btn(m.Name, () => SelectRgbMode(m.Mode));
                b.Height = 33; b.FontSize = 12.5; b.Padding = M(4, 0, 4);
                Put(modeGrid, b, (i % 2) * 2, (i / 2) * 2);
            }
            col.Children.Add(modeGrid);

            // Contextual Direction Row (for Rainbow / Comet)
            _dirRow = G("* 6 *");
            _dirRow.Margin = M(0, 0, 0, 10);
            _dirBtns[0] = Btn("正向流动", () => SetRgbDirection(false));
            _dirBtns[1] = Btn("反向流动", () => SetRgbDirection(true));
            for (int i = 0; i < 2; i++) { _dirBtns[i].Height = 30; _dirBtns[i].FontSize = 12; _dirBtns[i].Padding = M(4, 0, 4); }
            Put(_dirRow, _dirBtns[0], 0);
            Put(_dirRow, _dirBtns[1], 2);
            col.Children.Add(_dirRow);

            // Contextual ARGB LED Count Row (only when ARGB 1..3 selected)
            _argbLedStep = new Stepper("ARGB灯珠数", 1, 120, "颗", 1);
            _argbLedStep.ValueCommitted += delegate
            {
                if (_syncingUi) return;
                int z = _config.Rgb.SelectedZone;
                if (z >= (int)RgbZoneId.Argb1 && z <= (int)RgbZoneId.Argb3)
                {
                    _config.Rgb.Zones[z].ArgbLedCount = _argbLedStep.Value;
                    CommitRgbConfig(true);
                }
            };
            _argbRow = MakeField("灯珠数量", _argbLedStep);
            _argbRow.Margin = M(0, 0, 0, 10);
            col.Children.Add(_argbRow);

            // Contextual GALAX GPU External 5V Sync Cable Toggle (only when GPU selected)
            _gpuSyncRow = G("* a");
            _gpuSyncRow.Margin = M(0, 0, 0, 10);
            _gpuSyncSub = T("开启后由主板 5V 线接管显卡灯效", 11, Sub);
            _gpuSyncSub.Margin = M(0, 2, 0, 0);
            Put(_gpuSyncRow, Col(T("跟随主板 5V 同步线", 13, Ink, true), _gpuSyncSub), 0);
            _gpuSyncSwitchBtn = Btn("主板同步线", ToggleGpuExternalSync, "", 3);
            _gpuSyncSwitchBtn.Height = 28; _gpuSyncSwitchBtn.Padding = M(2);
            Put(_gpuSyncRow, _gpuSyncSwitchBtn, 1);
            col.Children.Add(_gpuSyncRow);

            _rgbHint = T("", 12, Sub);
            _rgbHint.TextWrapping = TextWrapping.Wrap;
            _rgbHint.LineHeight = 19;
            _rgbHint.Margin = M(0, 4, 0, 0);
            col.Children.Add(_rgbHint);

            Put(_rgbBody, B(col, Card, 14, Line, 16), 4);
        }

        static Slider CreateSleekSlider(double min, double max, bool snapTick)
        {
            var s = new Slider
            {
                Minimum = min,
                Maximum = max,
                TickFrequency = 1,
                IsSnapToTickEnabled = snapTick,
                IsMoveToPointEnabled = true,
                Height = 28
            };
            s.Template = (ControlTemplate)XamlReader.Parse(
                @"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Slider'>
                    <Grid Background='Transparent'>
                      <Border Background='#34425B' Height='5' CornerRadius='2.5'/>
                      <Track Name='PART_Track' Orientation='Horizontal'>
                        <Track.Resources>
                          <Style TargetType='RepeatButton'>
                            <Setter Property='Template'>
                              <Setter.Value>
                                <ControlTemplate TargetType='RepeatButton'><Border Background='Transparent'/></ControlTemplate>
                              </Setter.Value>
                            </Setter>
                          </Style>
                        </Track.Resources>
                        <Track.DecreaseRepeatButton><RepeatButton Command='Slider.DecreaseLarge'/></Track.DecreaseRepeatButton>
                        <Track.Thumb>
                          <Thumb Width='18' Height='18' Cursor='Hand'>
                            <Thumb.Template>
                              <ControlTemplate TargetType='Thumb'>
                                <Ellipse Stroke='#8CB9FF' StrokeThickness='3.5' Fill='#F4F9FF'/>
                              </ControlTemplate>
                            </Thumb.Template>
                          </Thumb>
                        </Track.Thumb>
                        <Track.IncreaseRepeatButton><RepeatButton Command='Slider.IncreaseLarge'/></Track.IncreaseRepeatButton>
                      </Track>
                    </Grid>
                  </ControlTemplate>");
            return s;
        }

        static Grid MakeField(string label, Stepper step)
        {
            var g = G("* a");
            g.Margin = M(0, 8, 0, 0);
            Put(g, T(label, 13, "#CBD6E8"), 0);
            Put(g, step, 1);
            return g;
        }

        static Border MakeTogglePill(bool on)
        {
            var dot = new Ellipse
            {
                Width = 16, Height = 16, Fill = Brushes.White, Margin = new Thickness(3),
                HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left
            };
            var track = B(dot, on ? "#159C89" : "#445168", 12, "Transparent");
            track.Width = 40;
            return track;
        }

        // =========================================================================
        // Fan Actions
        // =========================================================================

        void SelectFan(int idx)
        {
            if (idx < 0 || idx >= BoardZ690A.Fans.Length) return;
            if (_selectedFan != idx) _history[2].Clear();
            _selectedFan = idx;
            _config.SelectedFan = idx;
            _selectedPoint = 0;
            _activePreset = -1;
            SyncControlsFromProfile();
            UpdateLiveViews(false);
        }

        void SetFanMode(FanControlMode mode)
        {
            if (CurrentProfile.Mode == mode) return;
            CurrentProfile.Mode = mode;
            SyncControlsFromProfile();
            CommitSelectedFan();
        }

        void ToggleEqMode()
        {
            if (!CurrentFan.EqSupported || !CurrentProfile.Calibration.IsDualModeReady()) return;
            CurrentProfile.EqEnabled = !CurrentProfile.EqEnabled;
            ushort minR = CurrentProfile.MinAllowedRpm();
            for (int i = 0; i < 4; i++)
                if (CurrentProfile.SmartPoints[i].Rpm < minR)
                    CurrentProfile.SmartPoints[i].Rpm = minR;
            if (CurrentProfile.FixedRpm < minR) CurrentProfile.FixedRpm = minR;
            SyncControlsFromProfile();
            CommitSelectedFan();
        }

        void ApplyQuickPreset(int pi)
        {
            _activePreset = pi;
            DualModeMath.ApplyStylePreset(CurrentProfile, CurrentFan, pi);
            SyncControlsFromProfile();
            CommitSelectedFan();
        }

        void ResetSelectedFan()
        {
            _activePreset = 0;
            DualModeMath.ApplyStylePreset(CurrentProfile, CurrentFan, 0);
            SyncControlsFromProfile();
            CommitSelectedFan();
        }

        void OnPointStepperChanged()
        {
            if (_syncingUi || CurrentProfile.Mode != FanControlMode.Smart) return;
            _activePreset = -1;
            DualModeMath.MoveSmartPoint(
                CurrentProfile.SmartPoints, _selectedPoint,
                _ptTempStep.Value, _ptRpmStep.Value,
                CurrentProfile.MinAllowedRpm(), CurrentProfile.MaxFanRpm());
            SyncPointSteppers();
            UpdatePresetButtons();
            _curve.InvalidateVisual();
            CommitSelectedFan();
        }

        void ApplyFixedSlider(bool commit)
        {
            ushort r = (ushort)Math.Round(_fixedRpmSlider.Value);
            CurrentProfile.FixedRpm = r;
            UpdateFixedDutyFromRpm();
            _syncingUi = true;
            _fixedRpmStep.SetSilent(r);
            _syncingUi = false;
            _curve.InvalidateVisual();
            UpdateChartReadout();
            if (commit) CommitSelectedFan();
        }

        void UpdateFixedDutyFromRpm()
        {
            ushort maxR = CurrentProfile.MaxFanRpm();
            CurrentProfile.FixedDutyPct = maxR > 0
                ? (byte)Math.Max(0, Math.Min(100, (CurrentProfile.FixedRpm * 100 + maxR / 2) / maxR))
                : (byte)50;
        }

        void ApplySmoothSliderToProfile(int which, bool commit)
        {
            int idx = Math.Max(0, Math.Min(DualModeMath.SmoothPresets.Length - 1, (int)Math.Round(_smoothSliders[which].Value)));
            var preset = DualModeMath.SmoothPresets[idx];
            if (which == 0) { CurrentProfile.StepUpTime = preset.Time; CurrentProfile.StepUpUnit = preset.Unit; }
            else { CurrentProfile.StepDownTime = preset.Time; CurrentProfile.StepDownUnit = preset.Unit; }
            UpdateSmoothBadges();
            if (commit) CommitSelectedFan();
        }

        void CommitSelectedFan() { CommitSelectedFanInternal(true); }

        void CommitSelectedFanInternal(bool recordUndo)
        {
            CurrentProfile.Managed = true;
            if (recordUndo && _fanCommitted[_selectedFan] != null && !_fanCommitted[_selectedFan].SameSettingsAs(CurrentProfile))
            {
                _fanUndo[_selectedFan].Push(_fanCommitted[_selectedFan].Clone());
                TrimStack(_fanUndo[_selectedFan], 25);
            }
            _fanCommitted[_selectedFan] = CurrentProfile.Clone();

            var profCopy = CurrentProfile.Clone();
            var fan = CurrentFan;
            var plan = DualModeMath.BuildHardwarePlan(fan, profCopy);

            if (_isPreview)
            {
                try { _config.Save(); } catch { }
                _telemetry.FanRpms[fan.Id] = profCopy.Mode == FanControlMode.Fixed
                    ? profCopy.FixedRpm : profCopy.SmartPoints[0].Rpm;
                SetStatus(Mint, "预览模式：已保存 " + fan.Name + " 到 tinyfan.json", "管理员模式下将即时写入 NCT6798D");
                UpdateLiveViews(false);
                return;
            }

            // Snapshot full config for service mode; standalone saves locally on worker.
            AppConfig cfgCopy = null;
            if (_usingService)
            {
                bool mig;
                cfgCopy = AppConfig.Deserialize(_config.Serialize(), out mig);
            }
            else
            {
                try { _config.Save(); } catch { }
            }

            int gen = Interlocked.Increment(ref _fanJobGen[fan.Id]);
            SetStatus(Orange, "正在写入 " + fan.Name + "...", "更新 NCT6798D 硬件曲线与步进寄存器");
            EnqueueHw((drv, rgb, pipe) =>
            {
                if (gen != Volatile.Read(ref _fanJobGen[fan.Id])) return;
                try
                {
                    string modeDesc;
                    LiveTelemetry freshTel = null;
                    if (pipe != null)
                    {
                        modeDesc = pipe.ApplyFan(fan.Id, cfgCopy ?? _config, out freshTel);
                    }
                    else
                    {
                        if (drv == null)
                        {
                            Dispatcher.BeginInvoke((Action)delegate
                            {
                                SetStatus(ErrRed, "风扇硬件未连接（需管理员权限 + PawnIO）", "灯效仍可独立控制");
                            });
                            return;
                        }
                        drv.ApplyFanPlan(fan, plan);
                        if (profCopy.Mode == FanControlMode.Fixed)
                            modeDesc = plan.EqEnabled ? "EQ 固定模式 · 立即响应" : "固定模式 · 立即响应";
                        else
                        {
                            var upP = DualModeMath.SmoothPresets[DualModeMath.SmoothToSliderIdx(plan.StepUpTime, plan.StepUpUnit)];
                            var dnP = DualModeMath.SmoothPresets[DualModeMath.SmoothToSliderIdx(plan.StepDownTime, plan.StepDownUnit)];
                            modeDesc = string.Format("{0} · 加速 {1} / 减速 {2}",
                                plan.EqEnabled ? "EQ 双模" : "标准模式", upP.ShortDur, dnP.ShortDur);
                        }
                    }
                    Dispatcher.BeginInvoke((Action)delegate
                    {
                        if (freshTel != null) { _telemetry = freshTel; UpdateLiveViews(false); }
                        SetStatus(Mint, "已永久生效 " + fan.Name + "（" + modeDesc + "）",
                            (_usingService ? "后台服务已同步 · " : "") + _backendName + " · NCT6798D (0x" + _chipId.ToString("X4") + ")");
                    });
                }
                catch (Exception ex)
                {
                    Dispatcher.BeginInvoke((Action)delegate { SetStatus(ErrRed, "写入 " + fan.Name + " 失败", ex.Message); });
                }
            });
        }

        void RequestReadAllSnapshots()
        {
            if (_isPreview)
            {
                SetStatus(Orange, "预览模式无法读取主板寄存器", "请以管理员身份正常运行");
                return;
            }
            SetStatus(Orange, "正在读取主板寄存器...", "单次突发读取全部 7 路风扇曲线与加减速参数");
            EnqueueHw((drv, rgb, pipe) =>
            {
                if (pipe == null && drv == null)
                {
                    Dispatcher.BeginInvoke((Action)delegate { SetStatus(ErrRed, "风扇硬件未连接", "请确认已安装 PawnIO 并以管理员运行"); });
                    return;
                }
                try
                {
                    var snaps = pipe != null ? pipe.ReadAllFans() : drv.ReadAllFanSnapshots();

                    Dispatcher.BeginInvoke((Action)delegate
                    {
                        foreach (var s in snaps)
                        {
                            var prof = _config.Fans[s.FanId];
                            UiCurvePoint[] uiPts; FanControlMode mode; ushort fixedR;
                            DualModeMath.MergeHardwareCurvesToUi(s.PwmCurve, s.DcCurve, s.EqEnabled, prof.Calibration, out uiPts, out mode, out fixedR);
                            prof.SmartPoints = uiPts;
                            prof.Mode = mode;
                            if (mode == FanControlMode.Fixed) prof.FixedRpm = fixedR;
                            prof.EqEnabled = s.EqEnabled;
                            byte nut, nuu, ndt, ndu;
                            DualModeMath.NormalizeLegacySmooth(s.StepUpTime, s.StepUpUnit, out nut, out nuu);
                            DualModeMath.NormalizeLegacySmooth(s.StepDownTime, s.StepDownUnit, out ndt, out ndu);
                            prof.StepUpTime = nut; prof.StepUpUnit = nuu;
                            prof.StepDownTime = ndt; prof.StepDownUnit = ndu;
                            prof.T1DelayTime = s.T1DelayTime;
                            if (s.TempSources != null && s.TempSources.Length > 0) prof.TempSources = s.TempSources;
                            _fanUndo[s.FanId].Clear();
                            _fanCommitted[s.FanId] = prof.Clone();
                        }
                        try { _config.Save(); } catch { }
                        SyncControlsFromProfile();
                        SetStatus(Mint, "已从主板硬件同步全部风扇曲线与参数", _backendName + " · NCT6798D (0x" + _chipId.ToString("X4") + ")");
                    });
                }
                catch (Exception ex)
                {
                    Dispatcher.BeginInvoke((Action)delegate { SetStatus(ErrRed, "读取硬件失败", ex.Message); });
                }
            });
        }

        // =========================================================================
        // RGB Actions
        // =========================================================================

        void SelectRgbZone(int idx)
        {
            if (idx < 0 || idx > 6) return;
            _config.Rgb.SelectedZone = idx;
            if (idx == 0) _config.Rgb.SyncAll = true;
            else if (_config.Rgb.SyncAll)
            {
                // Switching to a specific zone keeps SyncAll visually clear: turn SyncAll off when editing individually,
                // copying Global into Zones if user hasn't customized yet? Better: let user see individual zone immediately!
                _config.Rgb.SyncAll = false;
            }
            SyncRgbControls();
        }

        void ToggleRgbSyncAll()
        {
            _config.Rgb.SyncAll = !_config.Rgb.SyncAll;
            if (_config.Rgb.SyncAll)
            {
                _config.Rgb.SelectedZone = 0;
            }
            else if (_config.Rgb.SelectedZone == 0)
            {
                _config.Rgb.SelectedZone = (int)RgbZoneId.Mainboard;
                for (int i = 1; i <= 6; i++)
                {
                    int keepLeds = _config.Rgb.Zones[i].ArgbLedCount;
                    bool keepSync = _config.Rgb.Zones[i].GpuExternalSync;
                    _config.Rgb.Zones[i] = _config.Rgb.Global.Clone();
                    _config.Rgb.Zones[i].ArgbLedCount = keepLeds;
                    _config.Rgb.Zones[i].GpuExternalSync = keepSync;
                }
            }
            SyncRgbControls();
            CommitRgbConfig(true);
        }

        void ToggleGpuExternalSync()
        {
            var g = _config.Rgb.Zones[(int)RgbZoneId.Gpu];
            g.GpuExternalSync = !g.GpuExternalSync;
            SyncRgbControls();
            CommitRgbConfig(true);
        }

        void SelectRgbMode(RgbMode mode)
        {
            ActiveRgbProfile.Mode = mode;
            if (_config.Rgb.SyncAll)
            {
                for (int i = 1; i <= 6; i++) _config.Rgb.Zones[i].Mode = mode;
            }
            SyncRgbControls();
            CommitRgbConfig(true);
        }

        void SetRgbDirection(bool reverse)
        {
            ActiveRgbProfile.ReverseDirection = reverse;
            if (_config.Rgb.SyncAll)
                for (int i = 1; i <= 6; i++) _config.Rgb.Zones[i].ReverseDirection = reverse;
            SyncRgbControls();
            CommitRgbConfig(true);
        }

        void OnColorPicked(RgbColor color, bool commit)
        {
            var p = ActiveRgbProfile;
            p.Color = color;
            // If user picks a color while Off or non-color mode, auto-switch to Static so color responds immediately!
            if (p.Mode == RgbMode.Off) p.Mode = RgbMode.Static;
            if (_config.Rgb.SyncAll)
            {
                for (int i = 1; i <= 6; i++)
                {
                    _config.Rgb.Zones[i].Color = color;
                    if (_config.Rgb.Zones[i].Mode == RgbMode.Off) _config.Rgb.Zones[i].Mode = RgbMode.Static;
                }
            }
            _syncingUi = true;
            _hexBox.Text = color.ToHex();
            _hexColorDot.Background = new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B));
            _syncingUi = false;
            UpdateRgbPreviewAndZoneDots();
            if (commit) CommitRgbConfig(true);
        }

        void ApplySwatchColor(RgbColor color)
        {
            double h, s, v;
            color.ToHsv(out h, out s, out v);
            _hueBar.Hue = h;
            _colorPad.SetHsv(h, s, v);
            var p = ActiveRgbProfile;
            if (!RgbCatalog.GetMeta(p.Mode).UsesColor)
            {
                p.Mode = RgbMode.Static;
                if (_config.Rgb.SyncAll)
                    for (int i = 1; i <= 6; i++) _config.Rgb.Zones[i].Mode = RgbMode.Static;
            }
            OnColorPicked(color, true);
            SyncRgbControls();
        }

        void TryCommitHexInput()
        {
            if (_syncingUi) return;
            RgbColor parsed;
            if (RgbColor.TryParseHex(_hexBox.Text, out parsed))
                ApplySwatchColor(parsed);
            else
                _hexBox.Text = ActiveRgbProfile.Color.ToHex();
        }

        void ApplyRgbSlider(int which, bool commit)
        {
            int val = Math.Max(0, Math.Min(100, (int)Math.Round(_rgbSliders[which].Value)));
            if (which == 0)
            {
                ActiveRgbProfile.Brightness = val;
                if (_config.Rgb.SyncAll)
                    for (int i = 1; i <= 6; i++) _config.Rgb.Zones[i].Brightness = val;
            }
            else
            {
                ActiveRgbProfile.Speed = val;
                if (_config.Rgb.SyncAll)
                    for (int i = 1; i <= 6; i++) _config.Rgb.Zones[i].Speed = val;
            }
            UpdateRgbSliderBadges();
            UpdateRgbPreviewAndZoneDots();
            if (commit) CommitRgbConfig(true);
        }

        void QuickAllLightsOff()
        {
            _config.Rgb.SyncAll = true;
            _config.Rgb.SelectedZone = 0;
            _config.Rgb.Global.Mode = RgbMode.Off;
            for (int i = 1; i <= 6; i++) _config.Rgb.Zones[i].Mode = RgbMode.Off;
            SyncRgbControls();
            CommitRgbConfig(true);
        }

        void ResetRgbConfig()
        {
            bool keepGpuSync = _config.Rgb.Zones[(int)RgbZoneId.Gpu].GpuExternalSync;
            _config.Rgb = new RgbConfig();
            _config.Rgb.Zones[(int)RgbZoneId.Gpu].GpuExternalSync = keepGpuSync;
            SyncRgbControls();
            CommitRgbConfig(true);
        }

        void CommitRgbConfig(bool commitFlash) { CommitRgbConfigInternal(commitFlash, true); }

        bool _biosLedPending;
        int _biosLedTarget = -1;

        void EnableBiosLed()
        {
            int current = _rgbInv.AuraBiosLed;
            int target = current == AsusBiosLed.Stealth ? AsusBiosLed.AuraOnly : AsusBiosLed.AllOn;
            var answer = MessageBox.Show(
                "BIOS 的 LED lighting「When system is in working state」当前为 " + AsusBiosLed.Name(current) +
                "，主板灯和 ARGB 接口被断电。\n\n将改为 " + AsusBiosLed.Name(target) +
                "（与奥创的 RGB LED S0 Switch 相同，只改这一项），重启电脑后生效。\n\n继续吗？",
                "开启主板灯", MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (answer != MessageBoxResult.OK) return;
            EnqueueHw((drv, rgb, pipe) =>
            {
                try
                {
                    int res = pipe != null ? pipe.EnableBiosLed() : AsusBiosLed.EnableRgb();
                    Dispatcher.BeginInvoke((Action)delegate
                    {
                        _biosLedTarget = res;
                        _biosLedPending = true;
                        SyncRgbControls();
                        SetStatus(Mint, "已开启 BIOS 主板灯（" + AsusBiosLed.Name(_biosLedTarget) + "）", "重启电脑后主板灯与 ARGB 接口恢复供电");
                    });
                }
                catch (Exception ex)
                {
                    Dispatcher.BeginInvoke((Action)delegate
                    {
                        SetStatus(ErrRed, "修改 BIOS 灯光设置失败", ex.Message + " · 可进 BIOS：Advanced → Onboard Devices Configuration → LED lighting 手动修改");
                    });
                }
            });
        }

        void CommitRgbConfigInternal(bool commitFlash, bool recordUndo, bool auraOnly = false)
        {
            if (recordUndo && _rgbCommitted != null && !_rgbCommitted.SameAs(_config.Rgb))
            {
                _rgbUndo.Push(_rgbCommitted.Clone());
                TrimStack(_rgbUndo, 25);
            }
            _rgbCommitted = _config.Rgb.Clone();

            var rgbCopy = _config.Rgb.Clone();
            int curTemp = _telemetry.TempsC[0] ?? 42;

            if (_forcePreview)
            {
                try { _config.Save(); } catch { }
                SetStatus(Mint, "预览模式：已保存灯效配置到 tinyfan.json", _rgbInv.SummaryText());
                return;
            }

            AppConfig cfgCopy = null;
            if (_usingService)
            {
                bool mig;
                cfgCopy = AppConfig.Deserialize(_config.Serialize(), out mig);
            }
            else
            {
                try { _config.Save(); } catch { }
            }

            int gen = Interlocked.Increment(ref _rgbJobGen);
            SetStatus(Orange, "正在写入并永久保存灯效...", _rgbInv.SummaryText());
            EnqueueHw((drv, rgb, pipe) =>
            {
                if (!auraOnly && gen != Volatile.Read(ref _rgbJobGen)) return;
                if (pipe == null && (rgb == null || rgb.Inventory.ConnectedDeviceCount == 0))
                {
                    Dispatcher.BeginInvoke((Action)delegate
                    {
                        SetStatus(Orange, "配置已保存，但未检测到在线灯效设备", "请检查主板 Aura HID、PawnIO SMBus 或显卡连接");
                    });
                    return;
                }
                try
                {
                    string summary, auraError;
                    bool direct, animation;
                    if (pipe != null)
                    {
                        var r = pipe.ApplyRgb(cfgCopy ?? _config, commitFlash, auraOnly);
                        summary = r.Summary;
                        auraError = r.AuraError;
                        direct = r.Direct;
                        animation = r.Animate;
                    }
                    else
                    {
                        summary = rgb.ApplyConfig(rgbCopy, curTemp, commitFlash, auraOnly);
                        _lastCpuTempPushed = curTemp;
                        if (!auraOnly) _appliedRgb = rgbCopy;
                        auraError = rgb.AuraError;
                        direct = rgb.HasDirectAura;
                        animation = rgb.AnimateAura;
                    }
                    string modeName = auraOnly ? "主板与 ARGB" : RgbCatalog.GetMeta(rgbCopy.SyncAll ? rgbCopy.Global.Mode : rgbCopy.Zones[rgbCopy.SelectedZone].Mode).Name;
                    Dispatcher.BeginInvoke((Action)delegate
                    {
                        if (auraError != null)
                        {
                            SetStatus(Orange, auraError, "本次已写入设备 · " + summary);
                            return;
                        }
                        bool liveMode = animation || rgbCopy.NeedsLiveSoftwareTick();
                        SetStatus(Mint,
                            string.Format("已永久生效「{0}」→ {1}", modeName, summary),
                            liveMode
                                ? (_usingService ? "后台服务持续驱动动态灯效，关闭窗口后依然生效" : "动态/随温灯效需安装后台服务或保持托盘运行")
                                : direct
                                ? (_usingService ? "主板逐灯直控已同步，后台服务开机自动恢复" : "已发送主板直控颜色并保存配置")
                                : (_usingService ? "已写入硬件闪存与配置 · 后台服务持续守护" : "已写入硬件闪存与配置，关机/重启后继续保持"));
                    });
                }
                catch (Exception ex)
                {
                    Dispatcher.BeginInvoke((Action)delegate { SetStatus(ErrRed, "写入灯效失败", ex.Message); });
                }
            });
        }

        // =========================================================================
        // Undo & Windows Background Service Controls
        // =========================================================================

        void UndoCurrentTab()
        {
            if (_activeTab == 0)
            {
                var st = _fanUndo[_selectedFan];
                if (st.Count == 0) return;
                _config.Fans[_selectedFan] = st.Pop();
                _activePreset = -1;
                SyncControlsFromProfile();
                CommitSelectedFanInternal(false);
            }
            else
            {
                if (_rgbUndo.Count == 0) return;
                _config.Rgb = _rgbUndo.Pop();
                SyncRgbControls();
                CommitRgbConfigInternal(true, false);
            }
        }

        void ToggleWindowsService()
        {
            if (_serviceBusy) return;
            if (_forcePreview)
            {
                SetStatus(Orange, "预览模式无法安装 Windows 服务", "请以管理员身份正常运行 TinyFan.exe");
                return;
            }

            ServiceInstallState curState = ServiceManager.QueryState();
            _serviceState = curState;

            bool doInstall = false, doStart = false, doUninstall = false;
            if (curState == ServiceInstallState.NotInstalled)
            {
                doInstall = true;
            }
            else if (curState == ServiceInstallState.Running)
            {
                var ans = MessageBox.Show(
                    "TinyFan Windows 后台服务正在运行（开机自动生效、休眠唤醒自动恢复、打开窗口秒连）。\n\n确定要停止并卸载后台服务吗？",
                    "卸载后台服务", MessageBoxButton.OKCancel, MessageBoxImage.Question);
                if (ans != MessageBoxResult.OK) return;
                doUninstall = true;
            }
            else
            {
                var ans = MessageBox.Show(
                    "TinyFan 后台服务已安装但当前未运行。\n\n· 点「是」立即启动服务并切换为秒连模式\n· 点「否」彻底卸载该服务\n· 点「取消」不做更改",
                    "管理后台服务", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (ans == MessageBoxResult.Yes) doStart = true;
                else if (ans == MessageBoxResult.No) doUninstall = true;
                else return;
            }

            try { _config.Save(); } catch { }

            _serviceBusy = true;
            SyncServiceButton();
            SetStatus(Orange,
                doInstall ? "正在安装并启动 TinyFan 后台服务..." : doStart ? "正在启动 TinyFan 后台服务..." : "正在停止并卸载后台服务...",
                "正在平滑切换硬件连接，请稍候...");

            string exePath = Process.GetCurrentProcess().MainModule.FileName;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                string err = null;
                try
                {
                    // Release local direct handles (or existing pipe) BEFORE starting/stopping service
                    StopHardwareWorkerSync();
                    if (doInstall) ServiceManager.InstallAndStart(exePath);
                    else if (doStart) ServiceManager.StartExisting();
                    else if (doUninstall) ServiceManager.StopAndUninstall();
                }
                catch (Exception ex) { err = ex.Message; }

                ServiceInstallState newState = ServiceManager.QueryState();
                Dispatcher.BeginInvoke((Action)delegate
                {
                    _serviceBusy = false;
                    _usingService = false;
                    _hwInitDone = false;
                    _serviceState = newState;
                    SyncServiceButton();
                    SyncTrayVisibility();
                    if (!_closing) StartHardwareWorker();
                    if (err != null)
                        SetStatus(ErrRed, "操作后台服务失败", err);
                    else if (doInstall || doStart)
                        SetStatus(Mint, "已启动 TinyFan 后台服务（开机自动生效）", "服务名: " + ServiceManager.ServiceName + " · 正在秒连后台硬件...");
                    else
                        SetStatus(Mint, "已停止并卸载后台服务", "已切回本地直连模式");
                });
            });
        }

        static void TrimStack<T>(Stack<T> st, int max)
        {
            if (st.Count <= max) return;
            var keep = st.Take(max).Reverse().ToArray();
            st.Clear();
            foreach (var x in keep) st.Push(x);
        }

        // =========================================================================
        // UI Synchronization
        // =========================================================================

        void SyncControlsFromProfile()
        {
            _syncingUi = true;
            try
            {
                var prof = CurrentProfile;
                var fan = CurrentFan;

                for (int i = 0; i < BoardZ690A.Fans.Length; i++)
                {
                    bool sel = i == _selectedFan;
                    _fanCards[i].Background = C(sel ? Tint : "#131926");
                    _fanCards[i].BorderBrush = C(sel ? Blue : Line);
                    _fanNameTexts[i].Foreground = C(sel ? "#FFFFFF" : Ink);
                    _fanNameTexts[i].FontWeight = sel ? FontWeights.SemiBold : FontWeights.Normal;
                    bool hasEq = BoardZ690A.Fans[i].EqSupported && _config.Fans[i].EqEnabled && _config.Fans[i].Calibration.IsDualModeReady();
                    Show(_fanEqTags[i], hasEq);
                }

                _chartTitle.Text = fan.Name;
                _curve.Profile = prof;
                _curve.SelectedPoint = _selectedPoint;

                bool isFixed = prof.Mode == FanControlMode.Fixed;
                ApplyBtnStyle(_modeBtns[0], isFixed ? 0 : 2);
                ApplyBtnStyle(_modeBtns[1], isFixed ? 2 : 0);
                Show(_smartPanel, !isFixed);
                Show(_fixedPanel, isFixed);
                _panelHint.Text = isFixed
                    ? "固定转速模式实时生效（自动关闭步进限速）；落入 EQ 区间自动切换 DC 降压静音。"
                    : "拖动左侧曲线节点或调节滑块，松手即刻写入主板；支持 EQ 极安静双模与 10Hz 流畅调速。";

                bool canEq = fan.EqSupported && prof.Calibration.IsDualModeReady();
                _eqSwitchBtn.IsEnabled = canEq;
                bool eqOn = canEq && prof.EqEnabled;
                _eqSwitchBtn.Content = MakeTogglePill(eqOn);

                ushort eqLo, eqHi;
                if (eqOn && prof.Calibration.TryExtremeQuietBand(out eqLo, out eqHi))
                {
                    _eqSubLabel.Text = string.Format("PWM 锁定 {0}% + DC 降压 {1}–{2} RPM", prof.Calibration.EffectiveDuty, eqLo, eqHi);
                    _eqLegend.Text = string.Format("EQ 双模  {0}–{1} RPM", eqLo, eqHi);
                }
                else
                {
                    _eqSubLabel.Text = !fan.EqSupported ? "该接口硬件不支持双模" : !prof.Calibration.Calibrated ? "当前通道未校准" : "已关闭（标准 PWM 曲线）";
                    _eqLegend.Text = "";
                }

                _smoothSliders[0].Value = DualModeMath.SmoothToSliderIdx(prof.StepUpTime, prof.StepUpUnit);
                _smoothSliders[1].Value = DualModeMath.SmoothToSliderIdx(prof.StepDownTime, prof.StepDownUnit);
                UpdateSmoothBadges();

                SyncPointSteppers();
                SyncFixedControls();
                UpdatePresetButtons();
                UpdateChartReadout();
                _curve.InvalidateVisual();
            }
            finally { _syncingUi = false; }
        }

        void SyncRgbControls()
        {
            _syncingUi = true;
            try
            {
                var rgb = _config.Rgb;
                var active = ActiveRgbProfile;
                var meta = RgbCatalog.GetMeta(active.Mode);
                var inv = _rgbInv;

                // Top 4 RGB hardware cards
                _auraDirectBtn.IsEnabled = inv.HasAura;
                _auraDirectBtn.Content = rgb.AuraDirect ? "直控已开" : "软件直控";
                ApplyBtnStyle(_auraDirectBtn, rgb.AuraDirect ? 2 : 3);
                bool biosLedOff = inv.AuraBiosLed == AsusBiosLed.Stealth || inv.AuraBiosLed == AsusBiosLed.AuraOff;
                _auraBiosBtn.Visibility = biosLedOff && !_biosLedPending ? Visibility.Visible : Visibility.Collapsed;
                _auraDirectBtn.Visibility = _auraBiosBtn.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
                _rgbStatMain[0].Text = _biosLedPending ? "重启后生效" : biosLedOff ? "BIOS 已关灯" : inv.HasAura ? "已连接" : "未检测到";
                _rgbStatMain[0].ToolTip = biosLedOff
                    ? "BIOS 的 LED lighting 工作状态为 " + AsusBiosLed.Name(inv.AuraBiosLed) + "，主板灯和 ARGB 接口不供电。点「开启主板灯」后重启电脑。"
                    : "已连接表示 USB 通信正常，软件无法检测灯珠是否实际发光。";
                _rgbStatMain[0].Foreground = C(biosLedOff || _biosLedPending ? Orange : inv.HasAura ? Ink : Muted);
                _rgbStatSub[0].Text = _biosLedPending ? "BIOS LED lighting 已改为 " + AsusBiosLed.Name(_biosLedTarget)
                    : biosLedOff ? "BIOS LED lighting · " + AsusBiosLed.Name(inv.AuraBiosLed)
                    : inv.HasAura
                    ? string.Format("{0} · {1} 路 ARGB", inv.AuraFirmware, inv.AuraArgbCount)
                    : "USB HID 0B05:19AF";

                _rgbStatMain[1].Text = inv.HasDram ? string.Format("{0} 根 · {1} 灯", inv.DramStickCount, inv.DramTotalLeds) : "未检测到";
                _rgbStatMain[1].Foreground = C(inv.HasDram ? Ink : Muted);
                _rgbStatSub[1].Text = inv.HasDram ? "ENE SMBus · PawnIO 直通" : "需管理员权限 + PawnIO SMBus";

                _rgbStatMain[2].Text = inv.HasGpu ? inv.GpuName.Replace("影驰 ", "") : "未检测到";
                _rgbStatMain[2].Foreground = C(inv.HasGpu ? Ink : Muted);
                _rgbStatSub[2].Text = inv.HasGpu
                    ? string.Format("I2C 0x{0:X2} · {1}", inv.GpuAddr, rgb.Zones[(int)RgbZoneId.Gpu].GpuExternalSync ? "主板 5V 同步线" : "独立直控")
                    : "NvAPI I2C";

                string colorSummary = active.Mode == RgbMode.Off ? "已关灯"
                    : active.Mode == RgbMode.CpuTemp ? ("CPU " + (_telemetry.TempsC[0] ?? 41) + "°C")
                    : meta.UsesColor ? active.Color.ToHex()
                    : "多色光谱";
                _rgbStatMain[3].Text = meta.Name;
                _rgbStatMain[3].Foreground = C(active.Mode == RgbMode.Off ? Sub : Ink);
                _rgbStatSub[3].Text = string.Format("{0} · 亮度 {1}% · {2}",
                    colorSummary, active.Brightness, rgb.SyncAll ? "全设备同步" : "分区独立");

                // Zone list cards
                string[] zoneTitles = { "全部同步灯效", "主板板载与 12V RGB", "5V ARGB 接口 1", "5V ARGB 接口 2", "5V ARGB 接口 3", "芝奇皇家戟 DDR4 内存", inv.HasGpu ? inv.GpuName : "影驰 RTX 4080 SUPER" };
                for (int i = 0; i < 7; i++)
                {
                    bool sel = rgb.SyncAll ? (i == 0) : (rgb.SelectedZone == i);
                    bool online = i == 0 ? inv.ConnectedDeviceCount > 0
                        : i <= 4 ? inv.HasAura
                        : i == 5 ? inv.HasDram
                        : inv.HasGpu;
                    _zoneCards[i].Background = C(sel ? Tint : "#131926");
                    _zoneCards[i].BorderBrush = C(sel ? Blue : Line);
                    _zoneNameTexts[i].Foreground = C(sel ? "#FFFFFF" : online ? Ink : Muted);
                    _zoneNameTexts[i].FontWeight = sel ? FontWeights.SemiBold : FontWeights.Normal;
                    if (i == 5) _zoneBadgeTexts[i].Text = inv.HasDram ? ("×" + inv.DramStickCount) : "离线";
                    if (i == 6) _zoneBadgeTexts[i].Text = !inv.HasGpu ? "离线" : (rgb.Zones[6].GpuExternalSync ? "同步线" : "直控");
                }

                int titleIdx = rgb.SyncAll ? 0 : rgb.SelectedZone;
                _rgbZoneTitle.Text = zoneTitles[titleIdx];

                // HSV picker & HEX
                double h, s, v;
                active.Color.ToHsv(out h, out s, out v);
                _hueBar.Hue = h;
                _colorPad.SetHsv(h, s, v);
                _hexBox.Text = active.Color.ToHex();
                _hexColorDot.Background = new SolidColorBrush(Color.FromRgb(active.Color.R, active.Color.G, active.Color.B));

                bool colorEnabled = meta.UsesColor;
                _colorPad.IsEnabled = colorEnabled;
                _colorPad.Opacity = colorEnabled ? 1.0 : 0.35;
                _hueBar.IsEnabled = colorEnabled;
                _hueBar.Opacity = colorEnabled ? 1.0 : 0.35;
                _hexBox.IsEnabled = colorEnabled;

                // Sliders
                _rgbSliders[0].Value = active.Brightness;
                _rgbSliders[1].Value = active.Speed;
                UpdateRgbSliderBadges();

                // Right panel controls
                _syncSwitchBtn.Content = MakeTogglePill(rgb.SyncAll);
                _syncSubLabel.Text = rgb.SyncAll ? "已开启 · 全机灯区统一联动" : "已关闭 · 左侧选择单个灯区独立调节";

                for (int i = 0; i < RgbCatalog.Modes.Length; i++)
                    ApplyBtnStyle(_rgbModeBtns[i], RgbCatalog.Modes[i].Mode == active.Mode ? 2 : 0);

                Show(_dirRow, meta.UsesDirection);
                ApplyBtnStyle(_dirBtns[0], !active.ReverseDirection ? 2 : 0);
                ApplyBtnStyle(_dirBtns[1], active.ReverseDirection ? 2 : 0);

                bool isArgbZone = !rgb.SyncAll && rgb.SelectedZone >= (int)RgbZoneId.Argb1 && rgb.SelectedZone <= (int)RgbZoneId.Argb3;
                Show(_argbRow, isArgbZone);
                if (isArgbZone) _argbLedStep.SetSilent(rgb.Zones[rgb.SelectedZone].ArgbLedCount);

                bool isGpuZone = !rgb.SyncAll && rgb.SelectedZone == (int)RgbZoneId.Gpu;
                bool gpuExtSync = isGpuZone && rgb.Zones[(int)RgbZoneId.Gpu].GpuExternalSync;
                Show(_gpuSyncRow, isGpuZone);
                if (isGpuZone) _gpuSyncSwitchBtn.Content = MakeTogglePill(gpuExtSync);

                _rgbHint.Text = gpuExtSync
                    ? "当前显卡由主板 5V ARGB 同步线接管；关闭上方开关即可切换为显卡独立 I2C 控灯。"
                    : rgb.AuraDirect && (rgb.SyncAll || rgb.SelectedZone <= 4) && active.Mode != RgbMode.Off
                    ? "主板与 ARGB 由软件直控，动画需要保持 TinyFan 运行。关闭直控可使用主板硬件灯效。"
                    : meta.Desc;
                UpdateRgbPreviewAndZoneDots();
            }
            finally { _syncingUi = false; }
        }

        void UpdateRgbSliderBadges()
        {
            var active = ActiveRgbProfile;
            var meta = RgbCatalog.GetMeta(active.Mode);
            bool brightOn = active.Mode != RgbMode.Off;
            _rgbSliders[0].IsEnabled = brightOn;
            _rgbSliders[0].Opacity = brightOn ? 1.0 : 0.35;
            _rgbSliderBadges[0].Text = brightOn ? (active.Brightness + "%") : "已关闭";
            _rgbSliderBadges[0].Foreground = C(brightOn ? Mint : Muted);

            _rgbSliders[1].IsEnabled = meta.UsesSpeed;
            _rgbSliders[1].Opacity = meta.UsesSpeed ? 1.0 : 0.35;
            _rgbSliderBadges[1].Text = meta.UsesSpeed ? (active.Speed + "%") : "不适用";
            _rgbSliderBadges[1].Foreground = C(meta.UsesSpeed ? Blue : Muted);
        }

        void UpdateRgbPreviewAndZoneDots()
        {
            var active = ActiveRgbProfile;
            var meta = RgbCatalog.GetMeta(active.Mode);
            int temp = _telemetry.TempsC[0] ?? 41;
            string badgeMid = active.Mode == RgbMode.CpuTemp ? ("CPU " + temp + "°C")
                : meta.UsesColor ? active.Color.ToHex()
                : "多色光谱";
            _rgbZoneBadge.Text = active.Mode == RgbMode.Off
                ? "已关灯"
                : string.Format("{0} · {1} · 亮度 {2}%", meta.Name, badgeMid, active.Brightness);

            _rgbPreview.Profile = active;
            _rgbPreview.CpuTempC = temp;
            _rgbPreview.TimeSec = _animClock.Elapsed.TotalSeconds;
            _rgbPreview.Dimmed = active.Mode == RgbMode.Off;
            _rgbPreview.InvalidateVisual();

            for (int i = 0; i < 7; i++)
            {
                var p = _config.Rgb.EffectiveFor((RgbZoneId)i);
                if (p.Mode == RgbMode.Off || p.Brightness <= 0)
                    _zoneDots[i].Fill = C("#374359");
                else if (p.Mode == RgbMode.Rainbow || p.Mode == RgbMode.SpectrumCycle)
                    _zoneDots[i].Fill = C(Mint);
                else if (p.Mode == RgbMode.CpuTemp)
                {
                    var tc = RgbCatalog.ColorForCpuTemp(temp, 100);
                    _zoneDots[i].Fill = new SolidColorBrush(Color.FromRgb(tc.R, tc.G, tc.B));
                }
                else
                    _zoneDots[i].Fill = new SolidColorBrush(Color.FromRgb(p.Color.R, p.Color.G, p.Color.B));
            }

            // Highlight matching swatch
            for (int i = 0; i < RgbCatalog.Swatches.Length; i++)
            {
                var sc = RgbCatalog.Swatches[i].Color;
                bool match = meta.UsesColor && sc.R == active.Color.R && sc.G == active.Color.G && sc.B == active.Color.B;
                _swatchBorders[i].BorderBrush = C(match ? "#FFFFFF" : "#2E3A50");
            }
        }

        void UpdateSmoothBadges()
        {
            var prof = CurrentProfile;
            bool isFixed = prof.Mode == FanControlMode.Fixed;
            for (int i = 0; i < 2; i++)
            {
                int idx = Math.Max(0, Math.Min(DualModeMath.SmoothPresets.Length - 1, (int)Math.Round(_smoothSliders[i].Value)));
                var p = DualModeMath.SmoothPresets[idx];
                _smoothBadges[i].Text = isFixed ? "固定立即" : (p.Label + " " + p.ShortDur);
                _smoothBadges[i].Foreground = C(isFixed ? Muted : idx == 0 ? Mint : Blue);
                _smoothSliders[i].IsEnabled = !isFixed;
                _smoothSliders[i].Opacity = isFixed ? 0.35 : 1.0;
                _smoothSliders[i].ToolTip = isFixed
                    ? "固定转速模式已自动关闭步进限速（立即响应）；切回智能曲线后此参数生效。"
                    : string.Format("{0} ({1}): {2}\n硬件寄存器: StepTime={3}, StepUnit={4}", p.Label, p.ShortDur, p.Desc, p.Time, p.Unit);
            }
        }

        void SyncPointSteppers()
        {
            bool prev = _syncingUi;
            _syncingUi = true;
            try
            {
                var prof = CurrentProfile;
                for (int i = 0; i < 4; i++) ApplyBtnStyle(_pointBtns[i], i == _selectedPoint ? 2 : 0);
                var pt = prof.SmartPoints[_selectedPoint];
                _ptTempStep.Min = 10 + _selectedPoint;
                _ptTempStep.Max = 100 - (3 - _selectedPoint);
                _ptTempStep.SetSilent(pt.TempC);
                _ptRpmStep.Min = prof.MinAllowedRpm();
                _ptRpmStep.Max = prof.MaxFanRpm();
                _ptRpmStep.SetSilent(pt.Rpm);
            }
            finally { _syncingUi = prev; }
        }

        void SyncFixedControls()
        {
            bool prev = _syncingUi;
            _syncingUi = true;
            try
            {
                var prof = CurrentProfile;
                int lo = prof.MinAllowedRpm();
                int hi = Math.Max(lo + 100, (int)prof.MaxFanRpm());
                _fixedRpmStep.Min = lo; _fixedRpmStep.Max = hi;
                _fixedRpmStep.SetSilent(prof.FixedRpm);
                _fixedRpmSlider.Minimum = lo; _fixedRpmSlider.Maximum = hi;
                _fixedRpmSlider.Value = Math.Max(lo, Math.Min(hi, (int)prof.FixedRpm));
            }
            finally { _syncingUi = prev; }
        }

        void UpdatePresetButtons()
        {
            for (int i = 0; i < 4; i++) ApplyBtnStyle(_presetBtns[i], i == _activePreset ? 2 : 0);
        }

        void UpdateChartReadout()
        {
            ushort rpm = _telemetry.FanRpms[_selectedFan];
            byte duty = _telemetry.FanDuties[_selectedFan];
            int pct = (duty * 100 + 127) / 255;
            _chartLive.Text = rpm > 0 ? string.Format("当前 {0} RPM ({1}%)", rpm, pct) : "当前 — RPM";

            int? liveTemp = _telemetry.TempsC[0];
            ushort target = CurrentProfile.Mode == FanControlMode.Fixed
                ? CurrentProfile.FixedRpm
                : (liveTemp.HasValue ? DualModeMath.EvalCurveRpm(CurrentProfile.SmartPoints, liveTemp.Value) : CurrentProfile.SmartPoints[0].Rpm);

            _chartTarget.Text = (rpm > 0 && Math.Abs(target - rpm) >= 25) ? ("→ 目标 " + target + " RPM") : "";
        }

        void SetStatus(string dotHex, string main, string sub)
        {
            _statusDot.Foreground = C(dotHex);
            _statusMain.Text = main;
            _statusMain.Foreground = C(dotHex == ErrRed ? ErrRed : Ink);
            _statusSub.Text = sub;
        }

        // =========================================================================
        // Unified Background Hardware Worker
        // 1) Instant Named-Pipe IPC when TinyFanService is running (<5ms connect!)
        // 2) Fast parallel direct hardware fallback when standalone (read-only start)
        // =========================================================================

        void EnqueueHw(Action<NuvotonDriver, RgbHardwareCoordinator, TinyFanPipeClient> job)
        {
            if (!_closing)
            {
                _hwQueue.Enqueue(job);
                _wakePoll.Set();
            }
        }

        void StartHardwareWorker()
        {
            lock (_workerLifecycleLock)
            {
                if (_hwThread != null && _hwThread.IsAlive) return;
                _workerStop = false;
                _hwQueue = new ConcurrentQueue<Action<NuvotonDriver, RgbHardwareCoordinator, TinyFanPipeClient>>();
                _hwThread = new Thread(HardwareWorkerLoop) { IsBackground = true, Name = "TinyFan-HW" };
                _hwThread.Start();
            }
        }

        void StopHardwareWorkerSync()
        {
            Thread t;
            lock (_workerLifecycleLock)
            {
                _workerStop = true;
                _wakePoll.Set();
                t = _hwThread;
            }
            if (t != null && t.IsAlive && t != Thread.CurrentThread)
            {
                try { t.Join(4000); } catch { }
            }
            lock (_workerLifecycleLock)
            {
                if (_hwThread == t) _hwThread = null;
            }
        }

        void ApplyConnectedUi(bool hasFan, ushort cid, string bname, string fanErr, RgbHardwareInventory inv, LiveTelemetry tel, bool viaService, double connectMs)
        {
            Dispatcher.BeginInvoke((Action)delegate
            {
                _usingService = viaService;
                _hwInitDone = true;
                _isPreview = !hasFan;
                _chipId = cid;
                _backendName = bname;
                _rgbInv = inv ?? new RgbHardwareInventory();
                if (tel != null) _telemetry = tel;
                if (viaService) _serviceState = ServiceInstallState.Running;
                else if (_serviceState == ServiceInstallState.Running) _serviceState = ServiceManager.QueryState();
                SyncServiceButton();
                SyncTrayVisibility();

                string msTag = string.Format(" ({0:0} ms)", connectMs);
                if (hasFan)
                {
                    _boardBadge.Text = string.Format("Z690-A D4 · NCT6798D (0x{0:X4})", cid);
                    SetStatus(Mint,
                        viaService ? "已秒连后台服务" + msTag : "主板风扇与灯效已就绪" + msTag,
                        (viaService ? "后台服务持续运行 · " : "") + _rgbInv.SummaryText());
                }
                else if (_rgbInv.ConnectedDeviceCount > 0)
                {
                    SetStatus(Orange, "灯效硬件已连接 · 风扇控制器未就绪", _rgbInv.SummaryText() + (fanErr != null ? (" | " + fanErr) : ""));
                }
                else
                {
                    SetStatus(ErrRed, "硬件未连接（进入预览模式）", fanErr ?? "请以管理员运行并确认已安装 PawnIO");
                }
                if (tel != null) UpdateLiveViews(false);
                SyncRgbControls();
            });
        }

        void HardwareWorkerLoop()
        {
            var connectSw = Stopwatch.StartNew();

            // 1. Fast path: if TinyFan Windows Service is running, attach via Named Pipe in <5ms!
            TinyFanPipeClient pipe = null;
            if (ServiceManager.QueryState() == ServiceInstallState.Running)
            {
                pipe = TinyFanPipeClient.TryConnect(1200);
                if (pipe != null)
                {
                    try
                    {
                        var hello = pipe.Hello();
                        ApplyConnectedUi(hello.HasFan, hello.ChipId, hello.BackendName, hello.FanError,
                            hello.Inventory, hello.Telemetry, true, connectSw.Elapsed.TotalMilliseconds);
                        RunServicePipeLoop(pipe);
                        return;
                    }
                    catch
                    {
                        try { pipe.Dispose(); } catch { }
                        pipe = null;
                    }
                }
            }

            // 2. Standalone path: connect Fan (PawnIO LpcIO+MSR) and RGB (Aura + BIOS + DRAM + GPU) ALL IN PARALLEL!
            NuvotonDriver fanDrv = null;
            RgbHardwareCoordinator rgbCoord = null;
            string fanErr = null;
            LiveTelemetry firstTel = null;

            Parallel.Invoke(
                () =>
                {
                    try
                    {
                        var hw = PawnIoHardware.Connect();
                        fanDrv = new NuvotonDriver(hw);
                        try
                        {
                            firstTel = fanDrv.ReadLiveTelemetry();
                            ushort cid0 = fanDrv.ChipId;
                            string bname0 = fanDrv.BackendName;
                            // Show live Fan RPM & temps immediately without waiting for RGB!
                            Dispatcher.BeginInvoke((Action)delegate
                            {
                                _usingService = false;
                                _isPreview = false;
                                _chipId = cid0;
                                _backendName = bname0;
                                _telemetry = firstTel;
                                _boardBadge.Text = string.Format("Z690-A D4 · NCT6798D (0x{0:X4})", cid0);
                                UpdateLiveViews(false);
                            });
                        }
                        catch { }
                    }
                    catch (Exception ex) { fanErr = ex.Message; }
                },
                () =>
                {
                    try
                    {
                        rgbCoord = new RgbHardwareCoordinator();
                        rgbCoord.ConnectAll();
                    }
                    catch { }
                }
            );

            var inv = rgbCoord != null ? rgbCoord.Inventory : new RgbHardwareInventory();
            ushort cid = fanDrv != null ? fanDrv.ChipId : (ushort)0;
            string bname = fanDrv != null ? fanDrv.BackendName : "风扇离线";
            ApplyConnectedUi(fanDrv != null, cid, bname, fanErr, inv, firstTel, false, connectSw.Elapsed.TotalMilliseconds);

            try
            {
                var sw = Stopwatch.StartNew();
                var auraTime = Stopwatch.StartNew();
                long nextFrame = 0;
                while (!_closing && !_workerStop)
                {
                    Action<NuvotonDriver, RgbHardwareCoordinator, TinyFanPipeClient> job;
                    bool ranJob = false;
                    while (_hwQueue.TryDequeue(out job))
                    {
                        if (_closing || _workerStop) return;
                        job(fanDrv, rgbCoord, null);
                        ranJob = true;
                    }

                    if (ranJob || sw.ElapsedMilliseconds >= 500)
                    {
                        int? cpuT = null;
                        if (fanDrv != null)
                        {
                            try
                            {
                                var tel = fanDrv.ReadLiveTelemetry();
                                cpuT = tel.TempsC[0];
                                Dispatcher.BeginInvoke((Action)delegate { _telemetry = tel; UpdateLiveViews(false); });
                            }
                            catch { }
                        }

                        if (rgbCoord != null && cpuT.HasValue && cpuT.Value != _lastCpuTempPushed &&
                            (rgbCoord.HasTemperatureAura || (_appliedRgb != null && _appliedRgb.NeedsLiveSoftwareTick())))
                        {
                            try
                            {
                                string previousError = rgbCoord.AuraError;
                                rgbCoord.TickCpuTempLive(_appliedRgb, cpuT.Value);
                                string error = rgbCoord.AuraError;
                                if (error != null && error != previousError)
                                    Dispatcher.BeginInvoke((Action)delegate { SetStatus(ErrRed, "主板随温变色已暂停", error); });
                                _lastCpuTempPushed = cpuT.Value;
                            }
                            catch { }
                        }
                        sw.Restart();
                    }

                    int waitMs = Math.Max(20, 500 - (int)sw.ElapsedMilliseconds);
                    if (rgbCoord != null && rgbCoord.AnimateAura)
                    {
                        if (auraTime.ElapsedMilliseconds >= nextFrame)
                        {
                            nextFrame = auraTime.ElapsedMilliseconds + 40;
                            try { rgbCoord.TickAuraAnimation(auraTime.Elapsed.TotalSeconds); }
                            catch (IOException ex)
                            {
                                Dispatcher.BeginInvoke((Action)delegate { SetStatus(ErrRed, "主板直控已暂停", ex.Message); });
                            }
                        }
                        waitMs = Math.Min(waitMs, Math.Max(1, (int)(nextFrame - auraTime.ElapsedMilliseconds)));
                    }
                    _wakePoll.WaitOne(waitMs);
                }
            }
            finally
            {
                if (fanDrv != null) fanDrv.Dispose();
                if (rgbCoord != null) rgbCoord.Dispose();
            }
        }

        void RunServicePipeLoop(TinyFanPipeClient pipe)
        {
            bool lostConnection = false;
            try
            {
                var sw = Stopwatch.StartNew();
                while (!_closing && !_workerStop)
                {
                    Action<NuvotonDriver, RgbHardwareCoordinator, TinyFanPipeClient> job;
                    while (_hwQueue.TryDequeue(out job))
                    {
                        if (_closing || _workerStop) return;
                        job(null, null, pipe);
                    }

                    if (sw.ElapsedMilliseconds >= 500)
                    {
                        try
                        {
                            string auraErr;
                            var tel = pipe.GetTelemetry(out auraErr);
                            Dispatcher.BeginInvoke((Action)delegate { _telemetry = tel; UpdateLiveViews(false); });
                        }
                        catch
                        {
                            if (!_closing && !_workerStop) lostConnection = true;
                            return;
                        }
                        sw.Restart();
                    }

                    int waitMs = Math.Max(20, 500 - (int)sw.ElapsedMilliseconds);
                    _wakePoll.WaitOne(waitMs);
                }
            }
            finally
            {
                pipe.Dispose();
            }

            if (lostConnection && !_closing && !_workerStop)
            {
                var st = ServiceManager.QueryState();
                Dispatcher.BeginInvoke((Action)delegate
                {
                    _usingService = false;
                    _hwInitDone = false;
                    _serviceState = st;
                    SyncServiceButton();
                    SyncTrayVisibility();
                    SetStatus(Orange, "与后台服务连接断开，正在重连...", "自动检测服务状态或回退至本地直连");
                });
                Thread.Sleep(400);
                if (!_closing && !_workerStop) HardwareWorkerLoop();
            }
        }

        void StartTimers()
        {
            _sysMeter.SampleCpuPercent();
            _uiTick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000) };
            _uiTick.Tick += delegate { UpdateLiveViews(true); };
            _uiTick.Start();
            UpdateLiveViews(true);

            // 30fps preview animation ONLY while Lighting tab is actively visible (0% CPU when hidden/Fan tab!)
            _rgbAnimTick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
            _rgbAnimTick.Tick += delegate
            {
                if (_activeTab == 1 && IsVisible && WindowState != WindowState.Minimized)
                {
                    _rgbPreview.TimeSec = _animClock.Elapsed.TotalSeconds;
                    _rgbPreview.CpuTempC = _telemetry.TempsC[0] ?? 41;
                    _rgbPreview.InvalidateVisual();
                }
            };
            _rgbAnimTick.Start();
        }

        double? _lastCpuPct, _lastRamPct;

        void UpdateLiveViews(bool sampleSystemAndSpark)
        {
            if (sampleSystemAndSpark)
            {
                _lastCpuPct = _sysMeter.SampleCpuPercent();
                _lastRamPct = _sysMeter.SampleRamPercent();
            }

            int? cpuTemp = _telemetry.TempsC[0];
            ushort activeRpm = _telemetry.FanRpms[_selectedFan];
            _metricNames[2].Text = _selectedFan == 0 ? "CPU 风扇" : CurrentFan.Name;

            double?[] vals = new double?[]
            {
                _lastCpuPct,
                cpuTemp.HasValue ? (double?)cpuTemp.Value : null,
                activeRpm > 0 ? (double?)activeRpm : null,
                _lastRamPct
            };

            for (int i = 0; i < 4; i++)
            {
                _metricVals[i].Text = vals[i].HasValue
                    ? vals[i].Value.ToString(i == 0 || i == 3 ? "0.0" : "0", CultureInfo.InvariantCulture)
                    : "—";

                if (sampleSystemAndSpark)
                {
                    var hist = _history[i];
                    if (vals[i].HasValue)
                    {
                        hist.Add(vals[i].Value);
                        if (hist.Count > 40) hist.RemoveAt(0);
                    }
                    else hist.Clear();

                    var pts = new PointCollection();
                    if (hist.Count > 1)
                    {
                        double min = hist.Min(), max = hist.Max();
                        double span = Math.Max(i == 2 ? 150.0 : 6.0, max - min);
                        double mid = (min + max) * 0.5;
                        for (int j = 0; j < hist.Count; j++)
                            pts.Add(new Point(1.0 + 76.0 * j / (hist.Count - 1), 13.0 - ((hist[j] - mid) / span) * 20.0));
                    }
                    _sparklines[i].Points = pts;
                }
            }

            for (int i = 0; i < BoardZ690A.Fans.Length; i++)
            {
                ushort r = _telemetry.FanRpms[i];
                _fanRpmTexts[i].Text = r > 0 ? r.ToString(CultureInfo.InvariantCulture) : "—";
                _fanRpmTexts[i].Foreground = C(r > 0 ? (i == _selectedFan ? Orange : Sub) : Muted);
            }

            _curve.LiveTempC = cpuTemp;
            _curve.LiveRpm = activeRpm > 0 ? (ushort?)activeRpm : null;
            _curve.InvalidateVisual();
            UpdateChartReadout();

            if (_activeTab == 1 && ActiveRgbProfile.Mode == RgbMode.CpuTemp)
                UpdateRgbPreviewAndZoneDots();

            if (_tray != null)
            {
                string tip = string.Format("TinyFan · CPU {0}% · {1}°C · {2} RPM",
                    _metricVals[0].Text, _metricVals[1].Text, _metricVals[2].Text);
                if (tip.Length < 64 && _tray.Text != tip) _tray.Text = tip;
            }
        }

        // =========================================================================
        // System Tray & Lifecycle
        // =========================================================================

        void InitSingleInstanceWake()
        {
            if (_singleWake != null && _wakeReg == null)
            {
                _wakeReg = ThreadPool.RegisterWaitForSingleObject(_singleWake, delegate
                {
                    if (!_closing) Dispatcher.BeginInvoke((Action)RestoreWindow);
                }, null, Timeout.Infinite, false);
            }
        }

        void InitTray()
        {
            try
            {
                _trayIcon = System.Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location);
                _trayMenu = new Forms.ContextMenu();
                _trayMenu.MenuItems.Add("打开 TinyFan", delegate { RestoreWindow(); });
                _trayMenu.MenuItems.Add("一键关闭全部灯效", delegate { QuickAllLightsOff(); });
                _trayMenu.MenuItems.Add("-");
                _trayMenu.MenuItems.Add("退出 TinyFan", delegate { ForceQuit(); });
                _tray = new Forms.NotifyIcon
                {
                    Icon = _trayIcon,
                    Text = "TinyFan · 风扇与灯效控制",
                    ContextMenu = _trayMenu,
                    Visible = !IsServiceManagedMode
                };
                _tray.DoubleClick += delegate { RestoreWindow(); };
            }
            catch { DisposeTray(); }
        }

        void SyncTrayVisibility()
        {
            if (_tray == null) return;
            bool wantTray = !IsServiceManagedMode;
            if (_tray.Visible != wantTray) _tray.Visible = wantTray;
        }

        void RestoreWindow()
        {
            if (_closing) return;
            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
                    SetForegroundWindow(hwnd);
                }
            }
            catch { }
            bool wasTopmost = Topmost;
            Topmost = true;
            Topmost = wasTopmost;
            Activate();
            Focus();
        }

        void ForceQuit() { _quitting = true; Close(); }

        void OnWindowClosing(object sender, CancelEventArgs e)
        {
            if (ShouldHideToTrayOnClose)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            _closing = true;
            _workerStop = true;
            _wakePoll.Set();
            if (_uiTick != null) _uiTick.Stop();
            if (_rgbAnimTick != null) _rgbAnimTick.Stop();
            if (_wakeReg != null) { _wakeReg.Unregister(null); _wakeReg = null; }
            if (_singleWake != null) { try { _singleWake.Close(); } catch { } }
            DisposeTray();
            if (!_usingService) { try { _config.Save(); } catch { } }
        }

        void DisposeTray()
        {
            if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; }
            if (_trayIcon != null) { _trayIcon.Dispose(); _trayIcon = null; }
            if (_trayMenu != null) { _trayMenu.Dispose(); _trayMenu = null; }
        }

        public byte[] RenderSnapshot(int w, int h, double scale, int tabIndex)
        {
            SwitchTab(tabIndex, false);
            _rgbPreview.TimeSec = 1.65; // Deterministic pleasant animation frame
            _root.Width = w;
            _root.Height = h;
            _root.Measure(new Size(w, h));
            _root.Arrange(new Rect(0, 0, w, h));
            _root.UpdateLayout();
            return RenderVisualPng(_root, w, h, scale);
        }

#if RUN_TESTS
        internal void SetTestServiceLifecycle(ServiceInstallState svcState, bool usingService, bool hwInitDone)
        {
            _serviceState = svcState;
            _usingService = usingService;
            _hwInitDone = hwInitDone;
        }

        internal bool EvaluateCloseToTray(bool hasTray)
        {
            return !_quitting && !IsServiceManagedMode && hasTray && _config.CloseToTray;
        }

        internal bool EvaluateMinimizeToTray(bool hasTray)
        {
            return !IsServiceManagedMode && hasTray && _config.MinimizeToTray;
        }

        internal void ApplyDemoShowcaseState(int tabIndex)
        {
            SwitchTab(tabIndex, false);
            _boardBadge.Text = "Z690-A D4 · NCT6798D (0xD42B)";
            _serviceState = ServiceInstallState.Running;
            _usingService = true;
            SyncServiceButton();

            double[] cpuH = { 8.4, 9.1, 11.2, 10.5, 13.8, 12.1, 9.7, 10.4, 14.2, 12.8, 11.5, 12.4, 13.1, 11.8, 10.9, 12.6 };
            double[] tmpH = { 39, 40, 41, 40, 42, 42, 41, 40, 43, 42, 41, 41, 42, 41, 40, 41 };
            double[] rpmH = { 438, 442, 446, 444, 452, 450, 446, 443, 455, 451, 447, 448, 450, 448, 445, 448 };
            double[] ramH = { 31.2, 31.3, 31.4, 31.4, 31.6, 31.5, 31.5, 31.6, 31.8, 31.7, 31.7, 31.8, 31.8, 31.7, 31.8, 31.8 };
            double[][] all = { cpuH, tmpH, rpmH, ramH };
            for (int i = 0; i < 4; i++)
            {
                _history[i].Clear();
                _history[i].AddRange(all[i]);
            }
            _lastCpuPct = cpuH[cpuH.Length - 1];
            _lastRamPct = ramH[ramH.Length - 1];
            UpdateLiveViews(false);

            // Re-render sparklines from populated history
            for (int i = 0; i < 4; i++)
            {
                var hist = _history[i];
                double min = hist.Min(), max = hist.Max();
                double span = Math.Max(i == 2 ? 150.0 : 6.0, max - min);
                double mid = (min + max) * 0.5;
                var pts = new PointCollection();
                for (int j = 0; j < hist.Count; j++)
                    pts.Add(new Point(1.0 + 76.0 * j / (hist.Count - 1), 13.0 - ((hist[j] - mid) / span) * 20.0));
                _sparklines[i].Points = pts;
            }

            if (tabIndex == 0)
                SetStatus(Mint, "已秒连后台服务 (3 ms)", "后台服务持续运行 · 主板 Aura (3路 ARGB) · 内存×4 (32灯) · 影驰 RTX 4080 SUPER");
            else
                SetStatus(Mint, "已永久生效「" + RgbCatalog.GetMeta(ActiveRgbProfile.Mode).Name + "」→ 主板 Aura + 皇家戟×4 + 影驰 RTX 4080 SUPER",
                    "已写入硬件闪存与配置 · 后台服务持续守护");
        }
#endif

        // =========================================================================
        // Entry Point
        // =========================================================================

        [STAThread]
        public static int Main(string[] args)
        {
            try
            {
                // Run Windows Service BEFORE touching WPF/Dispatcher so Session 0 stays ultra-lightweight!
                if (args.Any(a => a == "--service"))
                    return TinyFanWindowsService.RunAsService();

                if (args.Any(a => a == "--install-service"))
                {
                    ServiceManager.InstallAndStart(Process.GetCurrentProcess().MainModule.FileName);
                    Console.WriteLine("Installed and started " + ServiceManager.ServiceName);
                    return 0;
                }
                if (args.Any(a => a == "--uninstall-service"))
                {
                    ServiceManager.StopAndUninstall();
                    Console.WriteLine("Stopped and uninstalled " + ServiceManager.ServiceName);
                    return 0;
                }

                AppContext.SetSwitch("Switch.System.Windows.DoNotScaleForDpiChanges", false);

                bool headlessApply = args.Any(a => a == "--apply");
                bool dumpHw = args.Any(a => a == "--dump");
                bool forcePreview = args.Any(a => a == "--preview");
                bool startInTray = args.Any(a => a == "--tray");
#if RUN_TESTS
                if (args.Any(a => a == "--test"))
                    return SelfTests.RunAll();
#endif

                int diagIdx = Array.IndexOf(args, "--diag");
                if (diagIdx >= 0)
                    return Diagnostics.Run(diagIdx + 1 < args.Length ? args[diagIdx + 1]
                        : System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tinyfan_diag.txt"));

                if (dumpHw)
                {
                    string outPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tinyfan_dump.txt");
                    var sb = new StringBuilder();
                    try
                    {
                        using (var drv = new NuvotonDriver(PawnIoHardware.Connect()))
                            sb.AppendLine(drv.DumpDiagnostics());
                    }
                    catch (Exception ex) { sb.AppendLine("FAN DUMP ERR: " + ex.Message); }

                    try
                    {
                        using (var rgb = new RgbHardwareCoordinator())
                        {
                            var inv = rgb.ConnectAll();
                            sb.AppendLine("=== RGB HARDWARE INVENTORY ===");
                            sb.AppendFormat("Aura USB: {0} ({1}, FW={2}, ARGB={3})\r\n", inv.HasAura, inv.AuraName, inv.AuraFirmware, inv.AuraArgbCount);
                            sb.AppendFormat("ENE DRAM: {0} ({1}, Sticks={2}, LEDs={3})\r\n", inv.HasDram, inv.DramName, inv.DramStickCount, inv.DramTotalLeds);
                            sb.AppendFormat("GALAX GPU: {0} ({1}, Addr=0x{2:X2}, ExtSync={3})\r\n", inv.HasGpu, inv.GpuName, inv.GpuAddr, inv.GpuExternalSync);
                        }
                    }
                    catch (Exception ex) { sb.AppendLine("RGB DUMP ERR: " + ex.Message); }

                    string report = sb.ToString();
                    File.WriteAllText(outPath, report, Encoding.UTF8);
                    Console.WriteLine(report);
                    return 0;
                }

                string notice;
                var cfg = AppConfig.LoadOrInit(out notice);

                if (headlessApply)
                {
                    int cpuTemp = 42;
                    Parallel.Invoke(
                        () =>
                        {
                            try
                            {
                                using (var drv = new NuvotonDriver(PawnIoHardware.Connect()))
                                {
                                    var tel = drv.ReadLiveTelemetry();
                                    if (tel.TempsC[0].HasValue) cpuTemp = tel.TempsC[0].Value;
                                    foreach (var prof in cfg.Fans)
                                    {
                                        var fan = BoardZ690A.Fans[prof.FanId];
                                        if (prof.Managed || prof.Calibration.Calibrated || prof.FanId == 0)
                                            drv.ApplyFanPlan(fan, DualModeMath.BuildHardwarePlan(fan, prof));
                                    }
                                }
                            }
                            catch { }
                        },
                        () =>
                        {
                            try
                            {
                                using (var rgb = new RgbHardwareCoordinator())
                                {
                                    rgb.ConnectAll();
                                    rgb.ApplyConfig(cfg.Rgb, cpuTemp, true);
                                }
                            }
                            catch { }
                        }
                    );
                    return 0;
                }

                bool createdNew;
                using (_singleWake = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\TinyFan_Z690A_SingleInstance", out createdNew))
                {
                    if (!createdNew)
                    {
                        try { AllowSetForegroundWindow(ASFW_ANY); } catch { }
                        _singleWake.Set();
                        return 0;
                    }
                    var app = new Application();
                    var win = new MainWindow(cfg, notice, forcePreview, startInTray);
                    app.SessionEnding += delegate { win._quitting = true; };
                    app.Run(win);
                    return 0;
                }
            }
            catch (Exception ex)
            {
                if (args.Length > 0) Console.Error.WriteLine(ex.ToString());
                else MessageBox.Show(ex.Message, "TinyFan", MessageBoxButton.OK, MessageBoxImage.Error);
                return 1;
            }
        }
    }
}
