using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;

namespace NabyScape;

public sealed partial class OverlayWindow
{
    private readonly Grid screenshotAnswerPanel=new(){Visibility=Visibility.Collapsed,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Top};
    private readonly TextBlock screenshotAnswerText=UI.Text("",12);
    private readonly DispatcherTimer screenshotAnswerTimer=new();
    private readonly Stopwatch screenshotAnswerClock=new();
    private Button screenshotAnswerKeep=null!;
    private TimeSpan screenshotAnswerRemaining;
    private bool screenshotAnswerBusy,screenshotAnswerKept,screenshotAnswerTimerPending;
    private bool ScreenshotAnswerVisible=>screenshotAnswerPanel.Visibility==Visibility.Visible;
    public event Action? ScreenshotAnswerDismissed;
    private void RefreshCompactVisibility()
        =>compact.Visibility=expanded?Visibility.Collapsed:ScreenshotAnswerVisible?Visibility.Hidden:Visibility.Visible;

    private void InitializeScreenshotAnswer()
    {
        ScreenshotAnswerDismissed+=screenshotAnswerLifetime.Cancel;
        screenshotAnswerPanel.SetBinding(HeightProperty,new Binding(nameof(Height)){Source=compact});
        screenshotAnswerPanel.ColumnDefinitions.Add(new());
        screenshotAnswerPanel.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        screenshotAnswerPanel.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        screenshotAnswerText.Margin=new(12,0,6,0);
        screenshotAnswerText.VerticalAlignment=VerticalAlignment.Center;
        screenshotAnswerText.TextWrapping=TextWrapping.NoWrap;
        screenshotAnswerText.TextTrimming=TextTrimming.CharacterEllipsis;
        AutomationProperties.SetAutomationId(screenshotAnswerText,"Screenshot Quick Answer");
        AutomationProperties.SetLiveSetting(screenshotAnswerText,AutomationLiveSetting.Polite);
        screenshotAnswerPanel.Children.Add(screenshotAnswerText);

        Button ActionButton(string caption,int column,Action action)
        {
            var button=UI.CaptionButton(caption,action);
            button.FontSize=11*Accessibility.TextScale;
            button.Padding=new(7,2,7,2);button.MinHeight=22;
            button.Margin=new(0,0,column==2?12:4,0);button.VerticalAlignment=VerticalAlignment.Center;
            Grid.SetColumn(button,column);screenshotAnswerPanel.Children.Add(button);return button;
        }
        screenshotAnswerKeep=ActionButton("Keep open",1,()=>
        {
            screenshotAnswerKept=true;
            screenshotAnswerKeep.Visibility=Visibility.Collapsed;
            UpdateScreenshotAnswerTimer();
        });
        ActionButton("Dismiss",2,()=>
        {
            ClearScreenshotAnswer();
            ScreenshotAnswerDismissed?.Invoke();
        });
        visuals.Children.Add(screenshotAnswerPanel);
        screenshotAnswerTimer.Tick+=(_,_)=>ClearScreenshotAnswer();
        IsVisibleChanged+=(_,_)=>RefreshScreenshotAnswer();
    }

    public void SetScreenshotAnswer(string text,bool busy=false)
    {
        text=text.Trim();
        if(text.Length==0 && !busy){ClearScreenshotAnswer();return;}
        screenshotAnswerTimer.Stop();
        screenshotAnswerClock.Reset();
        screenshotAnswerRemaining=TimeSpan.FromSeconds(10);
        screenshotAnswerBusy=busy;screenshotAnswerKept=false;
        if(busy && text.Length==0)text=Localization.Text("Loading…");
        screenshotAnswerText.Text=string.Join(" ",text.Split(['\r','\n'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries));
        screenshotAnswerText.ToolTip=new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,MaxWidth=360};
        screenshotAnswerKeep.Visibility=busy?Visibility.Collapsed:Visibility.Visible;
        if(IsTucked && !userHidden && !dockEditing && app.Notifications.Current==null){SetTucked(false);Position();}
        RefreshScreenshotAnswer();
        if(ScreenshotAnswerVisible && UIElementAutomationPeer.FromElement(screenshotAnswerText) is {} peer)
            peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    public void ClearScreenshotAnswer()
    {
        screenshotAnswerTimer.Stop();
        screenshotAnswerClock.Reset();
        screenshotAnswerText.Text="";
        screenshotAnswerText.ToolTip=null;
        RefreshScreenshotAnswer();
    }

    private void RefreshScreenshotAnswer()
    {
        bool show=screenshotAnswerText.Text.Length>0 && IsVisible && !userHidden && !IsTucked &&
            !peeking && !noticeShowing && app.Notifications.Current==null && !dockEditing;
        if(show!=ScreenshotAnswerVisible)
        {
            screenshotAnswerPanel.Visibility=show?Visibility.Visible:Visibility.Collapsed;
            RefreshCompactVisibility();
            if(show)StopHoverTimers();
            SyncAssistantVisibility();
            RefreshIdleDock();
        }
        UpdateScreenshotAnswerTimer();
    }

    private void UpdateScreenshotAnswerTimer()
    {
        if(!ScreenshotAnswerVisible || screenshotAnswerBusy || screenshotAnswerKept)
        {
            if(screenshotAnswerClock.IsRunning)
            {
                screenshotAnswerRemaining-=screenshotAnswerClock.Elapsed;
                screenshotAnswerClock.Reset();
                screenshotAnswerTimer.Stop();
            }
            return;
        }
        if(screenshotAnswerClock.IsRunning || screenshotAnswerTimerPending)return;
        screenshotAnswerTimerPending=true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded,()=>
        {
            screenshotAnswerTimerPending=false;
            if(!screenshotAnswerPanel.IsVisible || screenshotAnswerBusy || screenshotAnswerKept)return;
            screenshotAnswerTimer.Interval=TimeSpan.FromMilliseconds(Math.Max(1,screenshotAnswerRemaining.TotalMilliseconds));
            screenshotAnswerClock.Start();
            screenshotAnswerTimer.Start();
        });
    }
}
