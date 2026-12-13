using System;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace TinyFan
{
    /// <summary>
    /// Live animated multi-LED diffuser preview bar matching TinyFan's sleek dark industrial aesthetic.
    /// Renders real-time glowing LED diodes with ambient halo reflecting active RGB mode, brightness, speed, and CPU temp.
    /// </summary>
    public sealed class RgbPreviewStrip : FrameworkElement
    {
        public RgbZoneProfile Profile;
        public double TimeSec;
        public int CpuTempC = 42;
        public bool Dimmed;

        protected override void OnRender(DrawingContext d)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w < 20 || h < 20) return;

            var outer = new Rect(0, 0, w, h);
            d.DrawRoundedRectangle(UiBase.C("#101623"), new Pen(UiBase.C(UiBase.Line), 1), outer, 10, 10);

            int ledCount = 24;
            var cols = RgbCatalog.SamplePreviewStrip(Profile, TimeSec, CpuTempC, ledCount);

            double padX = 16;
            double barH = 14;
            double barY = (h - barH) * 0.5;
            double innerW = Math.Max(10, w - padX * 2);

            // Soft continuous ambient bloom behind LEDs
            var stops = new GradientStopCollection();
            for (int i = 0; i < ledCount; i++)
            {
                var c = cols[i];
                byte a = (byte)(Dimmed ? 35 : 95);
                stops.Add(new GradientStop(Color.FromArgb(a, c.R, c.G, c.B), (double)i / (ledCount - 1)));
            }
            var bloomBrush = new LinearGradientBrush(stops, new Point(0, 0.5), new Point(1, 0.5));
            d.DrawRoundedRectangle(bloomBrush, null, new Rect(padX - 4, barY - 8, innerW + 8, barH + 16), 14, 14);

            // Dark diffuser housing channel
            d.DrawRoundedRectangle(UiBase.C("#0A0F18"), new Pen(UiBase.C("#232E42"), 1),
                new Rect(padX - 2, barY - 2, innerW + 4, barH + 4), 8, 8);

            // Individual glowing LED cells
            double gap = 3.0;
            double cellW = Math.Max(4.0, (innerW - gap * (ledCount - 1)) / ledCount);
            for (int i = 0; i < ledCount; i++)
            {
                var c = cols[i];
                double cx = padX + i * (cellW + gap);
                bool isOff = c.R == 0 && c.G == 0 && c.B == 0;
                Brush fill = isOff
                    ? (Brush)UiBase.C("#1A2233")
                    : new SolidColorBrush(Color.FromArgb((byte)(Dimmed ? 120 : 255), c.R, c.G, c.B));
                d.DrawRoundedRectangle(fill, null, new Rect(cx, barY, cellW, barH), 3.5, 3.5);

                if (!isOff && !Dimmed)
                {
                    // Specular top sheen for crisp glass lightbar look
                    d.DrawRoundedRectangle(
                        new SolidColorBrush(Color.FromArgb(75, 255, 255, 255)),
                        null, new Rect(cx + 1, barY + 1.5, Math.Max(2, cellW - 2), 3.5), 2, 2);
                }
            }
        }
    }

    /// <summary>
    /// Smooth interactive 2D Saturation (X) x Value (Y) color picker pad with zero-lag drag and commit-on-release.
    /// </summary>
    public sealed class HsvColorPad : FrameworkElement
    {
        double _hue = 218.0;
        double _sat = 0.62;
        double _val = 1.0;
        bool _dragging;
        bool _dirty;

        public event Action<RgbColor> ColorChangedLive;
        public event Action<RgbColor> ColorCommitted;

        public void SetHsv(double h, double s, double v)
        {
            _hue = ((h % 360.0) + 360.0) % 360.0;
            _sat = Math.Max(0.0, Math.Min(1.0, s));
            _val = Math.Max(0.0, Math.Min(1.0, v));
            InvalidateVisual();
        }

        public double Hue { get { return _hue; } }
        public double Saturation { get { return _sat; } }
        public double Value { get { return _val; } }

        protected override void OnRender(DrawingContext d)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w < 10 || h < 10) return;

            var rect = new Rect(0, 0, w, h);
            var clip = new RectangleGeometry(rect, 10, 10);
            d.PushClip(clip);

            var pure = RgbColor.FromHsv(_hue, 1.0, 1.0);
            var horiz = new LinearGradientBrush(Colors.White, Color.FromRgb(pure.R, pure.G, pure.B), new Point(0, 0.5), new Point(1, 0.5));
            d.DrawRectangle(horiz, null, rect);

            var vert = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Color.FromArgb(255, 0, 0, 0), new Point(0.5, 0), new Point(0.5, 1));
            d.DrawRectangle(vert, null, rect);

            d.Pop();
            d.DrawRoundedRectangle(null, new Pen(UiBase.C(UiBase.Line), 1), rect, 10, 10);

            // Crisp selection reticle
            double px = Math.Max(8, Math.Min(w - 8, _sat * w));
            double py = Math.Max(8, Math.Min(h - 8, (1.0 - _val) * h));
            var cur = RgbColor.FromHsv(_hue, _sat, _val);
            d.DrawEllipse(new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)), null, new Point(px, py), 10, 10);
            d.DrawEllipse(new SolidColorBrush(Color.FromRgb(cur.R, cur.G, cur.B)), new Pen(Brushes.White, 2.6), new Point(px, py), 7.5, 7.5);
        }

        void UpdateFromPoint(Point p)
        {
            if (ActualWidth <= 1 || ActualHeight <= 1) return;
            double ns = Math.Max(0.0, Math.Min(1.0, p.X / ActualWidth));
            double nv = Math.Max(0.05, Math.Min(1.0, 1.0 - p.Y / ActualHeight));
            if (Math.Abs(ns - _sat) > 0.002 || Math.Abs(nv - _val) > 0.002)
            {
                _sat = ns;
                _val = nv;
                _dirty = true;
                InvalidateVisual();
                if (ColorChangedLive != null)
                    ColorChangedLive(RgbColor.FromHsv(_hue, _sat, _val));
            }
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            if (!IsEnabled) return;
            _dragging = true;
            _dirty = false;
            CaptureMouse();
            Cursor = Cursors.Cross;
            UpdateFromPoint(e.GetPosition(this));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging && IsMouseCaptured)
                UpdateFromPoint(e.GetPosition(this));
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            FinishDrag();
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            FinishDrag();
        }

        void FinishDrag()
        {
            if (!_dragging) return;
            bool commit = _dirty;
            _dragging = false;
            _dirty = false;
            if (IsMouseCaptured) ReleaseMouseCapture();
            Cursor = Cursors.Hand;
            if (commit && ColorCommitted != null)
                ColorCommitted(RgbColor.FromHsv(_hue, _sat, _val));
        }
    }

    /// <summary>
    /// Full-spectrum 0..360 degree horizontal Hue bar matching TinyFan's rounded dark slider style.
    /// </summary>
    public sealed class HueBar : FrameworkElement
    {
        double _hue = 218.0;
        bool _dragging;
        bool _dirty;

        public event Action<double> HueChangedLive;
        public event Action<double> HueCommitted;

        public double Hue
        {
            get { return _hue; }
            set
            {
                _hue = ((value % 360.0) + 360.0) % 360.0;
                InvalidateVisual();
            }
        }

        protected override void OnRender(DrawingContext d)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w < 20 || h < 12) return;

            double barH = 12;
            double barY = (h - barH) * 0.5;
            double pad = 9;
            double trackW = Math.Max(10, w - pad * 2);

            var grad = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
            grad.GradientStops.Add(new GradientStop(Color.FromRgb(255, 45, 45), 0.000));
            grad.GradientStops.Add(new GradientStop(Color.FromRgb(255, 220, 40), 0.167));
            grad.GradientStops.Add(new GradientStop(Color.FromRgb(45, 235, 110), 0.333));
            grad.GradientStops.Add(new GradientStop(Color.FromRgb(45, 220, 255), 0.500));
            grad.GradientStops.Add(new GradientStop(Color.FromRgb(75, 115, 255), 0.667));
            grad.GradientStops.Add(new GradientStop(Color.FromRgb(225, 65, 255), 0.833));
            grad.GradientStops.Add(new GradientStop(Color.FromRgb(255, 45, 45), 1.000));
            d.DrawRoundedRectangle(grad, new Pen(UiBase.C("#2B364A"), 1), new Rect(pad, barY, trackW, barH), 6, 6);

            double x = pad + (_hue / 360.0) * trackW;
            var pure = RgbColor.FromHsv(_hue, 1.0, 1.0);
            d.DrawEllipse(new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)), null, new Point(x, h * 0.5), 10.5, 10.5);
            d.DrawEllipse(new SolidColorBrush(Color.FromRgb(pure.R, pure.G, pure.B)), new Pen(Brushes.White, 3.0), new Point(x, h * 0.5), 8.0, 8.0);
        }

        void UpdateFromX(double x)
        {
            double pad = 9;
            double trackW = Math.Max(1, ActualWidth - pad * 2);
            double nh = Math.Max(0.0, Math.Min(359.5, (x - pad) / trackW * 360.0));
            if (Math.Abs(nh - _hue) > 0.3)
            {
                _hue = nh;
                _dirty = true;
                InvalidateVisual();
                if (HueChangedLive != null) HueChangedLive(_hue);
            }
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            if (!IsEnabled) return;
            _dragging = true;
            _dirty = false;
            CaptureMouse();
            UpdateFromX(e.GetPosition(this).X);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging && IsMouseCaptured)
                UpdateFromX(e.GetPosition(this).X);
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            Finish();
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            Finish();
        }

        void Finish()
        {
            if (!_dragging) return;
            bool commit = _dirty;
            _dragging = false;
            _dirty = false;
            if (IsMouseCaptured) ReleaseMouseCapture();
            if (commit && HueCommitted != null) HueCommitted(_hue);
        }
    }
}
