using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace NabyScape;

public sealed partial class OverlayWindow
{
    private readonly TextBlock zenAnswer=new(){FontSize=12,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};
    private readonly DispatcherTimer zenDismiss=new(){Interval=TimeSpan.FromSeconds(10)};
    private CancellationTokenSource? zenRequest;
    private object? zenPreviousHeader;
    internal string? ZenAnswerText=>zenPreviousHeader==null?null:zenAnswer.Text;

    private bool ZenNotchReady=>IsVisible && !expanded && !peeking && !TuckRequested && !dockEditing;

    internal bool TryZenSelection(ZenQuestion question,Func<ZenQuestion,CancellationToken,Task<string>> ask)
    {
        if(!ZenNotchReady || zenRequest!=null)return false;
        DismissZenSelection();
        zenRequest=new(TimeSpan.FromSeconds(60));
        _=ShowZenResult(question,ask,zenRequest);
        return true;
    }

    private async Task ShowZenResult(ZenQuestion question,Func<ZenQuestion,CancellationToken,Task<string>> ask,CancellationTokenSource request)
    {
        try
        {
            zenDismiss.Tick-=OnZenDismiss;
            zenDismiss.Tick+=OnZenDismiss;
            zenPreviousHeader=compact.Content;
            zenAnswer.Foreground=summary.Foreground;
            zenAnswer.MaxWidth=Math.Max(24,PaintedWidth-36);
            zenAnswer.Text="Getting answer…";
            compact.Content=zenAnswer;
            UI.Named(compact,"Dismiss Zen answer");
            compact.ToolTip="Click to dismiss";
            string result;
            try{result=question.Verify(await ask(question,request.Token));}
            catch{result="Zen answer unavailable";}
            if(!ReferenceEquals(zenRequest,request))return;
            if(!ZenNotchReady){DismissZenSelection();return;}
            zenAnswer.Text=result;
            zenDismiss.Start();
        }
        finally
        {
            if(ReferenceEquals(zenRequest,request))zenRequest=null;
            request.Dispose();
        }
    }

    private void OnZenDismiss(object? sender,EventArgs e)=>DismissZenSelection();

    internal bool DismissZenSelection()
    {
        var request=zenRequest;
        zenRequest=null;
        request?.Cancel();
        zenDismiss.Stop();
        if(zenPreviousHeader==null)return false;
        compact.Content=zenPreviousHeader;
        zenPreviousHeader=null;
        zenAnswer.Text="";
        UI.Named(compact,"Open or close island");
        compact.ToolTip="Click to open · Esc to close";
        return true;
    }

    internal void ClickZenAnswerForDiagnostics()=>compact.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,compact));
}
