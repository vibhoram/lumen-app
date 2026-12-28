// Lumen - touch light on the Liquid Glass rim and adaptive shadow, after Apple's "Meet Liquid Glass" talk:
//  - the glass lights up from within where the pointer is; the glow swells while the button is held and travels
//    along the edge, and the light source swings toward the pointer ("lights move in space on interactions");
//  - the drop shadow reads what is behind the island: stronger over text and busy content, lighter over plain
//    backgrounds, so the glass always keeps its separation.

using System.Windows;
using System.Windows.Threading;
using DIsland.Interop;

namespace DIsland;

public partial class MainWindow
{
    private readonly DispatcherTimer _touchTimer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly DispatcherTimer _shadowTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(900) };
    private double _touchLevel;      // smoothed intensity 0..1
    private bool _touchDrawn;        // the lens currently shows a non-zero glow
    private int _touchX, _touchY;
    private double _lightX = -0.7071, _lightY = -0.7071; // smoothed light direction (rest: top-left)
    private double _shadowBase;
    private double _shadowAdapt = 1;
    private double _shadowAdaptTarget = 1;

    private void WireTouchGlow()
    {
        _touchTimer.Tick += (_, _) => TouchTick();
        _touchTimer.Start();
        _shadowTimer.Tick += (_, _) => AdaptShadow();
        _shadowTimer.Start();
    }

    private void TouchTick()
    {
        if (_gpuBlur is not { LensActive: true } blur || IslandHidden || Root.Opacity < 0.05)
        {
            if (_touchDrawn) { _gpuBlur?.SetTouch(_touchX, _touchY, 0, 60); _touchDrawn = false; }
            _touchLevel = 0;
            return;
        }

        var over = NativeMethods.GetCursorPos(out var pt) && IsCursorOverPill();
        var pressed = over && (NativeMethods.GetAsyncKeyState(0x01) & 0x8000) != 0; // VK_LBUTTON
        // Hover is a faint sheen that follows the pointer; pressing flares it (quick rise, slower fall).
        var target = pressed ? 1.0 : over ? 0.34 : 0.0;
        var k = target > _touchLevel ? 0.38 : 0.13;
        _touchLevel += (target - _touchLevel) * k;
        if (_touchLevel < 0.004 && target == 0) _touchLevel = 0;

        if (over) { _touchX = pt.X; _touchY = pt.Y; }

        var tl = Root.PointToScreen(new Point((BaseWidth - _width.Value) / 2, PillTop));
        var br = Root.PointToScreen(new Point((BaseWidth + _width.Value) / 2, PillTop + _height.Value));

        // The light swings toward the pointer while it is on the glass and eases back to the top-left when it leaves.
        double wantX = -0.7071, wantY = -0.7071;
        if (_touchLevel > 0)
        {
            double dx = _touchX - (tl.X + br.X) / 2, dy = _touchY - (tl.Y + br.Y) / 2;
            var len = Math.Sqrt(dx * dx + dy * dy);
            if (len > 1)
            {
                var w = 0.85 * Math.Min(1, _touchLevel * 1.4);
                wantX = -0.7071 * (1 - w) + dx / len * w;
                wantY = -0.7071 * (1 - w) + dy / len * w;
            }
        }
        var lerp = 0.18;
        var lightMoving = Math.Abs(wantX - _lightX) + Math.Abs(wantY - _lightY) > 0.004;
        if (lightMoving)
        {
            _lightX += (wantX - _lightX) * lerp;
            _lightY += (wantY - _lightY) * lerp;
        }

        if (_touchLevel <= 0 && !lightMoving)
        {
            if (_touchDrawn) { blur.SetTouch(_touchX, _touchY, 0, 60, -2.35f); _touchDrawn = false; }
            return;
        }

        var radius = (float)Math.Clamp((br.Y - tl.Y) * 0.85, 38, 120);
        blur.SetTouch(_touchX, _touchY, (float)_touchLevel, radius, (float)Math.Atan2(_lightY, _lightX));
        _touchDrawn = _touchLevel > 0 || lightMoving;
    }

    /// <summary>Samples a thin strip of what is behind the island's lower edge and tunes the shadow to it.</summary>
    private void AdaptShadow()
    {
        try
        {
            if (IslandHidden || !IsLoaded || _shadowBase < 0.01 || _width.Value < 20 || _height.Value < 10) return;

            var tl = Root.PointToScreen(new Point((BaseWidth - _width.Value) / 2, PillTop));
            var br = Root.PointToScreen(new Point((BaseWidth + _width.Value) / 2, PillTop + _height.Value));
            var w = (int)Math.Clamp((br.X - tl.X) * 0.6, 24, 220);
            var x = (int)((tl.X + br.X) / 2 - w / 2);
            var y = (int)br.Y + 9;
            const int h = 5;

            using var bmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(x, y, 0, 0, new System.Drawing.Size(w, h));
            var data = bmp.LockBits(new System.Drawing.Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            double sum = 0, sumSq = 0;
            var n = 0;
            try
            {
                var row = new byte[w * 4];
                for (var yy = 0; yy < h; yy++)
                {
                    System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + yy * data.Stride, row, 0, row.Length);
                    for (var xx = 0; xx < w; xx++)
                    {
                        var l = (0.0722 * row[xx * 4] + 0.7152 * row[xx * 4 + 1] + 0.2126 * row[xx * 4 + 2]) / 255.0;
                        sum += l; sumSq += l * l; n++;
                    }
                }
            }
            finally { bmp.UnlockBits(data); }
            var mean = sum / n;
            var sd = Math.Sqrt(Math.Max(0, sumSq / n - mean * mean));

            // Dark plain content hides a shadow anyway; brighter or busier content (text!) needs it.
            _shadowAdaptTarget = Math.Clamp(0.55 + 0.75 * Math.Min(1, mean * 1.5) + 0.55 * Math.Min(1, sd * 4), 0.5, 1.6);
        }
        catch (Exception)
        {
            _shadowAdaptTarget = 1; // can't read the screen (secure desktop, locked): neutral
        }

        _shadowAdapt += (_shadowAdaptTarget - _shadowAdapt) * 0.5; // ease so the shadow never pops
        var opacity = Math.Min(1, _shadowBase * _shadowAdapt);
        if (Math.Abs(opacity - _shadow.Opacity) > 0.012) _shadow.Opacity = opacity;
    }
}