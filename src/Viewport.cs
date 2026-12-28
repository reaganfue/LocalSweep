using System.Windows;
using System.Windows.Media;

namespace LocalSweep;

// Keep native sizing at normal widths. On a short work area the entire layout,
// including acknowledgement and cancel buttons, must remain reachable.
internal static class Viewport
{
    internal static void Fit(Window window)
    {
        double width=window is MainWindow ? 1050 : window.Width;
        double height=window is MainWindow ? 726 : window.Height;
        var area=SystemParameters.WorkArea;
        window.MinWidth=Math.Min(area.Width,Math.Min(window.MinWidth,Math.Floor(width*.64)));
        window.MinHeight=Math.Min(area.Height,Math.Min(window.MinHeight,Math.Floor(height*.64)));
        window.Width=Math.Min(window.Width,area.Width);
        window.Height=Math.Min(window.Height,area.Height);

        var content=(FrameworkElement)window.Content;
        var zoom=new ScaleTransform();
        content.LayoutTransform=zoom;
        void Resize()
        {
            if (window.ActualWidth<=0 || window.ActualHeight<=0) return;
            double scale=Math.Clamp(Math.Min((window.ActualWidth-16)/(width-16),
                (window.ActualHeight-40)/(height-40)),.1,1);
            zoom.ScaleX=zoom.ScaleY=scale;
        }
        window.Loaded+=(_,_)=>Resize();
        window.SizeChanged+=(_,_)=>Resize();
        window.DpiChanged+=(_,_)=>window.Dispatcher.InvokeAsync(Resize);
    }
}
