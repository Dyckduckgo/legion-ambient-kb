using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace LegionAmbient
{
    internal static class ShowcaseUi
    {
        public static void Run(ShowDirector director, ShowClock clock)
        {
            var app = new Application();
            app.ShutdownMode = ShutdownMode.OnMainWindowClose;
            app.DispatcherUnhandledException += (s, e) =>
            {
                Log.Write("showcase window error: " + e.Exception);
                e.Handled = true;
                app.Shutdown();
            };
            app.Run(new ShowcaseWindow(director, clock));
        }
    }

    /// <summary>
    /// Full-screen presentation window. Layout (top to bottom): header with live stats, the stage (act titles, or the
    /// live test scenes the keyboard samples), an on-screen keyboard mirroring the exact colours sent, and a timeline.
    /// Everything is laid out on a 1920-wide design surface and scaled to the screen.
    /// </summary>
    internal sealed class ShowcaseWindow : Window
    {
        const double DW = 1920;                               // design width
        const double U = 60;                                  // one key, in design units
        const double KeysW = 19.35, KeysH = 5.86, Pad = 0.42; // keyboard drawing, in keys

        static readonly FontFamily UiFont = new FontFamily("Segoe UI");
        static readonly FontFamily MonoFont = new FontFamily("Cascadia Mono, Consolas");
        static readonly Brush White = Solid(Rgb(0xF4, 0xF6, 0xFA)), Soft = Solid(Rgb(0xB9, 0xC0, 0xCF)), Grey = Solid(Rgb(0x8A, 0x91, 0xA2)),
            Dim = Solid(Rgb(0x5C, 0x63, 0x73)), Cyan = Solid(Rgb(0x4F, 0xE3, 0xFF));
        static readonly Color[] SplitL = { Rgb(255, 0, 0), Rgb(0, 230, 60), Rgb(255, 140, 0), Rgb(255, 230, 0) };
        static readonly Color[] SplitR = { Rgb(0, 90, 255), Rgb(255, 0, 200), Rgb(0, 220, 255), Rgb(140, 60, 255) };
        static readonly Color[] BlobColors = { Rgb(0x00, 0xE5, 0xFF), Rgb(0xFF, 0x2D, 0x95), Rgb(0xFF, 0xB0, 0x20), Rgb(0x7C, 0x4D, 0xFF) };
        static readonly double[] BlobFx = { 0.9, 1.15, 0.75, 1.3 }, BlobPx = { 0, 2.1, 4.2, 1.0 }, BlobFy = { 1.2, 0.85, 1.05, 0.7 }, BlobPy = { 1.3, 0.2, 2.9, 4.4 };

        readonly ShowDirector director;
        readonly ShowClock clock;
        readonly double DH, stageH;
        readonly int n;
        readonly float[] frac;
        readonly int[] slot;              // lamp index -> position in left-to-right order
        readonly byte[] colors, shown;
        readonly SolidColorBrush[] zone;  // one brush per lamp, shared by every key it lights
        readonly GradientStop[] glowStops, bandStopsA, bandStopsB;
        readonly bool perKey;
        readonly float[] rowOf;           // per-key: position of each lamp from back (0) to front (1)
        readonly int columns;
        readonly int[] columnSum;         // r, g, b, count per column
        readonly LinearGradientBrush glowBrush, bandBrush;
        LinearGradientBrush keyFill;

        TextBlock actIndex, actTitle, actSub, actDetail, liveText, caption;
        readonly TextBlock[] statValue = new TextBlock[3], statLabel = new TextBlock[3];
        StackPanel textPanel;
        TranslateTransform textShift;
        Rectangle stageGlow, overlay;
        Canvas scene;
        Border livePill, pausedBadge;
        Ellipse liveDot;
        ScaleTransform[] progress;
        TextBlock[] stepLabel;

        Rectangle splitLeft, splitRight, sweep, rainbow;
        SolidColorBrush sceneBackBrush, splitLeftBrush, splitRightBrush;
        GradientStop[] sweepStops;
        TranslateTransform rainbowShift;
        Ellipse[] blobs;
        double sweepWidth, blobSize;

        int lastAct = -1, lastScene = -1, lastStatTick, lastMouseTick;
        string lastDetail;
        bool started, closing, cursorHidden, stallReported, firstFrame = true;
        Point lastMouse = new Point(double.NaN, double.NaN);

        public ShowcaseWindow(ShowDirector director, ShowClock clock)
        {
            this.director = director;
            this.clock = clock;
            n = director.LampCount;
            frac = director.Fractions;
            colors = new byte[n * 3];
            shown = new byte[n * 3];

            // The soft lights are drawn as columns from left to right: one per zone, or 24 averaged ones for a per-key keyboard.
            perKey = director.PerKey;
            rowOf = director.Rows;
            columns = perKey ? 24 : n;
            var order = new int[n];
            for (int i = 0; i < n; i++) order[i] = i;
            Array.Sort((float[])frac.Clone(), order);
            slot = new int[n];
            for (int k = 0; k < n; k++) slot[order[k]] = perKey ? Math.Min(columns - 1, (int)(frac[order[k]] * columns)) : k;
            var at = new double[columns];
            for (int k = 0; k < columns; k++) at[k] = perKey ? (k + 0.5) / columns : frac[order[k]];
            columnSum = new int[columns * 4];

            zone = new SolidColorBrush[n];
            for (int i = 0; i < n; i++) zone[i] = new SolidColorBrush(Colors.Black);

            // Soft light: one gradient stop at every lamp's position (also exactly how screen columns map to lamps).
            glowBrush = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
            glowStops = new GradientStop[columns];
            // Backlight under the keys: each zone solid across its own slice, blending only near the borders.
            bandBrush = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
            bandStopsA = new GradientStop[columns];
            bandStopsB = new GradientStop[columns];
            for (int k = 0; k < columns; k++)
            {
                double f = at[k];
                double s = k == 0 ? 0 : (at[k - 1] + f) / 2;
                double e = k == columns - 1 ? 1 : (f + at[k + 1]) / 2;
                glowStops[k] = new GradientStop(Colors.Black, f);
                glowBrush.GradientStops.Add(glowStops[k]);
                bandStopsA[k] = new GradientStop(Colors.Black, s + 0.2 * (e - s));
                bandStopsB[k] = new GradientStop(Colors.Black, e - 0.2 * (e - s));
                bandBrush.GradientStops.Add(bandStopsA[k]);
                bandBrush.GradientStops.Add(bandStopsB[k]);
            }

            double sw = SystemParameters.PrimaryScreenWidth, sh = SystemParameters.PrimaryScreenHeight;
            DH = Math.Round(DW * sh / sw);
            stageH = DH * ShowTimeline.StagePct / 100.0;

            Title = "Legion Ambient Keyboard showcase";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = 0; Top = 0; Width = sw; Height = sh;   // exactly the primary screen, which is what gets sampled
            Topmost = true;
            Background = Brushes.Black;
            Content = BuildRoot();

            ContentRendered += delegate
            {
                Activate();
                Focus();
                started = true;
                clock.Start();
            };
            lastMouseTick = Environment.TickCount;
            CompositionTarget.Rendering += OnRendering;
        }

        // ================================================================== layout

        UIElement BuildRoot()
        {
            var root = new Grid { Width = DW, Height = DH };
            var bg = new RadialGradientBrush(Rgb(0x10, 0x13, 0x1A), Rgb(0x03, 0x04, 0x06));
            bg.Center = new Point(0.5, 0.62); bg.GradientOrigin = bg.Center; bg.RadiusX = 0.75; bg.RadiusY = 0.9;
            bg.Freeze();
            root.Background = bg;
            foreach (int pct in new[] { ShowTimeline.HeaderPct, ShowTimeline.StagePct, ShowTimeline.KeyboardPct, ShowTimeline.FooterPct })
                root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(pct, GridUnitType.Star) });

            UIElement keyboard = BuildKeyboardRow(); Grid.SetRow(keyboard, 2); root.Children.Add(keyboard); // first, so the stage draws over its halo
            UIElement stage = BuildStage(); Grid.SetRow(stage, 1); root.Children.Add(stage);
            UIElement header = BuildHeader(); Grid.SetRow(header, 0); root.Children.Add(header);
            UIElement footer = BuildFooter(); Grid.SetRow(footer, 3); root.Children.Add(footer);

            overlay = new Rectangle { Fill = Brushes.Black, IsHitTestVisible = false };
            Grid.SetRowSpan(overlay, 4);
            root.Children.Add(overlay);
            return new Viewbox { Stretch = Stretch.Uniform, Child = root };
        }

        UIElement BuildHeader()
        {
            var g = new Grid { Margin = new Thickness(64, 0, 64, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var brand = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            brand.Children.Add(new Rectangle { Width = 7, Height = 42, RadiusX = 3.5, RadiusY = 3.5, Fill = Accent(true), Margin = new Thickness(0, 0, 16, 0) });
            var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            names.Children.Add(Text("LEGION AMBIENT", 21, FontWeights.Bold, White));
            names.Children.Add(Text("Keyboard lighting showcase", 14.5, FontWeights.Normal, Grey));
            brand.Children.Add(names);
            g.Children.Add(brand);

            var mid = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            livePill = new Border
            {
                CornerRadius = new CornerRadius(21), Padding = new Thickness(18, 9, 22, 9), BorderThickness = new Thickness(1),
                Background = Solid(Argb(0x18, 255, 255, 255)), BorderBrush = Solid(Argb(0x33, 255, 255, 255)), Visibility = Visibility.Collapsed
            };
            var pill = new StackPanel { Orientation = Orientation.Horizontal };
            liveDot = new Ellipse { Width = 10, Height = 10, Fill = Solid(Rgb(0x34, 0xD3, 0x99)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            pill.Children.Add(liveDot);
            TextBlock word = Text("LIVE", 15, FontWeights.Bold, White);
            word.VerticalAlignment = VerticalAlignment.Center;
            pill.Children.Add(word);
            liveText = Text("", 15, FontWeights.Normal, Soft);
            liveText.Margin = new Thickness(14, 0, 0, 0);
            liveText.VerticalAlignment = VerticalAlignment.Center;
            pill.Children.Add(liveText);
            livePill.Child = pill;
            mid.Children.Add(livePill);
            pausedBadge = new Border
            {
                CornerRadius = new CornerRadius(21), Padding = new Thickness(18, 9, 18, 9), Margin = new Thickness(14, 0, 0, 0), BorderThickness = new Thickness(1),
                Background = Solid(Argb(0x26, 0xFB, 0xBF, 0x24)), BorderBrush = Solid(Argb(0x66, 0xFB, 0xBF, 0x24)), Visibility = Visibility.Collapsed,
                Child = Text("PAUSED", 15, FontWeights.Bold, Solid(Rgb(0xFB, 0xBF, 0x24)))
            };
            mid.Children.Add(pausedBadge);
            Grid.SetColumnSpan(mid, 3);
            g.Children.Add(mid);

            var stats = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            string[] labels = { "UPDATES / S", "HID WRITE", "ZONES" };
            for (int i = 0; i < 3; i++)
            {
                var s = new StackPanel { Margin = new Thickness(i == 0 ? 0 : 46, 0, 0, 0) };
                statValue[i] = Text("\u2013", 30, FontWeights.SemiBold, White);
                statValue[i].HorizontalAlignment = HorizontalAlignment.Right;
                statLabel[i] = Text(labels[i], 11.5, FontWeights.SemiBold, Grey);
                statLabel[i].HorizontalAlignment = HorizontalAlignment.Right;
                s.Children.Add(statValue[i]);
                s.Children.Add(statLabel[i]);
                stats.Children.Add(s);
            }
            Grid.SetColumn(stats, 2);
            g.Children.Add(stats);
            return g;
        }

        UIElement BuildStage()
        {
            var g = new Grid { ClipToBounds = true };

            stageGlow = new Rectangle { Fill = glowBrush, Opacity = 0.5, IsHitTestVisible = false };
            var mask = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            mask.GradientStops.Add(new GradientStop(Argb(0, 0, 0, 0), 0));
            mask.GradientStops.Add(new GradientStop(Argb(0x38, 0, 0, 0), 0.55));
            mask.GradientStops.Add(new GradientStop(Argb(0xFF, 0, 0, 0), 1));
            mask.Freeze();
            stageGlow.OpacityMask = mask;
            g.Children.Add(stageGlow);

            scene = BuildScenes();
            g.Children.Add(scene);

            textPanel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 10) };
            textShift = new TranslateTransform();
            textPanel.RenderTransform = textShift;
            actIndex = Centered(Text("", 17, FontWeights.SemiBold, Cyan));
            actTitle = Centered(Text("", 80, FontWeights.SemiBold, White));
            actTitle.Margin = new Thickness(0, 10, 0, 0);
            actTitle.Effect = new DropShadowEffect { BlurRadius = 32, ShadowDepth = 0, Opacity = 0.65, Color = Colors.Black };
            actSub = Centered(Text("", 26, FontWeights.Normal, Soft));
            actSub.Margin = new Thickness(0, 10, 0, 0);
            actSub.TextAlignment = TextAlignment.Center;
            actSub.TextWrapping = TextWrapping.Wrap;
            actSub.MaxWidth = 1400;
            actDetail = Centered(Text("", 23, FontWeights.Normal, Cyan));
            actDetail.FontFamily = MonoFont;
            actDetail.Margin = new Thickness(0, 22, 0, 0);
            textPanel.Children.Add(actIndex);
            textPanel.Children.Add(actTitle);
            textPanel.Children.Add(actSub);
            textPanel.Children.Add(actDetail);
            g.Children.Add(textPanel);
            return g;
        }

        Canvas BuildScenes()
        {
            var c = new Canvas { Width = DW, Height = stageH, ClipToBounds = true, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
            sceneBackBrush = new SolidColorBrush(Colors.Black);
            c.Children.Add(new Rectangle { Width = DW, Height = stageH, Fill = sceneBackBrush });

            splitLeftBrush = new SolidColorBrush(SplitL[0]);
            splitRightBrush = new SolidColorBrush(SplitR[0]);
            splitLeft = new Rectangle { Width = DW / 2, Height = stageH, Fill = splitLeftBrush };
            splitRight = new Rectangle { Width = DW / 2, Height = stageH, Fill = splitRightBrush };
            Canvas.SetLeft(splitRight, DW / 2);
            c.Children.Add(splitLeft);
            c.Children.Add(splitRight);

            sweepWidth = DW * 0.16;
            var sb = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
            double[] offsets = { 0, 0.3, 0.5, 0.7, 1 };
            sweepStops = new GradientStop[offsets.Length];
            for (int i = 0; i < offsets.Length; i++) { sweepStops[i] = new GradientStop(Colors.Transparent, offsets[i]); sb.GradientStops.Add(sweepStops[i]); }
            sweep = new Rectangle { Width = sweepWidth, Height = stageH, Fill = sb };
            c.Children.Add(sweep);

            var rb = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5), SpreadMethod = GradientSpreadMethod.Repeat };
            for (int i = 0; i <= 6; i++) rb.GradientStops.Add(new GradientStop(HsvColor(i * 60, 1, 1), i / 6.0));
            rainbowShift = new TranslateTransform();
            rb.RelativeTransform = rainbowShift;
            rainbow = new Rectangle { Width = DW, Height = stageH, Fill = rb };
            c.Children.Add(rainbow);

            blobSize = stageH * 1.45;
            blobs = new Ellipse[BlobColors.Length];
            for (int k = 0; k < blobs.Length; k++)
            {
                Color bc = BlobColors[k];
                var rg = new RadialGradientBrush();
                rg.GradientStops.Add(new GradientStop(Argb(255, bc.R, bc.G, bc.B), 0));
                rg.GradientStops.Add(new GradientStop(Argb(215, bc.R, bc.G, bc.B), 0.5));
                rg.GradientStops.Add(new GradientStop(Argb(0, bc.R, bc.G, bc.B), 1));
                rg.Freeze();
                blobs[k] = new Ellipse { Width = blobSize, Height = blobSize, Fill = rg };
                c.Children.Add(blobs[k]);
            }
            return c;
        }

        UIElement BuildKeyboardRow()
        {
            var g = new Grid();
            g.Children.Add(new Viewbox { Stretch = Stretch.Uniform, Child = BuildKeyboard(), Margin = new Thickness(0, 36, 0, 54) });
            caption = Text("Live mirror of the exact colours being sent to the keyboard", 14, FontWeights.Normal, Dim);
            caption.HorizontalAlignment = HorizontalAlignment.Center;
            caption.VerticalAlignment = VerticalAlignment.Bottom;
            caption.Margin = new Thickness(0, 0, 0, 18);
            g.Children.Add(caption);
            return g;
        }

        Canvas BuildKeyboard()
        {
            double w = (KeysW + 2 * Pad) * U, h = (KeysH + 2 * Pad) * U;
            var c = new Canvas { Width = w, Height = h };

            var halo = new Rectangle { Width = w + 2.4 * U, Height = h + 1.0 * U, Fill = glowBrush, Opacity = 0.55, IsHitTestVisible = false };
            var haloMask = new RadialGradientBrush(Argb(255, 0, 0, 0), Argb(0, 0, 0, 0));
            haloMask.Freeze();
            halo.OpacityMask = haloMask;
            Canvas.SetLeft(halo, -1.2 * U);
            Canvas.SetTop(halo, -0.5 * U);
            c.Children.Add(halo);

            var bodyFill = new LinearGradientBrush(Rgb(0x1A, 0x1C, 0x22), Rgb(0x0B, 0x0C, 0x0F), 90);
            bodyFill.Freeze();
            c.Children.Add(new Border { Width = w, Height = h, CornerRadius = new CornerRadius(0.32 * U), Background = bodyFill, BorderBrush = Solid(Rgb(0x2C, 0x30, 0x39)), BorderThickness = new Thickness(2) });

            var light = new Rectangle { Width = (KeysW + 0.1) * U, Height = (KeysH + 0.1) * U, Fill = bandBrush, RadiusX = 0.12 * U, RadiusY = 0.12 * U, Opacity = perKey ? 0.3 : 0.9 };
            Canvas.SetLeft(light, (Pad - 0.05) * U);
            Canvas.SetTop(light, (Pad - 0.05) * U);
            c.Children.Add(light);

            keyFill = new LinearGradientBrush(Rgb(0x2A, 0x2D, 0x35), Rgb(0x1A, 0x1C, 0x22), 90);
            keyFill.Freeze();

            // A Legion-style 15" layout: function row, main block, numpad. Widths in keys.
            const double fy = 0, fh = 0.72, y = 0.86, nx = 15.35;
            double x = 0;
            AddKey(c, "Esc", x, fy, 1, fh); x += 1;
            for (int i = 1; i <= 12; i++) { AddKey(c, "F" + i, x, fy, 1, fh); x += 1; }
            AddKey(c, "Ins", x, fy, 1, fh); x += 1;
            AddKey(c, "Del", x, fy, 1, fh);
            string[] nav = { "Home", "End", "PgUp", "PgDn" };
            for (int i = 0; i < nav.Length; i++) AddKey(c, nav[i], nx + i, fy, 1, fh);

            AddRow(c, 0, y, new[] { "`", "1", "2", "3", "4", "5", "6", "7", "8", "9", "0", "-", "=", "Backspace" },
                new[] { 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 2.0 });
            AddRow(c, 0, y + 1, new[] { "Tab", "Q", "W", "E", "R", "T", "Y", "U", "I", "O", "P", "[", "]", "\\" },
                new[] { 1.5, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1.5 });
            AddRow(c, 0, y + 2, new[] { "Caps", "A", "S", "D", "F", "G", "H", "J", "K", "L", ";", "'", "Enter" },
                new[] { 1.75, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 2.25 });
            AddRow(c, 0, y + 3, new[] { "Shift", "Z", "X", "C", "V", "B", "N", "M", ",", ".", "/", "Shift", "\u2191" },
                new[] { 2.25, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1.75, 1 });
            AddRow(c, 0, y + 4, new[] { "Ctrl", "Fn", "Win", "Alt", "", "Alt", "Ctrl", "\u2190", "\u2193", "\u2192" },
                new[] { 1.25, 1, 1, 1.25, 5.5, 1, 1, 1, 1, 1 });

            AddRow(c, nx, y, new[] { "Num", "/", "*", "\u2212" }, new[] { 1.0, 1, 1, 1 });
            AddRow(c, nx, y + 1, new[] { "7", "8", "9" }, new[] { 1.0, 1, 1 });
            AddKey(c, "+", nx + 3, y + 1, 1, 2);
            AddRow(c, nx, y + 2, new[] { "4", "5", "6" }, new[] { 1.0, 1, 1 });
            AddRow(c, nx, y + 3, new[] { "1", "2", "3" }, new[] { 1.0, 1, 1 });
            AddKey(c, "Ent", nx + 3, y + 3, 1, 2);
            AddRow(c, nx, y + 4, new[] { "0", "." }, new[] { 2.0, 1 });
            return c;
        }

        void AddRow(Canvas c, double x0, double y, string[] labels, double[] widths)
        {
            double x = x0;
            for (int i = 0; i < labels.Length; i++) { AddKey(c, labels[i], x, y, widths[i], 1); x += widths[i]; }
        }

        void AddKey(Canvas c, string label, double x, double y, double w, double h)
        {
            SolidColorBrush light = zone[ZoneAt((x + w / 2) / KeysW, (y + h / 2) / KeysH)];
            var g = new Grid { Width = (w - 0.1) * U, Height = (h - 0.1) * U };
            Canvas.SetLeft(g, (Pad + x + 0.05) * U);
            Canvas.SetTop(g, (Pad + y + 0.05) * U);
            g.Children.Add(new Rectangle { RadiusX = 0.1 * U, RadiusY = 0.1 * U, Fill = keyFill });
            g.Children.Add(new Rectangle { RadiusX = 0.1 * U, RadiusY = 0.1 * U, Fill = light, Opacity = perKey ? 0.5 : 0.14 });
            if (label.Length > 0)
            {
                double size = label.Length == 1 ? 0.3 * U : (label.Length <= 3 ? 0.21 * U : 0.18 * U);
                if (h < 1 && label.Length > 1) size = 0.18 * U;
                g.Children.Add(new TextBlock
                {
                    Text = label, Foreground = light, FontSize = size, FontWeight = FontWeights.SemiBold, FontFamily = UiFont,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                });
            }
            c.Children.Add(g);
        }

        int ZoneAt(double f, double row)
        {
            int best = 0;
            double nearest = double.MaxValue;
            for (int i = 0; i < n; i++)
            {
                double dx = (frac[i] - f) * KeysW, dy = perKey ? (rowOf[i] - row) * KeysH : 0, d = dx * dx + dy * dy;
                if (d < nearest) { nearest = d; best = i; }
            }
            return best;
        }

        UIElement BuildFooter()
        {
            var g = new Grid { Margin = new Thickness(58, 6, 58, 26) };
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            int count = ShowTimeline.Acts.Length;
            var steps = new UniformGrid { Rows = 1, Columns = count, VerticalAlignment = VerticalAlignment.Center };
            progress = new ScaleTransform[count];
            stepLabel = new TextBlock[count];
            Brush accent = Accent(false), track = Solid(Rgb(0x1E, 0x22, 0x2B));
            for (int j = 0; j < count; j++)
            {
                var cell = new StackPanel { Margin = new Thickness(6, 0, 6, 0) };
                var bar = new Grid { Height = 5 };
                bar.Children.Add(new Border { CornerRadius = new CornerRadius(2.5), Background = track });
                progress[j] = new ScaleTransform(0, 1);
                bar.Children.Add(new Rectangle { RadiusX = 2.5, RadiusY = 2.5, Fill = accent, RenderTransform = progress[j], RenderTransformOrigin = new Point(0, 0.5) });
                cell.Children.Add(bar);
                stepLabel[j] = Text(ShowTimeline.Acts[j].Label, 14, FontWeights.Normal, Dim);
                stepLabel[j].Margin = new Thickness(0, 10, 0, 0);
                cell.Children.Add(stepLabel[j]);
                steps.Children.Add(cell);
            }
            g.Children.Add(steps);

            var bottom = new Grid { Margin = new Thickness(6, 0, 6, 0) };
            bottom.Children.Add(Text(director.DeviceText, 13, FontWeights.Normal, Dim));
            TextBlock hint = Text("\u2190  \u2192  skip          Space  pause          Esc  exit", 13, FontWeights.Normal, Dim);
            hint.HorizontalAlignment = HorizontalAlignment.Right;
            bottom.Children.Add(hint);
            Grid.SetRow(bottom, 1);
            g.Children.Add(bottom);
            return g;
        }

        // ================================================================== per frame

        void OnRendering(object sender, EventArgs e)
        {
            if (closing) return;
            double t = clock.Now;
            if (t >= ShowTimeline.Total) { closing = true; Close(); return; }
            double local;
            int act = ShowTimeline.ActAt(t, out local);
            ShowAct a = ShowTimeline.Acts[act];

            // the colours the light thread just sent to the keyboard
            director.CopyColors(colors);
            bool changed = firstFrame;
            for (int i = 0; i < n; i++)
            {
                int o = i * 3;
                if (!firstFrame && colors[o] == shown[o] && colors[o + 1] == shown[o + 1] && colors[o + 2] == shown[o + 2]) continue;
                shown[o] = colors[o]; shown[o + 1] = colors[o + 1]; shown[o + 2] = colors[o + 2];
                Color col = Color.FromRgb(colors[o], colors[o + 1], colors[o + 2]);
                zone[i].Color = col;
                changed = true;
                if (!perKey) SetColumn(slot[i], col);
            }
            if (perKey && changed)
            {
                Array.Clear(columnSum, 0, columnSum.Length);
                for (int i = 0; i < n; i++)
                {
                    int s = slot[i] * 4, o = i * 3;
                    columnSum[s] += colors[o]; columnSum[s + 1] += colors[o + 1]; columnSum[s + 2] += colors[o + 2]; columnSum[s + 3]++;
                }
                for (int k = 0; k < columns; k++)
                {
                    int s = k * 4, c = Math.Max(1, columnSum[s + 3]);
                    SetColumn(k, Rgb(columnSum[s] / c, columnSum[s + 1] / c, columnSum[s + 2] / c));
                }
            }
            firstFrame = false;

            if (act != lastAct) EnterAct(act);

            if (a.Live) UpdateScene(local, t);
            else
            {
                textPanel.Opacity = ShowEffects.Smooth(0, 0.5, local) * (1 - ShowEffects.Smooth(a.Duration - 0.35, a.Duration, local));
                textShift.Y = 18 * (1 - ShowEffects.EaseOut(ShowEffects.Clamp(local / 0.7)));
                string d = ShowEffects.Detail(act, local, n, perKey ? "light" : "zone");
                if (d != lastDetail) { actDetail.Text = d; lastDetail = d; }
            }

            for (int j = 0; j < progress.Length; j++)
            {
                double p = j < act ? 1 : (j > act ? 0 : ShowEffects.Clamp(local / ShowTimeline.Acts[j].Duration));
                if (Math.Abs(progress[j].ScaleX - p) > 0.0005) progress[j].ScaleX = p;
            }

            double fadeIn = 1 - ShowEffects.Smooth(0, 0.8, t);
            double fadeOut = ShowEffects.Smooth(ShowTimeline.Total - 0.9, ShowTimeline.Total - 0.05, t);
            overlay.Opacity = Math.Max(fadeIn, fadeOut);

            int tick = Environment.TickCount;
            if (tick - lastStatTick >= 250) { lastStatTick = tick; UpdateStats(a.Live); }
            if (!cursorHidden && tick - lastMouseTick > 1500) { Cursor = Cursors.None; cursorHidden = true; }
        }

        void SetColumn(int k, Color col)
        {
            glowStops[k].Color = col;
            bandStopsA[k].Color = col;
            bandStopsB[k].Color = col;
        }

        void EnterAct(int act)
        {
            lastAct = act;
            lastScene = -1;
            lastDetail = null;
            ShowAct a = ShowTimeline.Acts[act];
            actIndex.Text = (act + 1).ToString("00") + "  /  " + ShowTimeline.Acts.Length.ToString("00");
            actTitle.Text = director.Fit(a.Title);
            actSub.Text = director.Fit(a.Subtitle);
            Visibility live = a.Live ? Visibility.Visible : Visibility.Collapsed;
            Visibility notLive = a.Live ? Visibility.Collapsed : Visibility.Visible;
            textPanel.Visibility = notLive;
            stageGlow.Visibility = notLive;
            scene.Visibility = live;
            livePill.Visibility = live;
            statLabel[2].Text = a.Live ? "SCREEN \u2192 KEYS" : perKey ? "LIGHTS" : "ZONES";
            for (int j = 0; j < stepLabel.Length; j++) stepLabel[j].Foreground = j == act ? White : (j < act ? Grey : Dim);
            UpdateStats(a.Live);
        }

        void UpdateStats(bool live)
        {
            statValue[0].Text = director.DeviceOk ? director.Rate.ToString() : "\u2013";
            float hid = director.HidMs;
            statValue[1].Text = hid > 0 ? hid.ToString("0.0") + " ms" : "\u2013";
            if (live)
            {
                float lat = director.LatencyMs;
                statValue[2].Text = director.CaptureLive && lat > 0 ? lat.ToString("0") + " ms" : "\u2013";
            }
            else statValue[2].Text = n.ToString();
            pausedBadge.Visibility = started && clock.Paused ? Visibility.Visible : Visibility.Collapsed;
            if (!director.DeviceOk) caption.Text = "The keyboard is not responding";
            if (!stallReported && director.SecondsSinceHeartbeat > 1.5)
            {
                stallReported = true;
                Log.Write("showcase: light thread stalled while " + director.Phase);
            }
        }

        void UpdateScene(double local, double t)
        {
            int count = ShowTimeline.SceneNames.Length;
            int s = Math.Min(count - 1, (int)(local / ShowTimeline.SceneLength));
            double sl = local - s * ShowTimeline.SceneLength;
            if (s != lastScene)
            {
                lastScene = s;
                splitLeft.Visibility = splitRight.Visibility = s == 0 ? Visibility.Visible : Visibility.Collapsed;
                sweep.Visibility = s == 1 ? Visibility.Visible : Visibility.Collapsed;
                rainbow.Visibility = s == 2 ? Visibility.Visible : Visibility.Collapsed;
                foreach (Ellipse b in blobs) b.Visibility = s == 3 ? Visibility.Visible : Visibility.Collapsed;
                sceneBackBrush.Color = s == 3 ? Rgb(0x06, 0x09, 0x16) : Colors.Black;
                liveText.Text = "Screen \u2192 keyboard      " + (s + 1) + " / " + count + "  \u00B7  " + ShowTimeline.SceneNames[s];
            }
            liveDot.Opacity = 0.45 + 0.55 * (0.5 + 0.5 * Math.Sin(t * 5));

            switch (s)
            {
                case 0: // two halves, swapping colour pairs every 1.5 s (hard cuts show how fast the keys follow)
                    {
                        int p = (int)(sl / 1.5) % SplitL.Length;
                        splitLeftBrush.Color = SplitL[p];
                        splitRightBrush.Color = SplitR[p];
                        break;
                    }
                case 1: // a bar of light sweeping across, twice there and back
                    {
                        double cx = DW * (0.07 + 0.86 * (0.5 - 0.5 * Math.Cos(2 * Math.PI * sl / 3.0)));
                        Canvas.SetLeft(sweep, cx - sweepWidth / 2);
                        Color c = HsvColor(195 + sl * 30, 0.9, 1);
                        Color core = Rgb(Lift(c.R), Lift(c.G), Lift(c.B));
                        sweepStops[0].Color = Argb(0, c.R, c.G, c.B);
                        sweepStops[1].Color = c;
                        sweepStops[2].Color = core;
                        sweepStops[3].Color = c;
                        sweepStops[4].Color = Argb(0, c.R, c.G, c.B);
                        break;
                    }
                case 2: // a rainbow scrolling to the left
                    rainbowShift.X = -((sl * 0.22) % 1.0);
                    break;
                default: // soft colour blobs drifting, like an animated wallpaper
                    for (int k = 0; k < blobs.Length; k++)
                    {
                        double bx = DW * (0.5 + 0.36 * Math.Sin(sl * BlobFx[k] + BlobPx[k]));
                        double by = stageH * (0.5 + 0.3 * Math.Sin(sl * BlobFy[k] + BlobPy[k]));
                        Canvas.SetLeft(blobs[k], bx - blobSize / 2);
                        Canvas.SetTop(blobs[k], by - blobSize / 2);
                    }
                    break;
            }
        }

        // ================================================================== input

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Escape:
                    closing = true; Close(); e.Handled = true; break;
                case Key.Right:
                case Key.PageDown:   // presentation clickers send PageDown / PageUp
                    clock.Seek(ShowTimeline.NextStop(clock.Now)); e.Handled = true; break;
                case Key.Left:
                case Key.PageUp:
                    clock.Seek(ShowTimeline.PrevStop(clock.Now)); e.Handled = true; break;
                case Key.Space:
                    if (clock.Paused) clock.Start(); else clock.Pause();
                    e.Handled = true; break;
                case Key.Home:
                    clock.Seek(0); e.Handled = true; break;
            }
            base.OnPreviewKeyDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Point p = e.GetPosition(this);
            if (p == lastMouse) return;
            lastMouse = p;
            lastMouseTick = Environment.TickCount;
            if (cursorHidden) { Cursor = null; cursorHidden = false; }
        }

        protected override void OnClosed(EventArgs e)
        {
            CompositionTarget.Rendering -= OnRendering;
            base.OnClosed(e);
        }

        // ================================================================== helpers

        static Color Rgb(int r, int g, int b) { return Color.FromRgb((byte)r, (byte)g, (byte)b); }
        static Color Argb(int a, int r, int g, int b) { return Color.FromArgb((byte)a, (byte)r, (byte)g, (byte)b); }
        static int Lift(byte v) { return (int)(v + (255 - v) * 0.55); }

        static Color HsvColor(double h, double s, double v)
        {
            double r, g, b;
            ShowEffects.Hsv(h, s, v, out r, out g, out b);
            return Rgb((int)(r * 255 + 0.5), (int)(g * 255 + 0.5), (int)(b * 255 + 0.5));
        }

        static SolidColorBrush Solid(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        static LinearGradientBrush Accent(bool vertical)
        {
            var b = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = vertical ? new Point(0, 1) : new Point(1, 0) };
            b.GradientStops.Add(new GradientStop(Rgb(0x22, 0xD3, 0xEE), 0));
            b.GradientStops.Add(new GradientStop(Rgb(0x81, 0x8C, 0xF8), 0.5));
            b.GradientStops.Add(new GradientStop(Rgb(0xF4, 0x72, 0xB6), 1));
            b.Freeze();
            return b;
        }

        static TextBlock Text(string s, double size, FontWeight weight, Brush brush)
        {
            return new TextBlock { Text = s, FontSize = size, FontWeight = weight, Foreground = brush, FontFamily = UiFont };
        }

        static TextBlock Centered(TextBlock t)
        {
            t.HorizontalAlignment = HorizontalAlignment.Center;
            return t;
        }
    }
}
