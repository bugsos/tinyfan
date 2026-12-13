using System;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace TinyFan
{
    /// <summary>
    /// Crisp WPF vector interactive fan curve matching TinyFan's dark aesthetic,
    /// with 4-point zero-jump cascading drag, EQ band, dead-zone floor, live crosshair,
    /// Fixed-RPM horizontal bar drag, and instant-commit on release.
    /// </summary>
    public sealed class CurveCanvas : FrameworkElement
    {
        public FanProfile Profile;
        public int? LiveTempC;
        public ushort? LiveRpm;
        public int SelectedPoint;

        public event Action<int> PointSelected;
        public event Action CurveChangedLive;
        public event Action CurveCommitted;

        int _dragIdx = -1;
        int _hoverIdx = -1;
        bool _dragDirty;
        Vector _grabOffset;

        const double PadLeft = 52;
        const double PadRight = 22;
        const double PadTop = 26;
        const double PadBottom = 34;

        double PlotW { get { return Math.Max(1.0, ActualWidth - PadLeft - PadRight); } }
        double PlotH { get { return Math.Max(1.0, ActualHeight - PadTop - PadBottom); } }

        double MaxGridRpm
        {
            get { return Profile != null ? (double)Profile.Calibration.GraphMaxRpm() : 2300.0; }
        }

        double TempToX(double temp)
        {
            return PadLeft + Math.Max(0.0, Math.Min(100.0, temp)) * PlotW / 100.0;
        }

        double RpmToY(double rpm)
        {
            double maxR = Math.Max(100.0, MaxGridRpm);
            return PadTop + PlotH * (1.0 - Math.Max(0.0, Math.Min(maxR, rpm)) / maxR);
        }

        int XToTemp(double x)
        {
            return (int)Math.Max(10, Math.Min(100, Math.Round((x - PadLeft) * 100.0 / PlotW)));
        }

        int YToRpm(double y)
        {
            if (Profile == null) return 1000;
            double maxR = MaxGridRpm;
            int raw = (int)Math.Round((PadTop + PlotH - y) * maxR / PlotH);
            int lo = Profile.MinAllowedRpm();
            int hi = Profile.MaxFanRpm();
            return Math.Max(lo, Math.Min(hi, raw));
        }

        static FormattedText MakeText(string text, string color, double size, bool bold, double dpi)
        {
            return new FormattedText(
                text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(UiBase.BodyFont, FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal),
                size, UiBase.C(color), dpi);
        }

        void DrawLabel(DrawingContext d, string text, double x, double y, double ax, string color, double size, bool bold, double dpi)
        {
            var ft = MakeText(text, color, size, bold, dpi);
            d.DrawText(ft, new Point(x - ax * ft.Width, y - ft.Height * 0.5));
        }

        Point[] NodePositions()
        {
            var pts = new Point[4];
            for (int i = 0; i < 4; i++)
                pts[i] = new Point(TempToX(Profile.SmartPoints[i].TempC), RpmToY(Profile.SmartPoints[i].Rpm));
            return pts;
        }

        protected override void OnRender(DrawingContext d)
        {
            d.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            if (Profile == null || PlotW <= 10 || PlotH <= 10) return;

            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            double maxR = MaxGridRpm;

            // 1. Subtle gridlines & axis labels
            var gridPen = new Pen(UiBase.C("#2B364A"), 1);
            var faintPen = new Pen(UiBase.C("#20293A"), 1);
            for (int t = 0; t <= 100; t += 20)
            {
                double x = TempToX(t);
                d.DrawLine(faintPen, new Point(x, PadTop), new Point(x, PadTop + PlotH));
                DrawLabel(d, t == 100 ? "100°C" : t.ToString(CultureInfo.InvariantCulture), x, PadTop + PlotH + 17, 0.5, UiBase.Sub, 11.5, false, dpi);
            }
            int rpmStep = (int)Math.Round(maxR / 5.0);
            for (int k = 0; k <= 5; k++)
            {
                int r = k * rpmStep;
                double y = RpmToY(r);
                d.DrawLine(gridPen, new Point(PadLeft, y), new Point(PadLeft + PlotW, y));
                DrawLabel(d, r.ToString(CultureInfo.InvariantCulture), PadLeft - 9, y, 1.0, UiBase.Sub, 11.5, false, dpi);
            }

            // 2. Dead-zone floor band (calibrated fans)
            if (Profile.Calibration.Calibrated && Profile.Calibration.RpmOfMaxDutyToKeepStill > 0)
            {
                double yDead = RpmToY(Profile.Calibration.RpmOfMaxDutyToKeepStill);
                d.DrawRectangle(UiBase.C("#1EFF5B6E"), null,
                    new Rect(new Point(PadLeft, yDead), new Point(PadLeft + PlotW, PadTop + PlotH)));
            }

            // 3. Mint EQ Dual-Mode band (343 ~ 528 RPM)
            ushort eqLo, eqHi;
            if (Profile.EqEnabled && Profile.Calibration.TryExtremeQuietBand(out eqLo, out eqHi))
            {
                double yHi = RpmToY(eqHi);
                double yLo = RpmToY(eqLo);
                d.DrawRectangle(UiBase.C("#2638D1BD"), null,
                    new Rect(new Point(PadLeft, yHi), new Point(PadLeft + PlotW, yLo)));
                var eqBorder = new Pen(UiBase.C("#5552D6BE"), 1);
                d.DrawLine(eqBorder, new Point(PadLeft, yHi), new Point(PadLeft + PlotW, yHi));
                d.DrawLine(eqBorder, new Point(PadLeft, yLo), new Point(PadLeft + PlotW, yLo));
            }

            if (Profile.Mode == FanControlMode.Fixed)
            {
                double y = RpmToY(Profile.FixedRpm);
                // Soft gradient fill below fixed line
                var fillRect = new Rect(new Point(PadLeft, y), new Point(PadLeft + PlotW, PadTop + PlotH));
                d.DrawRectangle(
                    new LinearGradientBrush(Color.FromArgb(46, 56, 113, 255), Color.FromArgb(6, 56, 113, 255), 90),
                    null, fillRect);
                d.DrawLine(new Pen(UiBase.C(UiBase.Blue), 3.0), new Point(PadLeft, y), new Point(PadLeft + PlotW, y));

                // Center handle
                var handle = new Point(PadLeft + PlotW * 0.5, y);
                bool active = _dragIdx == 0 || _hoverIdx == 0;
                d.DrawEllipse(UiBase.C("#303269E4"), null, handle, active ? 14 : 11, active ? 14 : 11);
                d.DrawEllipse(Brushes.White, new Pen(UiBase.C(UiBase.Blue), 3.0), handle, 6.0, 6.0);

                DrawPill(d, handle, string.Format("固定  {0} RPM", Profile.FixedRpm), true, dpi);
            }
            else
            {
                Point[] pts = NodePositions();

                // Gradient area under curve
                var fill = new StreamGeometry();
                using (var f = fill.Open())
                {
                    f.BeginFigure(new Point(PadLeft, PadTop + PlotH), true, true);
                    f.LineTo(new Point(PadLeft, pts[0].Y), false, false);
                    f.PolyLineTo(pts, false, false);
                    f.LineTo(new Point(PadLeft + PlotW, pts[3].Y), false, false);
                    f.LineTo(new Point(PadLeft + PlotW, PadTop + PlotH), false, false);
                }
                fill.Freeze();
                d.DrawGeometry(
                    new LinearGradientBrush(Color.FromArgb(52, 56, 113, 255), Color.FromArgb(6, 56, 113, 255), 90),
                    null, fill);

                // Curve polyline
                var line = new StreamGeometry();
                using (var f = line.Open())
                {
                    f.BeginFigure(new Point(PadLeft, pts[0].Y), false, false);
                    f.PolyLineTo(pts, true, true);
                    if (Profile.SmartPoints[3].TempC < 100)
                        f.LineTo(new Point(PadLeft + PlotW, pts[3].Y), true, true);
                }
                line.Freeze();
                d.DrawGeometry(null, new Pen(UiBase.C(UiBase.Blue), 3.0) { LineJoin = PenLineJoin.Round }, line);

                // Crosshair guide for actively dragged/hovered node
                int activeIdx = _dragIdx >= 0 ? _dragIdx : _hoverIdx;
                if (activeIdx >= 0 && activeIdx < 4)
                {
                    var np = pts[activeIdx];
                    var guide = new Pen(UiBase.C("#60629AFF"), 1) { DashStyle = DashStyles.Dash };
                    d.DrawLine(guide, new Point(PadLeft, np.Y), np);
                    d.DrawLine(guide, new Point(np.X, PadTop + PlotH), np);
                }

                // Draw 4 draggable nodes
                for (int i = 0; i < 4; i++)
                {
                    var pt = pts[i];
                    bool isDrag = _dragIdx == i;
                    bool isHover = _hoverIdx == i;
                    bool isSel = SelectedPoint == i;
                    if (isDrag || isHover || isSel)
                    {
                        double glowR = isDrag ? 15 : isHover ? 13 : 10.5;
                        d.DrawEllipse(UiBase.C(isDrag ? "#48629AFF" : "#2A629AFF"), null, pt, glowR, glowR);
                    }
                    double r = isDrag ? 6.6 : isHover ? 6.2 : 5.5;
                    bool isEqPt = Profile.EqEnabled && Profile.Calibration.IsDualModeReady()
                        && Profile.SmartPoints[i].Rpm < Profile.Calibration.RpmLimitation;
                    string ringCol = isEqPt ? UiBase.Mint : UiBase.Blue;
                    d.DrawEllipse(Brushes.White, new Pen(UiBase.C(ringCol), isSel || isDrag ? 3.2 : 2.6), pt, r, r);
                }

                // Value pills for primary (dragged/hovered/selected) + non-overlapping secondary anchor
                int primary = _dragIdx >= 0 ? _dragIdx : (_hoverIdx >= 0 ? _hoverIdx : SelectedPoint);
                int secondary = primary == 1 ? 2 : 1;
                Rect? primaryRect = null;
                if (primary >= 0 && primary <= 3)
                {
                    var sp = Profile.SmartPoints[primary];
                    bool eqTag = Profile.EqEnabled && Profile.Calibration.IsDualModeReady() && sp.Rpm < Profile.Calibration.RpmLimitation;
                    string lbl = string.Format("P{0}  {1}°C · {2}{3}", primary + 1, sp.TempC, sp.Rpm, eqTag ? " EQ" : "");
                    primaryRect = ComputePillRect(pts[primary], lbl, true, dpi);
                }
                if (secondary >= 0 && secondary <= 3 && secondary != primary)
                {
                    var sp = Profile.SmartPoints[secondary];
                    bool eqTag = Profile.EqEnabled && Profile.Calibration.IsDualModeReady() && sp.Rpm < Profile.Calibration.RpmLimitation;
                    string lbl = string.Format("P{0}  {1}°C · {2}{3}", secondary + 1, sp.TempC, sp.Rpm, eqTag ? " EQ" : "");
                    Rect secRect = ComputePillRect(pts[secondary], lbl, false, dpi);
                    if (!primaryRect.HasValue || !secRect.IntersectsWith(Rect.Inflate(primaryRect.Value, 4, 4)))
                        DrawPill(d, pts[secondary], lbl, false, dpi);
                }
                if (primary >= 0 && primary <= 3)
                {
                    var sp = Profile.SmartPoints[primary];
                    bool eqTag = Profile.EqEnabled && Profile.Calibration.IsDualModeReady() && sp.Rpm < Profile.Calibration.RpmLimitation;
                    string lbl = string.Format("P{0}  {1}°C · {2}{3}", primary + 1, sp.TempC, sp.Rpm, eqTag ? " EQ" : "");
                    DrawPill(d, pts[primary], lbl, true, dpi);
                }
            }

            // 4. Live operating point (orange dashed crosshair + glowing dot + target drop line)
            if (LiveTempC.HasValue && LiveRpm.HasValue)
            {
                double lx = TempToX(LiveTempC.Value);
                double ly = RpmToY(LiveRpm.Value);
                var where = new Point(lx, ly);

                var cross = new Pen(UiBase.C("#90FFBF63"), 1) { DashStyle = DashStyles.Dash };
                d.DrawLine(cross, new Point(lx, PadTop + PlotH), where);
                d.DrawLine(cross, new Point(PadLeft, ly), where);

                // Subtle vertical drop-line to target curve RPM if ramping
                double targetRpm = Profile.Mode == FanControlMode.Fixed
                    ? (double)Profile.FixedRpm
                    : (double)DualModeMath.EvalCurveRpm(Profile.SmartPoints, LiveTempC.Value);
                double ty = RpmToY(targetRpm);
                if (Math.Abs(ty - ly) > 5.0)
                {
                    d.DrawLine(new Pen(UiBase.C("#75FFBF63"), 1.2) { DashStyle = DashStyles.Dot }, where, new Point(lx, ty));
                    d.DrawEllipse(null, new Pen(UiBase.C(UiBase.Orange), 1.4), new Point(lx, ty), 3.4, 3.4);
                }

                d.DrawEllipse(UiBase.C("#38FFBF63"), null, where, 11.5, 11.5);
                d.DrawEllipse(UiBase.C(UiBase.Orange), new Pen(UiBase.C(UiBase.Card), 2.0), where, 5.8, 5.8);
            }
        }

        Rect ComputePillRect(Point anchor, string text, bool primary, double dpi)
        {
            var ft = MakeText(text, primary ? "#FFFFFF" : "#C5DAFF", 11.5, true, dpi);
            double w = ft.Width + 16;
            double h = 23;
            double x = Math.Max(PadLeft + 2, Math.Min(ActualWidth - w - 4, anchor.X - w * 0.5));
            double y = anchor.Y - h - 12;
            if (y < 2) y = anchor.Y + 12;
            if (y + h > PadTop + PlotH - 2) y = Math.Max(2, anchor.Y - h - 10);
            return new Rect(x, y, w, h);
        }

        void DrawPill(DrawingContext d, Point anchor, string text, bool primary, double dpi)
        {
            var ft = MakeText(text, primary ? "#FFFFFF" : "#C5DAFF", 11.5, true, dpi);
            Rect r = ComputePillRect(anchor, text, primary, dpi);
            d.DrawRoundedRectangle(UiBase.C(primary ? UiBase.BlueSolid : UiBase.Tint), null, r, 6, 6);
            d.DrawText(ft, new Point(r.X + 8, r.Y + (r.Height - ft.Height) * 0.5));
        }

        int HitTest(Point pt)
        {
            if (Profile == null) return -1;
            if (Profile.Mode == FanControlMode.Fixed)
            {
                double y = RpmToY(Profile.FixedRpm);
                if (pt.X >= PadLeft - 10 && pt.X <= PadLeft + PlotW + 10 && Math.Abs(pt.Y - y) <= 24)
                    return 0;
                return -1;
            }
            Point[] pts = NodePositions();
            int best = -1;
            double bestD = 26.0;
            for (int i = 0; i < 4; i++)
            {
                double d = (pt - pts[i]).Length;
                if (d < bestD) { bestD = d; best = i; }
            }
            return best;
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            Focus();
            if (Profile == null) return;
            Point p = e.GetPosition(this);

            if (Profile.Mode == FanControlMode.Fixed)
            {
                if (p.X >= PadLeft - 10 && p.X <= PadLeft + PlotW + 10 && p.Y >= PadTop - 10 && p.Y <= PadTop + PlotH + 10)
                {
                    _dragIdx = 0;
                    _dragDirty = false;
                    _grabOffset = new Vector(0, 0);
                    CaptureMouse();
                    ApplyFixedDrag(p.Y);
                    InvalidateVisual();
                }
                return;
            }

            int hit = HitTest(p);
            if (hit >= 0)
            {
                Point[] pts = NodePositions();
                _dragIdx = hit;
                _dragDirty = false;
                _grabOffset = pts[hit] - p;
                SelectedPoint = hit;
                if (PointSelected != null) PointSelected(hit);
                CaptureMouse();
                Cursor = Cursors.SizeAll;
                InvalidateVisual();
            }
        }

        void ApplyFixedDrag(double y)
        {
            ushort newR = (ushort)YToRpm(y);
            if (Profile.FixedRpm != newR)
            {
                Profile.FixedRpm = newR;
                ushort maxR = Profile.MaxFanRpm();
                Profile.FixedDutyPct = maxR > 0
                    ? (byte)Math.Max(0, Math.Min(100, (newR * 100 + maxR / 2) / maxR))
                    : (byte)50;
                _dragDirty = true;
                if (CurveChangedLive != null) CurveChangedLive();
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (Profile == null) return;
            Point p = e.GetPosition(this);

            if (_dragIdx >= 0 && IsMouseCaptured)
            {
                if (Profile.Mode == FanControlMode.Fixed)
                {
                    ApplyFixedDrag(p.Y);
                }
                else
                {
                    Point target = p + _grabOffset;
                    int nt = XToTemp(target.X);
                    int nr = YToRpm(target.Y);
                    if (DualModeMath.MoveSmartPoint(Profile.SmartPoints, _dragIdx, nt, nr, Profile.MinAllowedRpm(), Profile.MaxFanRpm()))
                    {
                        _dragDirty = true;
                        if (CurveChangedLive != null) CurveChangedLive();
                    }
                }
                InvalidateVisual();
                return;
            }

            int h = HitTest(p);
            if (h != _hoverIdx)
            {
                _hoverIdx = h;
                Cursor = h >= 0 ? (Profile.Mode == FanControlMode.Fixed ? Cursors.SizeNS : Cursors.Hand) : Cursors.Arrow;
                InvalidateVisual();
            }
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (_dragIdx >= 0)
            {
                bool shouldCommit = _dragDirty;
                _dragIdx = -1;
                _dragDirty = false;
                if (IsMouseCaptured) ReleaseMouseCapture();
                Cursor = _hoverIdx >= 0 ? Cursors.Hand : Cursors.Arrow;
                InvalidateVisual();
                if (shouldCommit && CurveCommitted != null) CurveCommitted();
            }
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            if (_dragIdx >= 0)
            {
                bool shouldCommit = _dragDirty;
                _dragIdx = -1;
                _dragDirty = false;
                InvalidateVisual();
                if (shouldCommit && CurveCommitted != null) CurveCommitted();
            }
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverIdx != -1) { _hoverIdx = -1; InvalidateVisual(); }
        }
    }
}
