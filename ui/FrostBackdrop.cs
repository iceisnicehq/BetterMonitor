using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace BetterMonitor
{
    // One screen sample serves both the soft centre and the refractive edge.
    // Text and controls are siblings, so neither pass can distort them.
    internal sealed class FrostBackdrop : Grid
    {
        private readonly Border _blur=new Border(), _rim=new Border();
        private readonly bool _thin;
        private GlassLens _lens;
        private BitmapSource _snapshot;
        private RectangleGeometry _contour;
        private Dock _origin=Dock.Bottom;
        private double _cornerRadius=22, _leftInset;
        private int _transparencyPercent=35, _blurRadius=24, _edgeBrightness=60;
        private bool _enabled;

        public FrostBackdrop() : this(false) { }
        public FrostBackdrop(bool thin)
        {
            _thin=thin;
            IsHitTestVisible=false;
            ClipToBounds=true;
            Children.Add(_blur); Children.Add(_rim);
            SizeChanged+=delegate { UpdateClip(); UpdateBlur(); };
            UpdateSurface();
        }

        // The owner already clips these layers. Its shape can be smaller than
        // the HWND, for example when a waiting bubble grows into a reply.
        internal void Track(RectangleGeometry contour)
        {
            if (_contour!=null) _contour.Changed-=ContourChanged;
            _contour=contour;
            if (_contour!=null) _contour.Changed+=ContourChanged;
            UpdateClip();
        }

        // In the taskbar strip the host owns the first columns. Start the
        // fade at their seam but keep the lens aligned with the whole pill.
        internal double LeftInset {
            get { return _leftInset; }
            set { if (_leftInset!=value) { _leftInset=value; UpdateLens(); } }
        }

        internal int EdgeBrightness {
            get { return _edgeBrightness; }
            set {
                int next=Math.Max(0,Math.Min(100,value));
                if (_edgeBrightness!=next) { _edgeBrightness=next; UpdateLens(); }
            }
        }

        internal Dock Origin {
            get { return _origin; }
            set { if (_origin!=value) { _origin=value; UpdateLens(); } }
        }

        public void Configure(bool enabled,int transparencyPercent,int blurRadius,double cornerRadius)
        {
            _enabled=enabled;
            _transparencyPercent=Math.Max(0,Math.Min(85,transparencyPercent));
            _blurRadius=Math.Max(0,Math.Min(60,blurRadius));
            _cornerRadius=Math.Max(0,cornerRadius);
            if (!_enabled || _transparencyPercent==0) _snapshot=null;
            UpdateSurface();
            UpdateClip();
        }

        public void SetSnapshot(BitmapSource snapshot)
        {
            _snapshot=_enabled && _transparencyPercent>0 ? snapshot : null;
            UpdateSurface();
        }

        public void ClearSnapshot() { SetSnapshot(null); }

        internal void Transition(bool opening,bool resume,int milliseconds,IEasingFunction ease=null,double travel=0)
        {
            if (_lens!=null)
                _lens.Transition(opening,resume,milliseconds,ease ?? new CubicEase { EasingMode=EasingMode.EaseOut },travel);
        }

        internal void SetOpenness(double amount)
        {
            if (_lens!=null) _lens.Openness=amount;
        }

        private void UpdateSurface()
        {
            if (_snapshot==null) {
                _rim.Effect=null;
                _blur.Background=_rim.Background=null;
                _lens=null;
                Background=new SolidColorBrush(Color.FromRgb(8,9,12));
                return;
            }
            Background=_thin ? Brushes.Transparent : Brushes.Black;
            var image=new ImageBrush(_snapshot) { Stretch=Stretch.Fill };
            image.Freeze();
            _rim.Background=image;
            _blur.Opacity=_thin ? .96 : 1;
            UpdateBlur();
            if (_lens==null) _rim.Effect=_lens=new GlassLens();
            UpdateLens();
        }

        // The frosted centre never changes while the rim moves. Filter it
        // once at a resolution proportional to the blur radius, instead of
        // rerunning a full-window Gaussian on every animation frame.
        private void UpdateBlur()
        {
            if (_snapshot==null || RenderSize.Width<=0 || RenderSize.Height<=0) return;
            if (_blurRadius==0) { _blur.Background=_rim.Background; return; }
            double step=Math.Max(1,_blurRadius/6d);
            int w=(int)Math.Ceiling(RenderSize.Width/step), h=(int)Math.Ceiling(RenderSize.Height/step);
            double radius=_blurRadius/step;
            var scene=new DrawingVisual { Effect=new BlurEffect {
                Radius=radius,KernelType=KernelType.Gaussian,RenderingBias=RenderingBias.Performance
            } };
            RenderOptions.SetBitmapScalingMode(scene,BitmapScalingMode.HighQuality);
            // Reflect the sample into the kernel margin. Transparent padding
            // would let an undistorted copy of the desktop leak through the rim.
            var brush=new ImageBrush(_snapshot) { TileMode=TileMode.FlipXY,
                ViewportUnits=BrushMappingMode.Absolute,Viewport=new Rect(0,0,w,h) };
            using (var context=scene.RenderOpen())
                context.DrawRectangle(brush,null,new Rect(-radius,-radius,w+2*radius,h+2*radius));
            var soft=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
            soft.Render(scene);
            soft.Freeze();
            var fill=new ImageBrush(soft) { Stretch=Stretch.Fill };
            fill.Freeze();
            _blur.Background=fill;
        }

        private void ContourChanged(object sender,EventArgs e) { UpdateLens(); }

        private void UpdateLens()
        {
            if (_lens==null) return;
            var bounds=_contour==null ? new Rect(RenderSize) : _contour.Rect;
            double radius=_contour==null ? _cornerRadius : Math.Min(_contour.RadiusX,_contour.RadiusY);
            _lens.Layout(RenderSize,bounds,radius,_origin,LeftInset,_transparencyPercent/100.0,_edgeBrightness/100.0);
        }

        private void UpdateClip()
        {
            Clip=_contour==null ? new RectangleGeometry(new Rect(RenderSize),_cornerRadius,_cornerRadius) : null;
            UpdateLens();
        }
    }
}
