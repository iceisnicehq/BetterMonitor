using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Media3D;

namespace BetterMonitor
{
    // PS 2.0 keeps the same material available in WPF's software renderer.
    internal sealed class GlassLens : ShaderEffect
    {
        private static readonly DependencyProperty InputProperty=RegisterPixelShaderSamplerProperty(
            "Input",typeof(GlassLens),0,SamplingMode.Bilinear);
        private static readonly DependencyProperty CanvasProperty=Constant("Canvas",0);
        private static readonly DependencyProperty CoreProperty=Constant("Core",1);
        private static readonly DependencyProperty OpticsProperty=Constant("Optics",2);
        private static readonly DependencyProperty AxisProperty=Constant("Axis",3);
        private static readonly DependencyProperty RimGainProperty=DependencyProperty.Register(
            "RimGain",typeof(double),typeof(GlassLens),new UIPropertyMetadata(0d,PixelShaderConstantCallback(5)));
        private static readonly DependencyProperty OpennessProperty=DependencyProperty.Register(
            "Openness",typeof(double),typeof(GlassLens),new UIPropertyMetadata(1d,PixelShaderConstantCallback(4)));

        private static DependencyProperty Constant(string name,int register)
        {
            return DependencyProperty.Register(name,typeof(Point4D),typeof(GlassLens),
                new UIPropertyMetadata(new Point4D(),PixelShaderConstantCallback(register)));
        }

        private static PixelShader LoadShader()
        {
            var shader=new PixelShader();
            using (var stream=typeof(GlassLens).Assembly.GetManifestResourceStream("BetterMonitor.GlassLens.ps"))
                shader.SetStreamSource(stream);
            shader.Freeze();
            return shader;
        }

        public GlassLens()
        {
            // ShaderEffect subscribes to its PixelShader. Sharing one static
            // object would retain every dismissed effect through that event.
            PixelShader=LoadShader();
            UpdateShaderValue(InputProperty);
            UpdateShaderValue(CanvasProperty); UpdateShaderValue(CoreProperty);
            UpdateShaderValue(OpticsProperty); UpdateShaderValue(AxisProperty);
            UpdateShaderValue(OpennessProperty); UpdateShaderValue(RimGainProperty);
        }

        internal void Layout(Size canvas,Rect bounds,double radius,Dock origin,double leftInset,double transmission,double edgeLight)
        {
            if (canvas.Width<=0 || canvas.Height<=0 || bounds.IsEmpty || bounds.Width<=0 || bounds.Height<=0) return;
            double w=bounds.Width, h=bounds.Height;
            double r=Math.Min(radius,Math.Min(w,h)*.5);
            // Keep the bevel inside the corner radius, even at the ring end of
            // an expansion. A larger area in the middle stays fully frosted.
            double band=Math.Max(1,Math.Min(18,r*.72));
            SetValue(CanvasProperty,new Point4D(canvas.Width,canvas.Height,1/canvas.Width,1/canvas.Height));
            SetValue(CoreProperty,new Point4D(bounds.X+w*.5,bounds.Y+h*.5,w*.5-r,h*.5-r));
            SetValue(OpticsProperty,new Point4D(r,1/band,band*.414,transmission));
            Point4D axis;
            switch (origin) {
                case Dock.Top: axis=new Point4D(0,1/h,-bounds.Top/h,0); break;
                case Dock.Left:
                    double start=Math.Max(bounds.Left,leftInset);
                    double span=Math.Max(1,bounds.Right-start);
                    axis=new Point4D(1/span,0,-start/span,0);
                    break;
                case Dock.Right: axis=new Point4D(-1/w,0,bounds.Right/w,0); break;
                default: axis=new Point4D(0,-1/h,bounds.Bottom/h,0); break;
            }
            SetValue(RimGainProperty,Math.Min(1,2.2*transmission));
            axis.X*=canvas.Width; axis.Y*=canvas.Height;
            axis.W=edgeLight;
            SetValue(AxisProperty,axis);
        }

        internal double Openness {
            get { return (double)GetValue(OpennessProperty); }
            set { SetValue(OpennessProperty,value); }
        }

        // Vorssaint keeps the island black until the final 48 points of
        // motion. Apply the same rule to the growing axis, in WPF DIPs.
        private sealed class EdgeReveal : IEasingFunction
        {
            private readonly IEasingFunction _motion;
            private readonly double _scale;
            internal EdgeReveal(IEasingFunction motion,double travel)
            {
                _motion=motion;
                _scale=travel/48;
            }
            public double Ease(double time)
            {
                return Math.Max(0,1-(1-_motion.Ease(time))*_scale);
            }
        }

        internal void Transition(bool opening,bool resume,int milliseconds,IEasingFunction ease,double travel)
        {
            double from=resume ? Openness : opening ? 0 : 1;
            // A reversal must continue from the light already on screen.
            if (opening && from==0 && travel>48) ease=new EdgeReveal(ease,travel);
            if (!opening) milliseconds=Math.Min(milliseconds,90);
            BeginAnimation(OpennessProperty,null);
            Openness=opening ? 1 : 0;
            if (milliseconds>0 && from!=Openness)
                BeginAnimation(OpennessProperty,new DoubleAnimation(from,Openness,TimeSpan.FromMilliseconds(milliseconds)) {
                    EasingFunction=ease,FillBehavior=FillBehavior.Stop
                });
        }
    }
}
