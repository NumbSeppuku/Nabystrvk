using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace NabyScape;

internal sealed class QuickAnswerWindow : Window
{
    private readonly Border card;
    private readonly StackPanel details=new();
    private readonly Button dismiss;
    private readonly QuickAnswerLifetime lifetime=new();
    private readonly DispatcherTimer autoDismiss=new();
    private readonly Func<string,string,CancellationToken,Task<string>> ask;
    private IntPtr handle;

    internal QuickAnswerWindow(string unavailable,Func<string,string,CancellationToken,Task<string>> ask,Func<int> duration)
    {
        this.ask=ask;
        Title="Quick Answer";Width=372;SizeToContent=SizeToContent.Height;WindowStyle=WindowStyle.None;
        AllowsTransparency=true;Background=Brushes.Transparent;ResizeMode=ResizeMode.NoResize;
        ShowInTaskbar=false;Topmost=true;
        var layout=new DockPanel();
        var header=new DockPanel{LastChildFill=true,Margin=new(0,0,0,7)};
        dismiss=UI.Button("Dismiss",Close);dismiss.Margin=new(6,0,0,0);
        DockPanel.SetDock(dismiss,Dock.Right);header.Children.Add(dismiss);
        var title=Text("Quick Answer",15);title.VerticalAlignment=VerticalAlignment.Center;title.FontWeight=FontWeights.SemiBold;header.Children.Add(title);
        DockPanel.SetDock(header,Dock.Top);layout.Children.Add(header);
        layout.Children.Add(new ScrollViewer{Content=details,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        card=new Border{CornerRadius=new(16),BorderThickness=new(1),Padding=new(13),Child=layout};
        card.SetResourceReference(Border.BackgroundProperty,"ControlFill");
        card.SetResourceReference(Border.BorderBrushProperty,"ControlBorder");
        Content=card;
        SourceInitialized+=(_,_)=>handle=new WindowInteropHelper(this).Handle;
        PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){e.Handled=true;Close();}};
        autoDismiss.Tick+=(_,_)=>Close();
        Closed+=(_,_)=>{autoDismiss.Stop();lifetime.Cancel();details.Children.Clear();};
        RenderComposer(unavailable,duration);
    }

    private static TextBlock Text(string text,double size=13)
    {
        var label=new TextBlock{Text=text,FontSize=size,TextWrapping=TextWrapping.Wrap};
        label.SetResourceReference(TextBlock.ForegroundProperty,"ControlText");
        return label;
    }

    private TextBox Field(string label,int limit,bool multiline)
    {
        var caption=Text(label,12);
        details.Children.Add(caption);
        var field=new TextBox{MaxLength=limit,AcceptsReturn=multiline,TextWrapping=TextWrapping.Wrap,
            MinHeight=multiline?59:34,MaxHeight=96,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,UndoLimit=0};
        UI.Named(field,label);
        details.Children.Add(field);
        return field;
    }

    private void RenderComposer(string unavailable,Func<int> duration)
    {
        if(unavailable.Length!=0){Status(unavailable);Loaded+=(_,_)=>dismiss.Focus();return;}
        var question=Field("Question",QuickAnswer.QuestionLimit,false);
        var context=Field("Paste context (optional)",QuickAnswer.ContextLimit,true);
        var send=UI.Button("Ask",()=>_=Submit(question.Text,context.Text,duration),true);
        send.HorizontalAlignment=HorizontalAlignment.Right;send.Margin=new(0,6,0,0);send.IsEnabled=false;
        question.TextChanged+=(_,_)=>send.IsEnabled=!string.IsNullOrWhiteSpace(question.Text);
        question.PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.Enter && send.IsEnabled){e.Handled=true;_ = Submit(question.Text,context.Text,duration);}
        };
        details.Children.Add(send);
        Loaded+=FocusQuestion;
        void FocusQuestion(object sender,RoutedEventArgs e){Loaded-=FocusQuestion;question.Focus();}
    }

    private async Task Submit(string question,string context,Func<int> duration)
    {
        var source=lifetime.Start();
        Status("Asking the selected AI provider…");
        dismiss.Focus();
        try
        {
            var answer=await ask(question,context,source.Token);
            if(!lifetime.IsCurrent(source))return;
            ShowAnswer(answer,duration());
        }
        catch(OperationCanceledException)
        {
            if(lifetime.IsCurrent(source))Status("The request timed out. Use the Quick Answer shortcut to try again.");
        }
        catch(Exception)
        {
            if(lifetime.IsCurrent(source))Status("No answer received. Check the saved connection in Settings → AI, then use the Quick Answer shortcut to retry.");
        }
        finally{lifetime.Finish(source);}
    }

    private void Status(string status)
    {
        details.Children.Clear();
        var statusText=Text(status);System.Windows.Automation.AutomationProperties.SetLiveSetting(statusText,System.Windows.Automation.AutomationLiveSetting.Polite);
        details.Children.Add(statusText);
    }

    private void ShowAnswer(string text,int seconds)
    {
        details.Children.Clear();
        var answer=new TextBox{Text=text,IsReadOnly=true,UndoLimit=0,TextWrapping=TextWrapping.Wrap,
            MaxHeight=217,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalContentAlignment=VerticalAlignment.Top};
        UI.Named(answer,"Answer");details.Children.Add(answer);
        if(seconds<=0)return;
        Button? keep=null;
        keep=UI.Button("Keep open",()=>{autoDismiss.Stop();details.Children.Remove(keep!);answer.Focus();});
        keep.HorizontalAlignment=HorizontalAlignment.Right;keep.Margin=new(0,4,0,0);
        details.Children.Add(keep);
        autoDismiss.Interval=TimeSpan.FromSeconds(seconds);autoDismiss.Start();
    }

    internal void Attach(System.Drawing.Rectangle bounds,Native.Rect island,double paintedHeight,double scale,bool above)
    {
        if(handle==IntPtr.Zero || scale<=0 || bounds.IsEmpty)return;
        Width=Math.Max(1,Math.Min(372,bounds.Width/scale-12));
        var w=(int)Math.Ceiling(Width*scale);
        int belowStart=Math.Max(bounds.Top,island.Top+(int)Math.Ceiling(paintedHeight*scale)+6);
        int aboveEnd=Math.Min(bounds.Bottom,island.Top-6);
        int belowRoom=Math.Max(0,bounds.Bottom-belowStart),aboveRoom=Math.Max(0,aboveEnd-bounds.Top);
        int preferred=above?aboveRoom:belowRoom,alternate=above?belowRoom:aboveRoom;
        if(preferred<Math.Min(420*scale,ActualHeight*scale) && alternate>preferred)above=!above;
        MaxHeight=Math.Max(64,Math.Min(420,(above?aboveRoom:belowRoom)/scale));
        var h=(int)Math.Ceiling(Math.Min(ActualHeight,MaxHeight)*scale);
        int x=Math.Clamp((island.Left+island.Right-w)/2,bounds.Left,Math.Max(bounds.Left,bounds.Right-w));
        int y=above?aboveEnd-h:belowStart;
        y=Math.Clamp(y,bounds.Top,Math.Max(bounds.Top,bounds.Bottom-h));
        if(Native.GetWindowRect(handle,out var current) && (x!=current.Left || y!=current.Top))
            Native.SetWindowPos(handle,IntPtr.Zero,x,y,0,0,0x0015);
    }

    internal bool ContainsScreen(Point point)
        =>handle!=IntPtr.Zero && Native.GetWindowRect(handle,out var b) && point.X>=b.Left && point.X<b.Right && point.Y>=b.Top && point.Y<b.Bottom;
}

public sealed partial class OverlayWindow
{
    private QuickAnswerWindow? quickAnswerWindow;
    private System.Drawing.Rectangle quickAnswerBounds;
    private bool openingQuickAnswer;

    private void OpenQuickAnswer()
    {
        if(!quickAnswerHotkeyRegistered)return;
        var ai=app.Assistant;
        ShowQuickAnswer(ai.QuickAnswerUnavailable,ai.AskQuickAnswer);
    }

    internal QuickAnswerWindow ShowQuickAnswer(string unavailable,Func<string,string,CancellationToken,Task<string>> ask)
    {
        CloseQuickAnswer();
        var settings=app.Settings;
        quickAnswerBounds=Native.ChooseScreen(settings).WorkingArea;
        var window=new QuickAnswerWindow(unavailable,ask,()=>app.Settings.QuickAnswerSeconds){ShowActivated=!DiagnosticRun};
        if(IsVisible)window.Owner=this;
        window.Left=Left;window.Top=Top;
        quickAnswerWindow=window;
        window.SizeChanged+=(_,_)=>PositionQuickAnswer();
        window.Closed+=(_,_)=>{if(ReferenceEquals(quickAnswerWindow,window))quickAnswerWindow=null;};
        openingQuickAnswer=true;
        try{window.Show();PositionQuickAnswer();if(!DiagnosticRun)window.Activate();}
        finally{openingQuickAnswer=false;}
        return window;
    }

    private void CloseQuickAnswer()=>quickAnswerWindow?.Close();

    private void PositionQuickAnswer()
    {
        if(quickAnswerWindow==null || !Native.GetWindowRect(hwnd,out var bounds))return;
        quickAnswerWindow.Attach(quickAnswerBounds,bounds,PaintedHeight,positionScale,app.Settings.DockEdge=="Bottom");
    }

    private bool IsQuickAnswerPoint(Point screenPoint)=>quickAnswerWindow?.ContainsScreen(screenPoint)==true;

    private void CleanupQuickAnswer()
    {
        CloseQuickAnswer();
        if(quickAnswerHotkeyRegistered)UnregisterHotKey(hwnd,QuickAnswerHotkeyId);
        quickAnswerHotkeyRegistered=false;
    }
}
