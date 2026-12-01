using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using FlashTest.Core.Themes;

namespace FlashTest.App;

/// <summary>
/// Lightweight pooled particle renderer driving seasonal and atmospheric weather effects
/// on an overlay WPF <see cref="Canvas"/> without per-frame object allocations.
/// </summary>
internal sealed class WeatherParticleEngine
{
    private const int ParticleCount = 40;

    private readonly Canvas _canvas;
    private readonly Random _rng = new(2026);
    private readonly List<Particle> _particles = new(ParticleCount);

    private WeatherEffectKind _currentEffect = WeatherEffectKind.None;
    private bool _isLight;
    private bool _isEnabled = true;
    private double _lastTimeSeconds;

    public WeatherParticleEngine(Canvas canvas)
    {
        _canvas = canvas;
    }

    public void Configure(WeatherEffectKind effect, bool isLight, bool isEnabled)
    {
        bool changed = _currentEffect != effect || _isLight != isLight || _isEnabled != isEnabled;
        _currentEffect = effect;
        _isLight = isLight;
        _isEnabled = isEnabled;

        if (!changed)
            return;

        RebuildParticles();
    }

    public void Update(double elapsedSeconds, double width, double height)
    {
        if (!_isEnabled || _currentEffect == WeatherEffectKind.None || _particles.Count == 0)
            return;

        double dt = _lastTimeSeconds <= 0
            ? 0.033
            : Math.Clamp(elapsedSeconds - _lastTimeSeconds, 0.005, 0.08);
        _lastTimeSeconds = elapsedSeconds;

        double w = Math.Max(900, width);
        double h = Math.Max(650, height);

        for (int i = 0; i < _particles.Count; i++)
        {
            var p = _particles[i];
            double sway = Math.Sin(elapsedSeconds * p.SwayFreq + p.Phase) * p.SwayAmp;

            p.X += (p.Vx + sway) * dt;
            p.Y += p.Vy * dt;
            p.Angle += p.Spin * dt;

            if (p.Vy > 0 && p.Y > h + 30)
            {
                p.Y = -24;
                p.X = _rng.NextDouble() * w;
            }
            else if (p.Vy < 0 && p.Y < -30)
            {
                p.Y = h + 24;
                p.X = _rng.NextDouble() * w;
            }
            else if (Math.Abs(p.Vy) < 1)
            {
                // Twinkling starfields gently wrap horizontally
                if (p.X > w + 20) p.X = -16;
                if (p.X < -20) p.X = w + 16;
            }

            if (p.X > w + 40) p.X = -30;
            if (p.X < -40) p.X = w + 30;

            p.Translate.X = p.X;
            p.Translate.Y = p.Y;
            if (p.Rotate != null)
            {
                p.Rotate.Angle = p.Angle;
            }

            if (p.PulseSpeed > 0)
            {
                double pulse = 0.55 + 0.45 * Math.Sin(elapsedSeconds * p.PulseSpeed + p.Phase);
                p.Visual.Opacity = p.BaseOpacity * pulse;
            }
        }
    }

    private void RebuildParticles()
    {
        _canvas.Children.Clear();
        _particles.Clear();
        _lastTimeSeconds = 0;

        if (!_isEnabled || _currentEffect == WeatherEffectKind.None)
        {
            _canvas.Visibility = Visibility.Collapsed;
            return;
        }

        _canvas.Visibility = Visibility.Visible;
        double w = Math.Max(1100, _canvas.ActualWidth);
        double h = Math.Max(750, _canvas.ActualHeight);

        for (int i = 0; i < ParticleCount; i++)
        {
            var p = CreateParticle(i, w, h);
            _particles.Add(p);
            _canvas.Children.Add(p.Visual);
        }
    }

    private Particle CreateParticle(int index, double width, double height)
    {
        double x = _rng.NextDouble() * width;
        double y = _rng.NextDouble() * height;
        double phase = _rng.NextDouble() * Math.PI * 2.0;

        return _currentEffect switch
        {
            WeatherEffectKind.Snow => CreateSnowParticle(x, y, phase),
            WeatherEffectKind.RainAndPetals => index % 4 == 0
                ? CreatePetalParticle(x, y, phase)
                : CreateRainParticle(x, y, phase),
            WeatherEffectKind.SunMotes => CreateMoteParticle(
                x, y, phase,
                _isLight
                    ? [Color.FromArgb(165, 245, 158, 11), Color.FromArgb(150, 217, 119, 6), Color.FromArgb(155, 250, 204, 21)]
                    : [Color.FromArgb(190, 253, 224, 71), Color.FromArgb(170, 251, 191, 36), Color.FromArgb(150, 254, 240, 138)],
                vyMin: -28, vyMax: -10, minSize: 4, maxSize: 10),
            WeatherEffectKind.AutumnLeaves => CreateLeafParticle(x, y, phase),
            WeatherEffectKind.AuroraStars => CreateStarParticle(
                x, y, phase,
                _isLight
                    ? [Color.FromArgb(145, 15, 118, 110), Color.FromArgb(135, 147, 51, 234), Color.FromArgb(135, 5, 150, 105)]
                    : [Color.FromArgb(190, 94, 234, 212), Color.FromArgb(175, 192, 132, 252), Color.FromArgb(180, 52, 211, 153)]),
            WeatherEffectKind.NeonSparks => CreateSparkParticle(x, y, phase),
            WeatherEffectKind.CosmicStars => CreateStarParticle(
                x, y, phase,
                _isLight
                    ? [Color.FromArgb(145, 79, 70, 229), Color.FromArgb(135, 124, 58, 237), Color.FromArgb(130, 59, 130, 246)]
                    : [Color.FromArgb(205, 224, 231, 255), Color.FromArgb(180, 196, 181, 253), Color.FromArgb(175, 165, 180, 252)]),
            WeatherEffectKind.OceanBubbles => CreateBubbleParticle(x, y, phase),
            WeatherEffectKind.Embers => CreateMoteParticle(
                x, y, phase,
                _isLight
                    ? [Color.FromArgb(165, 225, 29, 72), Color.FromArgb(155, 234, 88, 12), Color.FromArgb(150, 245, 158, 11)]
                    : [Color.FromArgb(200, 251, 113, 133), Color.FromArgb(195, 251, 146, 60), Color.FromArgb(190, 251, 191, 36)],
                vyMin: -58, vyMax: -24, minSize: 3, maxSize: 7.5),
            WeatherEffectKind.Fireplace => index % 3 == 0
                ? CreateFireplaceFlameParticle(x, height, phase)
                : CreateMoteParticle(
                    x, y, phase,
                    _isLight
                        ? [Color.FromArgb(175, 234, 88, 12), Color.FromArgb(170, 220, 38, 38), Color.FromArgb(165, 245, 158, 11)]
                        : [Color.FromArgb(220, 251, 146, 60), Color.FromArgb(215, 251, 191, 36), Color.FromArgb(200, 248, 113, 113)],
                    vyMin: -72, vyMax: -34, minSize: 3.5, maxSize: 8),
            WeatherEffectKind.Aquarium => index % 3 == 0
                ? CreateFishParticle(x, y, phase, index % 2 == 0)
                : CreateBubbleParticle(x, y, phase),
            WeatherEffectKind.Bonsai => index % 2 == 0
                ? CreateBonsaiLeafParticle(x, y, phase, isBlossom: true)
                : CreateBonsaiLeafParticle(x, y, phase, isBlossom: false),
            _ => CreateSnowParticle(x, y, phase)
        };
    }

    private Particle CreateSnowParticle(double x, double y, double phase)
    {
        double size = 3.2 + _rng.NextDouble() * 5.8;
        var brush = FreezeBrush(_isLight
            ? Color.FromArgb(175, 56, 189, 248)
            : Color.FromArgb(215, 232, 244, 255));
        var shape = new Ellipse
        {
            Width = size,
            Height = size,
            Fill = brush,
            Stroke = _isLight ? FreezeBrush(Color.FromArgb(195, 255, 255, 255)) : null,
            StrokeThickness = _isLight ? 1 : 0
        };

        return Attach(shape, x, y, vx: -6 + _rng.NextDouble() * 12, vy: 28 + _rng.NextDouble() * 44,
            swayFreq: 0.9 + _rng.NextDouble() * 1.1, swayAmp: 14 + _rng.NextDouble() * 18,
            spin: 0, baseOpacity: 0.35 + _rng.NextDouble() * 0.55, pulseSpeed: 0.8, phase: phase);
    }

    private Particle CreateRainParticle(double x, double y, double phase)
    {
        double len = 14 + _rng.NextDouble() * 16;
        var brush = FreezeBrush(_isLight
            ? Color.FromArgb(120, 2, 132, 199)
            : Color.FromArgb(145, 125, 211, 252));
        var shape = new Rectangle
        {
            Width = 1.8,
            Height = len,
            RadiusX = 1,
            RadiusY = 1,
            Fill = brush
        };

        return Attach(shape, x, y, vx: -42, vy: 260 + _rng.NextDouble() * 160,
            swayFreq: 0, swayAmp: 0, spin: 0, angle: 12,
            baseOpacity: 0.28 + _rng.NextDouble() * 0.42, pulseSpeed: 0, phase: phase);
    }

    private Particle CreatePetalParticle(double x, double y, double phase)
    {
        double w = 7 + _rng.NextDouble() * 6;
        var color = _isLight
            ? Color.FromArgb(180, 236, 72, 153)
            : Color.FromArgb(190, 249, 168, 212);
        var shape = new Ellipse
        {
            Width = w,
            Height = w * 0.52,
            Fill = FreezeBrush(color)
        };

        return Attach(shape, x, y, vx: 12 + _rng.NextDouble() * 18, vy: 36 + _rng.NextDouble() * 28,
            swayFreq: 1.4 + _rng.NextDouble(), swayAmp: 26, spin: -45 + _rng.NextDouble() * 90,
            baseOpacity: 0.45 + _rng.NextDouble() * 0.4, pulseSpeed: 0, phase: phase);
    }

    private Particle CreateLeafParticle(double x, double y, double phase)
    {
        Color[] colors = _isLight
            ? [Color.FromArgb(190, 234, 88, 12), Color.FromArgb(185, 220, 38, 38), Color.FromArgb(185, 217, 119, 6)]
            : [Color.FromArgb(200, 251, 146, 60), Color.FromArgb(195, 248, 113, 113), Color.FromArgb(195, 251, 191, 36)];

        double size = 9 + _rng.NextDouble() * 7;
        double half = size * 0.5;
        var leafGeometry = new StreamGeometry();
        using (var ctx = leafGeometry.Open())
        {
            ctx.BeginFigure(new Point(0, half), isFilled: true, isClosed: true);
            ctx.QuadraticBezierTo(new Point(half, 0), new Point(size, half), isStroked: false, isSmoothJoin: false);
            ctx.QuadraticBezierTo(new Point(half, size), new Point(0, half), isStroked: false, isSmoothJoin: false);
        }
        leafGeometry.Freeze();

        var shape = new System.Windows.Shapes.Path
        {
            Data = leafGeometry,
            Fill = FreezeBrush(colors[_rng.Next(colors.Length)])
        };

        return Attach(shape, x, y, vx: 10 + _rng.NextDouble() * 24, vy: 34 + _rng.NextDouble() * 34,
            swayFreq: 1.1 + _rng.NextDouble() * 0.9, swayAmp: 28 + _rng.NextDouble() * 20,
            spin: -65 + _rng.NextDouble() * 130, baseOpacity: 0.50 + _rng.NextDouble() * 0.40,
            pulseSpeed: 0, phase: phase);
    }

    private Particle CreateMoteParticle(
        double x, double y, double phase, Color[] palette,
        double vyMin, double vyMax, double minSize, double maxSize)
    {
        double size = minSize + _rng.NextDouble() * (maxSize - minSize);
        var shape = new Ellipse
        {
            Width = size,
            Height = size,
            Fill = FreezeBrush(palette[_rng.Next(palette.Length)])
        };

        double vy = vyMin + _rng.NextDouble() * (vyMax - vyMin);
        return Attach(shape, x, y, vx: -10 + _rng.NextDouble() * 20, vy: vy,
            swayFreq: 0.8 + _rng.NextDouble() * 1.3, swayAmp: 16 + _rng.NextDouble() * 18,
            spin: 0, baseOpacity: 0.45 + _rng.NextDouble() * 0.45,
            pulseSpeed: 1.4 + _rng.NextDouble() * 1.8, phase: phase);
    }

    private Particle CreateStarParticle(double x, double y, double phase, Color[] palette)
    {
        double size = 2.5 + _rng.NextDouble() * 4.5;
        var shape = new Ellipse
        {
            Width = size,
            Height = size,
            Fill = FreezeBrush(palette[_rng.Next(palette.Length)])
        };

        return Attach(shape, x, y, vx: 3 + _rng.NextDouble() * 7, vy: 0,
            swayFreq: 0.4, swayAmp: 3, spin: 0,
            baseOpacity: 0.35 + _rng.NextDouble() * 0.60,
            pulseSpeed: 1.2 + _rng.NextDouble() * 2.4, phase: phase);
    }

    private Particle CreateSparkParticle(double x, double y, double phase)
    {
        Color[] colors = _isLight
            ? [Color.FromArgb(165, 219, 39, 119), Color.FromArgb(165, 8, 145, 178), Color.FromArgb(160, 147, 51, 234)]
            : [Color.FromArgb(205, 244, 114, 182), Color.FromArgb(205, 34, 211, 238), Color.FromArgb(195, 192, 132, 252)];

        double len = 8 + _rng.NextDouble() * 12;
        var shape = new Rectangle
        {
            Width = 2.4,
            Height = len,
            RadiusX = 1.2,
            RadiusY = 1.2,
            Fill = FreezeBrush(colors[_rng.Next(colors.Length)])
        };

        return Attach(shape, x, y, vx: 22 + _rng.NextDouble() * 30, vy: -75 - _rng.NextDouble() * 75,
            swayFreq: 1.5, swayAmp: 14, spin: 0, angle: 16,
            baseOpacity: 0.40 + _rng.NextDouble() * 0.50,
            pulseSpeed: 2.2 + _rng.NextDouble() * 2.0, phase: phase);
    }

    private Particle CreateBubbleParticle(double x, double y, double phase)
    {
        double size = 6 + _rng.NextDouble() * 13;
        var stroke = FreezeBrush(_isLight
            ? Color.FromArgb(150, 8, 145, 178)
            : Color.FromArgb(175, 103, 232, 249));
        var fill = FreezeBrush(_isLight
            ? Color.FromArgb(35, 6, 182, 212)
            : Color.FromArgb(28, 103, 232, 249));

        var shape = new Ellipse
        {
            Width = size,
            Height = size,
            Fill = fill,
            Stroke = stroke,
            StrokeThickness = 1.2
        };

        return Attach(shape, x, y, vx: -5 + _rng.NextDouble() * 10, vy: -26 - _rng.NextDouble() * 34,
            swayFreq: 1.0 + _rng.NextDouble(), swayAmp: 14, spin: 0,
            baseOpacity: 0.35 + _rng.NextDouble() * 0.45, pulseSpeed: 0.6, phase: phase);
    }

    private Particle CreateFireplaceFlameParticle(double x, double height, double phase)
    {
        Color[] flameColors = _isLight
            ? [Color.FromArgb(145, 234, 88, 12), Color.FromArgb(140, 245, 158, 11), Color.FromArgb(135, 220, 38, 38)]
            : [Color.FromArgb(175, 251, 146, 60), Color.FromArgb(165, 251, 191, 36), Color.FromArgb(160, 239, 68, 68)];

        double w = 14 + _rng.NextDouble() * 16;
        double h = w * 1.65;
        var flameGeometry = new StreamGeometry();
        using (var ctx = flameGeometry.Open())
        {
            ctx.BeginFigure(new Point(w * 0.5, 0), isFilled: true, isClosed: true);
            ctx.QuadraticBezierTo(new Point(w, h * 0.55), new Point(w * 0.5, h), isStroked: false, isSmoothJoin: false);
            ctx.QuadraticBezierTo(new Point(0, h * 0.55), new Point(w * 0.5, 0), isStroked: false, isSmoothJoin: false);
        }
        flameGeometry.Freeze();

        var shape = new System.Windows.Shapes.Path
        {
            Data = flameGeometry,
            Fill = FreezeBrush(flameColors[_rng.Next(flameColors.Length)])
        };

        double y = height - h * 0.6 - _rng.NextDouble() * (height * 0.32);
        return Attach(shape, x, y, vx: -6 + _rng.NextDouble() * 12, vy: -42 - _rng.NextDouble() * 36,
            swayFreq: 2.2 + _rng.NextDouble() * 1.4, swayAmp: 12, spin: 0,
            baseOpacity: 0.32 + _rng.NextDouble() * 0.38, pulseSpeed: 2.8 + _rng.NextDouble() * 2.0, phase: phase);
    }

    private Particle CreateFishParticle(double x, double y, double phase, bool swimRight)
    {
        Color[] fishColors = _isLight
            ? [Color.FromArgb(155, 2, 132, 199), Color.FromArgb(150, 249, 115, 22), Color.FromArgb(145, 13, 148, 136), Color.FromArgb(145, 225, 29, 72)]
            : [Color.FromArgb(165, 56, 189, 248), Color.FromArgb(165, 251, 146, 60), Color.FromArgb(160, 45, 212, 191), Color.FromArgb(160, 251, 113, 133)];

        double len = 22 + _rng.NextDouble() * 16;
        double h = len * 0.48;
        var fishGeometry = new StreamGeometry();
        using (var ctx = fishGeometry.Open())
        {
            if (swimRight)
            {
                ctx.BeginFigure(new Point(len, h * 0.5), isFilled: true, isClosed: true);
                ctx.QuadraticBezierTo(new Point(len * 0.55, 0), new Point(len * 0.25, h * 0.5), isStroked: false, isSmoothJoin: false);
                ctx.LineTo(new Point(0, 0), isStroked: false, isSmoothJoin: false);
                ctx.LineTo(new Point(0, h), isStroked: false, isSmoothJoin: false);
                ctx.LineTo(new Point(len * 0.25, h * 0.5), isStroked: false, isSmoothJoin: false);
                ctx.QuadraticBezierTo(new Point(len * 0.55, h), new Point(len, h * 0.5), isStroked: false, isSmoothJoin: false);
            }
            else
            {
                ctx.BeginFigure(new Point(0, h * 0.5), isFilled: true, isClosed: true);
                ctx.QuadraticBezierTo(new Point(len * 0.45, 0), new Point(len * 0.75, h * 0.5), isStroked: false, isSmoothJoin: false);
                ctx.LineTo(new Point(len, 0), isStroked: false, isSmoothJoin: false);
                ctx.LineTo(new Point(len, h), isStroked: false, isSmoothJoin: false);
                ctx.LineTo(new Point(len * 0.75, h * 0.5), isStroked: false, isSmoothJoin: false);
                ctx.QuadraticBezierTo(new Point(len * 0.45, h), new Point(0, h * 0.5), isStroked: false, isSmoothJoin: false);
            }
        }
        fishGeometry.Freeze();

        var shape = new System.Windows.Shapes.Path
        {
            Data = fishGeometry,
            Fill = FreezeBrush(fishColors[_rng.Next(fishColors.Length)])
        };

        double speed = 28 + _rng.NextDouble() * 34;
        return Attach(shape, x, y, vx: swimRight ? speed : -speed, vy: -3 + _rng.NextDouble() * 6,
            swayFreq: 1.3 + _rng.NextDouble() * 0.8, swayAmp: 6, spin: 0,
            baseOpacity: 0.35 + _rng.NextDouble() * 0.40, pulseSpeed: 0, phase: phase);
    }

    private Particle CreateBonsaiLeafParticle(double x, double y, double phase, bool isBlossom)
    {
        Color[] palette = isBlossom
            ? (_isLight
                ? [Color.FromArgb(175, 236, 72, 153), Color.FromArgb(165, 244, 114, 182)]
                : [Color.FromArgb(185, 249, 168, 212), Color.FromArgb(175, 244, 114, 182)])
            : (_isLight
                ? [Color.FromArgb(165, 21, 128, 61), Color.FromArgb(160, 101, 163, 13)]
                : [Color.FromArgb(185, 74, 222, 128), Color.FromArgb(175, 163, 230, 53)]);

        double size = 7 + _rng.NextDouble() * 5.5;
        double half = size * 0.5;
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(0, half), isFilled: true, isClosed: true);
            ctx.QuadraticBezierTo(new Point(half, 0), new Point(size, half), isStroked: false, isSmoothJoin: false);
            ctx.QuadraticBezierTo(new Point(half, size), new Point(0, half), isStroked: false, isSmoothJoin: false);
        }
        geometry.Freeze();

        var shape = new System.Windows.Shapes.Path
        {
            Data = geometry,
            Fill = FreezeBrush(palette[_rng.Next(palette.Length)])
        };

        return Attach(shape, x, y, vx: 8 + _rng.NextDouble() * 14, vy: 22 + _rng.NextDouble() * 20,
            swayFreq: 0.9 + _rng.NextDouble() * 0.8, swayAmp: 22, spin: -40 + _rng.NextDouble() * 80,
            baseOpacity: 0.42 + _rng.NextDouble() * 0.38, pulseSpeed: 0, phase: phase);
    }

    private static Particle Attach(
        Shape shape, double x, double y,
        double vx, double vy, double swayFreq, double swayAmp, double spin,
        double baseOpacity, double pulseSpeed, double phase, double angle = 0)
    {
        var translate = new TranslateTransform(x, y);
        RotateTransform? rotate = spin != 0 || angle != 0 ? new RotateTransform(angle) : null;

        if (rotate != null)
        {
            var group = new TransformGroup();
            group.Children.Add(rotate);
            group.Children.Add(translate);
            shape.RenderTransform = group;
            shape.RenderTransformOrigin = new Point(0.5, 0.5);
        }
        else
        {
            shape.RenderTransform = translate;
        }

        shape.Opacity = baseOpacity;
        return new Particle(shape, translate, rotate, x, y, vx, vy, swayFreq, swayAmp, spin, angle, baseOpacity, pulseSpeed, phase);
    }

    private static SolidColorBrush FreezeBrush(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }

    private sealed class Particle(
        Shape visual,
        TranslateTransform translate,
        RotateTransform? rotate,
        double x,
        double y,
        double vx,
        double vy,
        double swayFreq,
        double swayAmp,
        double spin,
        double angle,
        double baseOpacity,
        double pulseSpeed,
        double phase)
    {
        public Shape Visual { get; } = visual;
        public TranslateTransform Translate { get; } = translate;
        public RotateTransform? Rotate { get; } = rotate;
        public double X { get; set; } = x;
        public double Y { get; set; } = y;
        public double Vx { get; } = vx;
        public double Vy { get; } = vy;
        public double SwayFreq { get; } = swayFreq;
        public double SwayAmp { get; } = swayAmp;
        public double Spin { get; } = spin;
        public double Angle { get; set; } = angle;
        public double BaseOpacity { get; } = baseOpacity;
        public double PulseSpeed { get; } = pulseSpeed;
        public double Phase { get; } = phase;
    }
}

