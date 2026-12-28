using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

// Deliver a DPI change to the test's own WPF window only. Does not change Windows settings.
internal static class DpiChecks
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left,Top,Right,Bottom; }

    [DllImport("user32.dll",ExactSpelling=true)]
    private static extern nint SendMessageW(nint window,uint message,nuint parameter,ref Rect bounds);

    internal static void Resize(Window window,int dpi,int width,int height,Action<bool,string> require)
    {
        var handle=new WindowInteropHelper(window).Handle;
        if (handle==0 || HwndSource.FromHwnd(handle)?.RootVisual!=window) throw new InvalidOperationException();
        var rect=new Rect {Left=0,Top=0,Right=width*dpi/96,Bottom=height*dpi/96};
        SendMessageW(handle,0x02e0,(nuint)(dpi|(dpi<<16)),ref rect);
        window.Width=width;
        window.Height=height;
        window.UpdateLayout();
        var actual=VisualTreeHelper.GetDpi(window);
        require(Math.Abs(actual.PixelsPerInchX-dpi)<.001 && Math.Abs(actual.PixelsPerInchY-dpi)<.001,
            $"F12 {window.GetType().Name} WM_DPICHANGED {dpi} read back {actual.PixelsPerInchX}");
    }

    internal static bool Inside(Window window,FrameworkElement control)
    {
        if (!control.IsVisible || control.ActualWidth<=0 || control.ActualHeight<=0) return false;
        var top=control.TranslatePoint(new Point(),window);
        var bottom=control.TranslatePoint(new Point(control.ActualWidth,control.ActualHeight),window);
        var middle=window.InputHitTest(new Point((top.X+bottom.X)/2,(top.Y+bottom.Y)/2)) as DependencyObject;
        return top.X>=-1 && top.Y>=-1 && bottom.X<=window.ActualWidth+1 && bottom.Y<=window.ActualHeight+1 &&
            middle!=null && (middle==control || control.IsAncestorOf(middle));
    }
}
