using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TinyFan
{
    /// <summary>
    /// TinyFan-inspired sleek dark navy WPF theme &amp; lightweight visual helpers (zero external XAML/NuGet deps).
    /// </summary>
    public class UiBase : Window
    {
        public const string Ink = "#F1F5FD";
        public const string Sub = "#A0AEC6";
        public const string Muted = "#6F7F99";
        public const string Line = "#2B3445";
        public const string Blue = "#629AFF";
        public const string BlueSolid = "#3269E4";
        public const string Bg = "#0F141F";
        public const string Card = "#181F2D";
        public const string HeaderBg = "#141B28";
        public const string Tint = "#233B61";
        public const string Mint = "#52D6BE";
        public const string Orange = "#FFBF63";
        public const string Violet = "#B799FF";
        public const string ErrRed = "#FF6B7A";

        public static readonly FontFamily BodyFont = new FontFamily("Segoe UI, Microsoft YaHei UI");
        public static readonly FontFamily IconFont = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        static readonly Dictionary<string, SolidColorBrush> BrushCache = new Dictionary<string, SolidColorBrush>();

        public static SolidColorBrush C(string hex)
        {
            SolidColorBrush b;
            if (!BrushCache.TryGetValue(hex, out b))
            {
                b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
                b.Freeze();
                BrushCache[hex] = b;
            }
            return b;
        }

        public static Thickness M(double l, double t = 0, double r = 0, double b = 0)
        {
            return new Thickness(l, t, r, b);
        }

        public static TextBlock T(string text, double size = 14, string color = Ink, bool bold = false)
        {
            return new TextBlock
            {
                Text = text,
                Foreground = C(color),
                FontSize = size,
                FontFamily = BodyFont,
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
        }

        public static TextBlock I(string glyph, double size = 15, string color = Sub)
        {
            return new TextBlock
            {
                Text = glyph,
                Foreground = C(color),
                FontSize = size,
                FontFamily = IconFont,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.None
            };
        }

        public static StackPanel Row(params UIElement[] children)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            foreach (var c in children) p.Children.Add(c);
            return p;
        }

        public static StackPanel Col(params UIElement[] children)
        {
            var p = new StackPanel { Orientation = Orientation.Vertical };
            foreach (var c in children) p.Children.Add(c);
            return p;
        }

        public static StackPanel Pair(string glyph, string label, string color = Ink, double size = 13.5, bool bold = true)
        {
            var ic = I(glyph, size + 1.5, color);
            ic.Margin = M(0, 0, 7);
            return Row(ic, T(label, size, color, bold));
        }

        public static GridLength ParseLen(string s)
        {
            if (s == "a") return GridLength.Auto;
            if (s.EndsWith("*"))
                return new GridLength(s.Length == 1 ? 1.0 : double.Parse(s.TrimEnd('*'), CultureInfo.InvariantCulture), GridUnitType.Star);
            return new GridLength(double.Parse(s, CultureInfo.InvariantCulture));
        }

        public static Grid G(string cols, string rows = "*")
        {
            var g = new Grid();
            foreach (string s in cols.Split(' '))
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = ParseLen(s) });
            foreach (string s in rows.Split(' '))
                g.RowDefinitions.Add(new RowDefinition { Height = ParseLen(s) });
            return g;
        }

        public static T1 Put<T1>(Grid g, T1 elem, int col = 0, int row = 0) where T1 : UIElement
        {
            Grid.SetColumn(elem, col);
            Grid.SetRow(elem, row);
            g.Children.Add(elem);
            return elem;
        }

        public static Border B(UIElement child, string bg = Card, double radius = 12, string edge = Line, double pad = 0)
        {
            return new Border
            {
                Child = child,
                Background = C(bg),
                CornerRadius = new CornerRadius(radius),
                BorderBrush = C(edge),
                BorderThickness = new Thickness(edge == "Transparent" ? 0 : 1),
                Padding = new Thickness(pad)
            };
        }

        public static Border Rule()
        {
            return new Border { Background = C(Line), Height = 1, VerticalAlignment = VerticalAlignment.Center };
        }

        public static void Show(UIElement el, bool visible)
        {
            el.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }

        static ControlTemplate _btnTemplate;
        static ControlTemplate BtnTemplate
        {
            get
            {
                if (_btnTemplate == null)
                {
                    _btnTemplate = (ControlTemplate)XamlReader.Parse(
                        @"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Button'>
                            <Border Name='box' Background='{TemplateBinding Background}' Padding='{TemplateBinding Padding}'
                                    BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='8'>
                              <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center' RecognizesAccessKey='True'/>
                            </Border>
                            <ControlTemplate.Triggers>
                              <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='box' Property='BorderBrush' Value='#85ACFF'/></Trigger>
                              <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='box' Property='BorderBrush' Value='#6997FF'/></Trigger>
                              <Trigger Property='IsPressed' Value='True'><Setter TargetName='box' Property='Opacity' Value='.72'/></Trigger>
                              <Trigger Property='IsEnabled' Value='False'><Setter TargetName='box' Property='Opacity' Value='.45'/></Trigger>
                            </ControlTemplate.Triggers>
                          </ControlTemplate>");
                }
                return _btnTemplate;
            }
        }

        public static Button Btn(string label, Action onClick, string glyph = "", int style = 0)
        {
            var b = new Button
            {
                Height = 36,
                Cursor = Cursors.Hand,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = M(14, 0, 14),
                BorderThickness = new Thickness(1),
                FontSize = 13.5,
                FontFamily = BodyFont,
                FontWeight = FontWeights.SemiBold,
                Template = BtnTemplate
            };
            if (string.IsNullOrEmpty(glyph))
            {
                b.Content = label;
            }
            else
            {
                var p = Pair(glyph, label);
                foreach (TextBlock tb in p.Children) tb.ClearValue(TextBlock.ForegroundProperty);
                b.Content = p;
            }
            ApplyBtnStyle(b, style);
            b.Click += delegate { if (onClick != null) onClick(); };
            AutomationProperties.SetName(b, label);
            return b;
        }

        public static void ApplyBtnStyle(Button b, int mode)
        {
            // 0 = neutral dark card, 1 = primary electric blue, 2 = active tinted blue, 3 = ghost/transparent
            b.Background = C(mode == 1 ? BlueSolid : mode == 2 ? Tint : mode == 3 ? "Transparent" : Card);
            b.BorderBrush = C(mode == 0 ? Line : mode == 1 ? BlueSolid : mode == 2 ? "#4268A8" : "Transparent");
            b.Foreground = C(mode == 1 ? "#FFFFFF" : mode == 2 ? "#B5D2FF" : mode == 3 ? Sub : Ink);
        }

        public static DrawingImage FanLogo()
        {
            var g = new DrawingGroup();
            using (var d = g.Open())
            {
                d.DrawRoundedRectangle(
                    new LinearGradientBrush(C("#4986FF").Color, C("#164BE0").Color, 60),
                    null, new Rect(0, 0, 40, 40), 11, 11);
                var blade = Geometry.Parse("M18.7 15.9 C14 12.7 15.9 6 24 5.9 C27 5.9 29.6 8 27.3 9.8 Q22.5 12.5 22 16.1 Z");
                for (int a = 0; a < 360; a += 72)
                {
                    d.PushTransform(new RotateTransform(a, 20, 20));
                    d.DrawGeometry(Brushes.White, null, blade);
                    d.Pop();
                }
                d.DrawEllipse(Brushes.White, null, new Point(20, 20), 2.9, 2.9);
            }
            g.Freeze();
            return new DrawingImage(g);
        }

        public static byte[] RenderVisualPng(Visual v, int w, int h, double scale)
        {
            var bmp = new RenderTargetBitmap(
                (int)Math.Round(w * scale), (int)Math.Round(h * scale),
                96 * scale, 96 * scale, PixelFormats.Pbgra32);
            bmp.Render(v);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using (var ms = new MemoryStream())
            {
                enc.Save(ms);
                return ms.ToArray();
            }
        }
    }

    /// <summary>Sleek TinyFan-style `− | value unit | +` numeric stepper.</summary>
    public sealed class Stepper : Border
    {
        public int Min, Max, Step = 1;
        int _val;
        readonly TextBox _box;
        public event Action ValueChanged;
        public event Action ValueCommitted;

        public int Value
        {
            get { return _val; }
            set { SetValueInternal(value, true, false); }
        }

        public void SetSilent(int value)
        {
            SetValueInternal(value, false, false);
        }

        void SetValueInternal(int value, bool fireChanged, bool fireCommit)
        {
            int clamped = Math.Max(Min, Math.Min(Max, value));
            int prev = _val;
            _val = clamped;
            _box.Text = _val.ToString(CultureInfo.InvariantCulture);
            if (prev != _val)
            {
                if (fireChanged && ValueChanged != null) ValueChanged();
                if (fireCommit && ValueCommitted != null) ValueCommitted();
            }
        }

        public Stepper(string name, int min, int max, string unit, int step = 1)
        {
            Min = min;
            Max = max;
            Step = step;
            Height = 35;
            Width = 152;
            CornerRadius = new CornerRadius(8);
            Background = UiBase.C("#111824");
            BorderBrush = UiBase.C(UiBase.Line);
            BorderThickness = new Thickness(1);

            var g = UiBase.G("32 * 32");
            Child = g;

            _box = new TextBox
            {
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                FontWeight = FontWeights.SemiBold,
                FontSize = 14.5,
                FontFamily = UiBase.BodyFont,
                Foreground = UiBase.C(UiBase.Ink),
                CaretBrush = UiBase.C(UiBase.Blue),
                TextAlignment = TextAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                MaxLength = 4,
                Width = 46,
                Padding = new Thickness(0)
            };
            AutomationProperties.SetName(_box, name);
            _box.GotKeyboardFocus += delegate { _box.SelectAll(); };
            _box.LostKeyboardFocus += delegate { CommitText(); };
            _box.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter) { CommitText(); _box.SelectAll(); e.Handled = true; }
                else if (e.Key == Key.Escape) { _box.Text = _val.ToString(CultureInfo.InvariantCulture); _box.SelectAll(); e.Handled = true; }
                else if (e.Key == Key.Up) { SetValueInternal(_val + Step, true, true); e.Handled = true; }
                else if (e.Key == Key.Down) { SetValueInternal(_val - Step, true, true); e.Handled = true; }
            };
            _box.PreviewTextInput += (s, e) => e.Handled = e.Text.Any(c => c < '0' || c > '9');

            var center = UiBase.Row(_box, UiBase.T(unit, 11.5, UiBase.Sub));
            center.HorizontalAlignment = HorizontalAlignment.Center;
            UiBase.Put(g, center, 1);

            foreach (int dir in new[] { -1, 1 })
            {
                int delta = dir * Step;
                var b = UiBase.Btn(dir < 0 ? "−" : "+", () => SetValueInternal(_val + delta, true, true), "", 3);
                b.FontSize = 17;
                b.Padding = new Thickness(0);
                b.Height = 31;
                AutomationProperties.SetName(b, name + (dir > 0 ? "增加" : "减少"));
                UiBase.Put(g, b, dir < 0 ? 0 : 2);
            }
        }

        void CommitText()
        {
            int parsed;
            if (int.TryParse(_box.Text, out parsed))
                SetValueInternal(parsed, true, true);
            else
                _box.Text = _val.ToString(CultureInfo.InvariantCulture);
        }
    }
}
