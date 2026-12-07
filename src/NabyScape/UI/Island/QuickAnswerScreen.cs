using System;
using System.Collections.Generic;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Drawing=System.Drawing;
using Forms=System.Windows.Forms;

namespace NabyScape;

internal sealed record QuickAnswerPreview(BitmapSource Image,byte[] Jpeg)
{
    internal string DataUrl=>"data:image/jpeg;base64,"+Convert.ToBase64String(Jpeg);
}

internal sealed class QuickAnswerCaptureException(string message) : Exception(message);

internal static class QuickAnswerScreen
{
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window,int attribute,out int value,int size);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback,IntPtr parameter);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window,out uint process);
    private delegate bool WindowCallback(IntPtr window,IntPtr parameter);

    internal static async Task<QuickAnswerPreview?> Select(Dispatcher dispatcher,CancellationToken token)
    {
        var displays=Forms.Screen.AllScreens;
        var pickers=new List<AreaPicker>();
        var result=new TaskCompletionSource<(Drawing.Rectangle Area,Drawing.Rectangle Monitor)?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration=token.Register(()=>result.TrySetCanceled(token));
        try
        {
            foreach(var display in displays)
            {
                token.ThrowIfCancellationRequested();
                var picker=new AreaPicker(display.Bounds,area=>result.TrySetResult((area,display.Bounds)),()=>result.TrySetResult(null));
                pickers.Add(picker);
                picker.Closed+=(_,_)=>result.TrySetResult(null);
                picker.Show();
            }
            if(pickers.Count==0)return null;
            var cursor=Forms.Cursor.Position;
            (pickers.FirstOrDefault(p=>p.MonitorBounds.Contains(cursor))??pickers[0]).Activate();
            var selection=await result.Task;
            foreach(var picker in pickers)picker.ClosePicker();
            pickers.Clear();
            if(selection is not { } region)return null;

            await dispatcher.InvokeAsync(()=>{},DispatcherPriority.Background,token);
            token.ThrowIfCancellationRequested();
            if(DwmFlush()!=0 || !Forms.Screen.AllScreens.Any(screen=>screen.Bounds==region.Monitor))
                throw new QuickAnswerCaptureException("The display changed or isn't ready. Try selecting the area again.");
            if(!CanCapture(region.Area,region.Monitor))
                throw new QuickAnswerCaptureException("Select a smaller area on one display (at least 8 × 8 pixels).");
            if(IntersectsAppWindow(region.Area))
                throw new QuickAnswerCaptureException("The selection overlaps a NabyScape window. Move it aside or select around it, then try again.");
            return Capture(region.Area);
        }
        finally
        {
            foreach(var picker in pickers)picker.ClosePicker();
        }
    }

    internal static Drawing.Rectangle Area(Drawing.Rectangle monitor,Native.Point start,Native.Point end)
    {
        int l=Math.Clamp(Math.Min(start.X,end.X),monitor.Left,monitor.Right);
        int t=Math.Clamp(Math.Min(start.Y,end.Y),monitor.Top,monitor.Bottom);
        int r=Math.Clamp(Math.Max(start.X,end.X),monitor.Left,monitor.Right);
        int b=Math.Clamp(Math.Max(start.Y,end.Y),monitor.Top,monitor.Bottom);
        return Drawing.Rectangle.FromLTRB(l,t,r,b);
    }

    internal static bool CanCapture(Drawing.Rectangle area,Drawing.Rectangle monitor)
        =>area.Width>=8 && area.Height>=8 && (long)area.Width*area.Height<=8_000_000 && monitor.Contains(area);

    internal static bool IntersectsAppWindow(Drawing.Rectangle region)
    {
        return !EnumWindows((window,_)=>{
            GetWindowThreadProcessId(window,out var process);
            if(process!=Environment.ProcessId || !Native.IsWindowVisible(window) || Native.IsIconic(window))return true;
            if(DwmGetWindowAttribute(window,14,out var cloaked,sizeof(int))==0 && cloaked!=0)return true;
            return Native.GetWindowRect(window,out var bounds)
                && !region.IntersectsWith(Drawing.Rectangle.FromLTRB(bounds.Left,bounds.Top,bounds.Right,bounds.Bottom));
        },IntPtr.Zero);
    }

    private static QuickAnswerPreview Capture(Drawing.Rectangle area)
    {
        using var bitmap=new Drawing.Bitmap(area.Width,area.Height,System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        using(var graphics=Drawing.Graphics.FromImage(bitmap))
            graphics.CopyFromScreen(area.Location,Drawing.Point.Empty,area.Size,Drawing.CopyPixelOperation.SourceCopy);
        return Encode(bitmap);
    }

    internal static QuickAnswerPreview Encode(Drawing.Bitmap bitmap)
    {
        using var stream=new MemoryStream();
        var jpeg=ImageCodecInfo.GetImageEncoders().First(codec=>codec.FormatID==ImageFormat.Jpeg.Guid);
        using var options=new EncoderParameters(1);
        options.Param[0]=new EncoderParameter(Encoder.Quality,93L);
        bitmap.Save(stream,jpeg,options);
        if(stream.Length>2_300_000)
            throw new QuickAnswerCaptureException("That area's image is too large. Select a smaller area, then try again.");
        stream.Position=0;
        var preview=BitmapFrame.Create(stream,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
        preview.Freeze();
        return new(preview,stream.ToArray());
    }

    private sealed class AreaPicker : Window
    {
        internal readonly Drawing.Rectangle MonitorBounds;
        private bool closed;
        internal void ClosePicker(){if(!closed)Close();}

        internal AreaPicker(Drawing.Rectangle monitor,Action<Drawing.Rectangle> selected,Action cancel)
        {
            MonitorBounds=monitor;
            Title="Select screen area";WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;
            WindowStartupLocation=WindowStartupLocation.Manual;
            AllowsTransparency=true;Background=Brushes.Transparent;Topmost=true;ShowInTaskbar=false;ShowActivated=false;
            Closed+=(_,_)=>closed=true;
            var grid=new Grid();
            var canvas=new Canvas{Background=new SolidColorBrush(Color.FromArgb(52,0,0,0)),Cursor=Cursors.Cross};
            var outline=new Rectangle{Stroke=Brushes.White,StrokeThickness=2,Fill=new SolidColorBrush(Color.FromArgb(45,54,148,236)),Visibility=Visibility.Collapsed,IsHitTestVisible=false};
            canvas.Children.Add(outline);grid.Children.Add(canvas);
            var hint=new StackPanel{Orientation=Orientation.Horizontal,Background=Brushes.Black,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Top,Margin=new(12)};
            hint.Children.Add(new TextBlock{Text="Drag around the question and choices on one display.",Foreground=Brushes.White,TextWrapping=TextWrapping.Wrap,MaxWidth=270,VerticalAlignment=VerticalAlignment.Center,Margin=new(10,6,8,6)});
            var stop=UI.Button("Cancel",cancel);stop.Margin=new(0,4,4,4);hint.Children.Add(stop);
            grid.Children.Add(hint);Content=grid;
            SourceInitialized+=(_,_)=>{
                if(!Native.SetWindowPos(new WindowInteropHelper(this).Handle,IntPtr.Zero,monitor.X,monitor.Y,monitor.Width,monitor.Height,0x0014))
                    throw new QuickAnswerCaptureException("Couldn't open the area selector on this display.");
            };

            Native.Point? start=null;
            canvas.MouseLeftButtonDown+=(_,e)=>{
                if(!Native.GetCursorPos(out var point) || !monitor.Contains(point.X,point.Y) || !canvas.CaptureMouse())return;
                start=point;Update(point);e.Handled=true;
            };
            canvas.MouseMove+=(_,_)=>{if(start!=null && Native.GetCursorPos(out var point))Update(point);};
            canvas.MouseLeftButtonUp+=(_,e)=>{
                if(start is not { } anchor)return;
                start=null;canvas.ReleaseMouseCapture();outline.Visibility=Visibility.Collapsed;e.Handled=true;
                if(Native.GetCursorPos(out var point))
                {
                    var area=Area(monitor,anchor,point);
                    if(area.Width>=8 && area.Height>=8)selected(area);
                }
            };
            canvas.LostMouseCapture+=(_,_)=>{start=null;outline.Visibility=Visibility.Collapsed;};
            PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){e.Handled=true;cancel();}};
            PreviewMouseRightButtonDown+=(_,e)=>{e.Handled=true;cancel();};

            void Update(Native.Point point)
            {
                var area=Area(monitor,start!.Value,point);
                var origin=canvas.PointFromScreen(new Point(area.Left,area.Top));
                var end=canvas.PointFromScreen(new Point(area.Right,area.Bottom));
                Canvas.SetLeft(outline,origin.X);Canvas.SetTop(outline,origin.Y);
                outline.Width=Math.Max(0,end.X-origin.X);outline.Height=Math.Max(0,end.Y-origin.Y);
                outline.Visibility=Visibility.Visible;
            }
        }
    }
}
