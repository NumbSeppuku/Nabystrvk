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
    private readonly StackPanel composerActions=new(){Visibility=Visibility.Collapsed};
    private readonly Button dismiss;
    private readonly QuickAnswerLifetime lifetime=new();
    private readonly DispatcherTimer autoDismiss=new();
    private readonly Func<QuickAnswerInput,CancellationToken,Task<string>> ask;
    private readonly CancellationTokenSource selecting=new();
    private QuickAnswerPreview? preview;
    private bool closed;
    private IntPtr handle;

    internal QuickAnswerWindow(string unavailable,Func<string> screenUnavailable,Func<QuickAnswerInput,CancellationToken,Task<string>> ask,
        Func<int> duration,Func<CancellationToken,Task<QuickAnswerPreview?>>? select)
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
        DockPanel.SetDock(composerActions,Dock.Bottom);layout.Children.Add(composerActions);
        layout.Children.Add(new ScrollViewer{Content=details,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        card=new Border{CornerRadius=new(16),BorderThickness=new(1),Padding=new(13),Child=layout};
        card.SetResourceReference(Border.BackgroundProperty,"ControlFill");
        card.SetResourceReference(Border.BorderBrushProperty,"ControlBorder");
        Content=card;
        SourceInitialized+=(_,_)=>handle=new WindowInteropHelper(this).Handle;
        PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){e.Handled=true;Close();}};
        autoDismiss.Tick+=(_,_)=>Close();
        Closed+=(_,_)=>{closed=true;selecting.Cancel();selecting.Dispose();autoDismiss.Stop();lifetime.Cancel();preview=null;details.Children.Clear();composerActions.Children.Clear();};
        RenderComposer(unavailable,screenUnavailable,duration,select??(token=>QuickAnswerScreen.Select(Dispatcher,token)));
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

    private void RenderComposer(string unavailable,Func<string> screenUnavailable,Func<int> duration,Func<CancellationToken,Task<QuickAnswerPreview?>> select)
    {
        if(unavailable.Length!=0){Status(unavailable);Loaded+=(_,_)=>dismiss.Focus();return;}
        var question=Field("Question",QuickAnswer.QuestionLimit,false);
        var context=Field("Paste context (optional)",QuickAnswer.ContextLimit,true);
        var mcq=new CheckBox{Content="MCQ mode · choice only",Margin=new(0,7,0,5)};
        UI.Named(mcq,"MCQ mode");
        var screenButtons=new StackPanel{Orientation=Orientation.Horizontal,Margin=new(0,2,0,4)};
        var read=UI.Button("Select area");
        var image=new Image{Stretch=Stretch.Uniform,MaxHeight=104,Visibility=Visibility.Collapsed};
        UI.Named(image,"Selected screen area preview");
        var notice=Text("Ask sends only the selected screen area and any text you entered to your AI provider.",12);
        notice.Margin=new(0,5,0,0);
        var screenError=Text("",12);
        screenError.Visibility=Visibility.Collapsed;
        System.Windows.Automation.AutomationProperties.SetLiveSetting(screenError,System.Windows.Automation.AutomationLiveSetting.Polite);
        var remove=UI.Button("Remove area");
        remove.Margin=new(5,0,0,0);remove.Visibility=Visibility.Collapsed;
        screenButtons.Children.Add(read);screenButtons.Children.Add(remove);

        string capability=screenUnavailable();
        if(capability.Length!=0){read.IsEnabled=false;SetError(capability);}
        var send=UI.Button("Ask",primary:true);
        read.Click+=(_,_)=>_=SelectArea();
        remove.Click+=(_,_)=>{SetPreview(null);SetError("");read.Focus();};
        send.Click+=(_,_)=>Send();
        send.HorizontalAlignment=HorizontalAlignment.Right;send.Margin=new(0,6,0,0);send.IsEnabled=false;
        question.TextChanged+=(_,_)=>UpdateSend();
        question.PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.Enter && send.IsEnabled && preview==null){e.Handled=true;Send();}
        };
        composerActions.Children.Add(mcq);composerActions.Children.Add(screenButtons);composerActions.Children.Add(screenError);
        composerActions.Children.Add(image);composerActions.Children.Add(notice);composerActions.Children.Add(send);
        composerActions.Visibility=Visibility.Visible;
        Loaded+=FocusQuestion;
        void FocusQuestion(object sender,RoutedEventArgs e){Loaded-=FocusQuestion;question.Focus();}
        void UpdateSend()=>send.IsEnabled=preview!=null || !string.IsNullOrWhiteSpace(question.Text);
        void SetPreview(QuickAnswerPreview? value)
        {
            preview=value;image.Source=value?.Image;
            remove.Visibility=image.Visibility=value!=null?Visibility.Visible:Visibility.Collapsed;
            read.Content=value!=null?"Retake area":"Select area";
            UI.Named(read,(string)read.Content);
            context.MinHeight=value!=null?34:59;
            UpdateSend();
        }
        void SetError(string message)
        {
            screenError.Text=message;
            screenError.Visibility=message.Length==0?Visibility.Collapsed:Visibility.Visible;
        }
        async Task SelectArea()
        {
            if(closed || !IsVisible)return;
            SetPreview(null);
            var reason=screenUnavailable();
            SetError(reason);
            if(reason.Length!=0)return;
            Hide();
            try
            {
                var result=await select(selecting.Token);
                if(!closed)SetPreview(result);
            }
            catch(OperationCanceledException) when(closed){}
            catch(QuickAnswerCaptureException e){if(!closed)SetError(e.Message);}
            catch(Exception){if(!closed)SetError("Couldn't read the selected area. Try again or type or paste your question.");}
            finally{if(!closed){Show();Activate();read.Focus();}}
        }
        void Send()
        {
            if(closed || !IsVisible || !send.IsEnabled)return;
            if(preview!=null)
            {
                var reason=screenUnavailable();
                if(reason.Length!=0){SetError(reason);return;}
            }
            var input=new QuickAnswerInput(question.Text,context.Text,mcq.IsChecked==true,preview?.DataUrl);
            SetPreview(null);
            _=Submit(input,duration);
        }
    }

    private async Task Submit(QuickAnswerInput input,Func<int> duration)
    {
        var source=lifetime.Start();
        composerActions.Children.Clear();composerActions.Visibility=Visibility.Collapsed;
        Status("Asking the selected AI provider…");
        dismiss.Focus();
        try
        {
            var answer=await ask(input,source.Token);
            if(!lifetime.IsCurrent(source))return;
            ShowAnswer(answer,duration());
        }
        catch(OperationCanceledException)
        {
            if(lifetime.IsCurrent(source))Status("The request timed out. Use the Quick Answer shortcut to try again.");
        }
        catch(Exception)
        {
            if(lifetime.IsCurrent(source))Status(input.ImageDataUrl==null
                ?"No answer received. Check the saved connection in Settings → AI, then use the Quick Answer shortcut to retry."
                :"No answer received. Check that the selected model accepts images, or reopen Quick Answer and type or paste instead.");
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

    internal void OpenManualQuickAnswer()
    {
        var ai=app.Assistant;
        ShowQuickAnswer(ai.QuickAnswerUnavailable,ai.AskQuickAnswer,()=>ai.QuickAnswerScreenUnavailable);
    }

    internal QuickAnswerWindow ShowQuickAnswer(string unavailable,Func<string,string,CancellationToken,Task<string>> ask)
        =>ShowQuickAnswer(unavailable,(input,token)=>ask(input.Question,input.Context,token),()=>"Screen selection is unavailable.");

    internal QuickAnswerWindow ShowQuickAnswer(string unavailable,Func<QuickAnswerInput,CancellationToken,Task<string>> ask,
        Func<string> screenUnavailable,Func<CancellationToken,Task<QuickAnswerPreview?>>? select=null)
    {
        CloseQuickAnswer();
        var settings=app.Settings;
        quickAnswerBounds=Native.ChooseScreen(settings).WorkingArea;
        var window=new QuickAnswerWindow(unavailable,screenUnavailable,ask,()=>app.Settings.QuickAnswerSeconds,select){ShowActivated=!DiagnosticRun};
        if(IsVisible)window.Owner=this;
        window.Left=Left;window.Top=Top;
        quickAnswerWindow=window;
        window.SizeChanged+=(_,_)=>PositionQuickAnswer();
        window.IsVisibleChanged+=(_,_)=>PositionQuickAnswer();
        window.Closed+=(_,_)=>{if(ReferenceEquals(quickAnswerWindow,window))quickAnswerWindow=null;};
        openingQuickAnswer=true;
        try{window.Show();PositionQuickAnswer();if(!DiagnosticRun)window.Activate();}
        finally{openingQuickAnswer=false;}
        return window;
    }

    private void CloseQuickAnswer()=>quickAnswerWindow?.Close();

    private void PositionQuickAnswer()
    {
        if(quickAnswerWindow?.IsVisible!=true || !Native.GetWindowRect(hwnd,out var bounds))return;
        quickAnswerWindow.Attach(quickAnswerBounds,bounds,PaintedHeight,positionScale,app.Settings.DockEdge=="Bottom");
    }

    private bool IsQuickAnswerPoint(Point screenPoint)=>quickAnswerWindow?.ContainsScreen(screenPoint)==true;

    private void CleanupQuickAnswer()
    {
        screenshotDemoLifetime.Cancel();
        CloseQuickAnswer();
        if(quickAnswerHotkeyRegistered)UnregisterHotKey(hwnd,QuickAnswerHotkeyId);
        quickAnswerHotkeyRegistered=false;
    }
}
