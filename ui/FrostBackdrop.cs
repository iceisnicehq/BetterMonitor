// Rounded, clipped frosted surface for the layered agent popover.
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace BetterMonitor
{
    internal sealed class FrostBackdrop : Grid
    {
        private readonly Border _imageLayer;
        private readonly Border _tint;
        private BitmapSource _snapshot;
        private double _cornerRadius = 22;
        private int _transparencyPercent = 35, _blurRadius = 24;
        private bool _enabled;

        public FrostBackdrop()
        {
            IsHitTestVisible = false;
            ClipToBounds = true;
            // A Gaussian kernel fades at the edges. Keep sharp desktop detail
            // from showing through that falloff inside the rounded clip.
            Background = new SolidColorBrush(Color.FromRgb(8, 9, 12));
            _imageLayer = new Border { IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
            _tint = new Border { IsHitTestVisible = false };
            Children.Add(_imageLayer);
            Children.Add(_tint);
            SizeChanged += delegate { UpdateClip(); };
            UpdateSurface();
        }

        public void Configure(bool enabled, int transparencyPercent, int blurRadius, double cornerRadius)
        {
            _enabled = enabled;
            _transparencyPercent = Math.Max(0, Math.Min(85, transparencyPercent));
            _blurRadius = Math.Max(0, Math.Min(60, blurRadius));
            _cornerRadius = Math.Max(0, cornerRadius);
            if (!enabled) SetSnapshot(null);
            UpdateSurface();
            UpdateClip();
        }

        public void SetSnapshot(BitmapSource snapshot)
        {
            _snapshot = snapshot;
            UpdateSurface();
        }

        public void ClearSnapshot()
        {
            SetSnapshot(null);
        }

        private void UpdateSurface()
        {
            _imageLayer.Background = _enabled && _snapshot != null
                ? (Brush)new ImageBrush(_snapshot) { Stretch = Stretch.Fill }
                : null;
            _imageLayer.Effect = _enabled && _snapshot != null && _blurRadius > 0
                ? (Effect)new BlurEffect { Radius = _blurRadius, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance }
                : null;
            byte alpha = _enabled && _snapshot != null ? (byte)Math.Round(255.0 * (100 - _transparencyPercent) / 100.0) : (byte)255;
            _tint.Background = new SolidColorBrush(Color.FromArgb(alpha, 8, 9, 12));
            _tint.Background.Freeze();
        }

        private void UpdateClip()
        {
            Clip = new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight), _cornerRadius, _cornerRadius);
        }
    }
}
