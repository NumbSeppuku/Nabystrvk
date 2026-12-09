using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NabyScape;

internal static class ScreenshotAnswerNotchDiagnostics
{
    internal static async Task Run(App app,OverlayWindow island,string directory,Action<string,bool> check)
    {
        app.Settings.Preset="Mac";app.Settings.DockEdge="Top";
        app.Settings.Width=228;app.Settings.Height=32;
        app.Settings.ColorTheme="Dark";app.Settings.CollapsedSameColor=false;
        app.Settings.CollapsedBackground=IslandPalette.DarkSurface;
        app.Settings.MediaIntegrationEnabled=false;
        app.Settings.AlwaysTucked=false;app.Settings.QuietHours=false;
        app.Settings.NotificationDelivery="Notch";app.Settings.NotificationSeconds=12;
        app.ChangeSettings();
        island.Collapse();app.Notifications.Clear();island.DiagnosticBanners=true;

        var text=Diagnostics.Descendants(island).OfType<TextBlock>().Single(t=>UI.Identity(t)=="Screenshot Quick Answer");
        var panel=(Grid)text.Parent;
        var keep=panel.Children.OfType<Button>().Single(b=>UI.Identity(b)=="Keep open");
        var dismiss=panel.Children.OfType<Button>().Single(b=>UI.Identity(b)=="Dismiss");
        bool Visible(string value)=>text.IsVisible && text.Text==value;
        static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        bool InNotch(FrameworkElement element)
        {
            var origin=element.TranslatePoint(new Point(),island);
            var contour=island.Contour;
            return element.IsVisible && element.ActualWidth>0 && element.ActualHeight>0 &&
                contour.FillContains(new Point(origin.X+1,origin.Y+element.ActualHeight/2)) &&
                contour.FillContains(new Point(origin.X+element.ActualWidth-1,origin.Y+element.ActualHeight/2));
        }
        async Task<bool> Until(Func<bool> predicate,int milliseconds=1800)
        {
            var elapsed=Stopwatch.StartNew();
            while(!predicate() && elapsed.ElapsedMilliseconds<milliseconds)await Task.Delay(25);
            return predicate();
        }
        async Task Capture(string name)
        {
            await island.Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ContextIdle);
            island.UpdateLayout();
            var b=island.Contour.Bounds;
            var bitmap=new RenderTargetBitmap((int)Math.Ceiling(island.ActualWidth),(int)Math.Ceiling(island.ActualHeight),96,96,PixelFormats.Pbgra32);
            bitmap.Render(island);
            int x=(int)Math.Floor(b.X),y=(int)Math.Floor(b.Y);
            var crop=new Int32Rect(x,y,(int)Math.Ceiling(b.Right)-x,(int)Math.Ceiling(b.Bottom)-y);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(new CroppedBitmap(bitmap,crop)));
            using var file=File.Create(Path.Combine(directory,name+".png"));png.Save(file);
        }
        int dismissals=0;
        island.ScreenshotAnswerDismissed+=()=>dismissals++;

        island.SetScreenshotAnswer("Reading screenshot…",busy:true);
        check("Loading and Dismiss render inside the collapsed top notch",await Until(()=>Visible("Reading screenshot…") && !island.IsExpanded && InNotch(text) && InNotch(dismiss) && !keep.IsVisible));
        await Task.Delay(10200);
        check("Loading does not consume the result lifetime",Visible("Reading screenshot…"));
        Click(dismiss);
        check("Dismiss cancels while loading",!text.IsVisible && dismissals==1);

        const string answer="B. Helsinki — the capital of Finland.";
        island.SetScreenshotAnswer(answer);
        check("Answer and both actions render in the notch",await Until(()=>Visible(answer) && InNotch(text) && InNotch(keep) && InNotch(dismiss)));
        var darkInk=((SolidColorBrush)text.Foreground).Color;
        check("Answer has dark-mode contrast",ThemeInk.Contrast(darkInk,UI.Brush(IslandPalette.Collapsed(app.Settings)).Color)>=4.5);
        await Capture("screenshot-answer-dark");
        app.Settings.ColorTheme="Light";app.ChangeSettings();
        island.UpdateLayout();
        var lightInk=((SolidColorBrush)text.Foreground).Color;
        check("Open answer and actions stay readable in light mode",
            Visible(answer) && InNotch(text) && InNotch(keep) && InNotch(dismiss) &&
            darkInk!=lightInk && ThemeInk.Contrast(lightInk,UI.Brush(IslandPalette.Collapsed(app.Settings)).Color)>=4.5);
        await Capture("screenshot-answer-light");
        var header=((Panel)panel.Parent).Children.OfType<Button>().First();
        check("The normal notch header does not overlap the themed result",!header.IsVisible && Visible(answer));
        Click(keep);
        await Task.Delay(10200);
        check("Keep open stops expiry",Visible(answer) && !keep.IsVisible);
        Click(dismiss);
        check("Dismiss restores the collapsed notch",!text.IsVisible && !island.IsExpanded && dismissals==2);

        island.SetScreenshotAnswer("Quick Answer unavailable");
        check("A failure hint uses the same notch",Visible("Quick Answer unavailable"));
        island.ClearScreenshotAnswer();
        check("Programmatic clear never sends a cancellation",!text.IsVisible && dismissals==2);

        var displayed=Stopwatch.StartNew();
        island.SetScreenshotAnswer(answer);
        await Task.Delay(1250);
        var urgent=new InternalNotice("test","Urgent fixture notice","Synthetic; no external notification.");
        bool windowsDelivery=false;
        app.Notifications.Post(app.Settings,urgent,false,_=>windowsDelivery=true,DateTimeOffset.UtcNow);
        check("An incoming notice immediately takes priority",!text.IsVisible && !windowsDelivery);
        check("The actual notch notice banner is displayed",await Until(()=>island.NoticeBannerOpen));
        await Task.Delay(9000);
        check("Covered result remains hidden past the original ten-second deadline",displayed.ElapsedMilliseconds>=10000 && !text.IsVisible);
        app.Notifications.Clear();
        check("Result returns after the notice closes",await Until(()=>Visible(answer)));
        var resumed=Stopwatch.StartNew();
        await Task.Delay(7700);
        check("Resumed result retains the unused display time",Visible(answer));
        check("Result expires after about ten seconds of visible time",await Until(()=>!text.IsVisible,3000) && resumed.ElapsedMilliseconds is >=8000 and <10650 && dismissals==2);

        island.InvokeScreenshotQuickAnswer();
        check("Shortcut action renders its fail-closed setup hint in the notch",text.IsVisible && text.Text==ScreenshotAnswerRequest.Setup);
        check("Shortcut action does not open a Quick Answer window",!app.Windows.OfType<QuickAnswerWindow>().Any());
        island.ClearScreenshotAnswer();
#if LOCAL_PREVIEW
        int registrations=0;
        island.DiagnosticHotkeyRegistration=(_,_,_,_)=>{registrations++;return true;};
        app.Settings.QuickAnswerEnabled=true;app.ChangeSettings();
        island.DispatchScreenshotAnswerHotkey(new IntPtr((0xC0<<16)|1));
        await island.Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.Background);
        check("Preview doesn't register or invoke the global shortcut",registrations==0 && !text.IsVisible);
        var settings=new SettingsWindow(app){ShowActivated=false};
        try
        {
            settings.Show();Diagnostics.NavigateSettings(settings,"AI");settings.UpdateLayout();
            var sample=Diagnostics.LogicalDescendants(settings).OfType<Button>()
                .Single(b=>Equals(b.Content,"Try a sample → show answer in notch"));
            Click(sample);
            check("Preview Settings sample button starts the busy notch",text.IsVisible && !keep.IsVisible);
            check("Preview Settings sample returns the synthetic answer",await Until(()=>Visible("B. Jupiter") && keep.IsVisible));
        }
        finally{settings.Close();}
#else
        var firstDisplay=new ScreenshotDisplay(new IntPtr(4),"main","Display 1",0,0,1920,1080,true);
        var selectedDisplay=new ScreenshotDisplay(new IntPtr(9),"other","Display 2",-2560,0,2560,1440,false);
        ScreenshotDisplay[] layout=[firstDisplay,selectedDisplay];
        const string token="synthetic Gemini";
        const string pixels="data:image/jpeg;base64,AQID";
        var provider=new AssistantProvider{Protocol="Gemini",BaseUrl="https://generativelanguage.googleapis.com/v1beta/",Vision=true,Model="fixture"};
        var transport=new QuickAnswerTests.Transport("B. Jupiter");
        int frames=0;
        ScreenshotDisplay? captured=null;
        bool active=true;
        Func<CancellationToken,Task<string>> acquire=_=>Task.FromResult(pixels);
        island.DiagnosticScreenshotAnswer=new(()=>active,()=>layout,()=>token,
            (display,cancel)=>{frames++;captured=display;return acquire(cancel);},
            (image,cancel)=>QuickAnswer.Ask(true,provider,new AssistantMemoryKeys(),transport,
                new("","",ImageDataUrl:image,Screenshot:true),cancel));
        app.Settings.QuickAnswerEnabled=true;
        island.InvokeScreenshotQuickAnswer();
        check("A legacy-enabled shortcut without display consent never captures or sends",
            Visible(ScreenshotAnswerRequest.Setup) && frames==0 && transport.Requests==0);
        var consent=new ScreenshotAnswerConsent(selectedDisplay.Key,ScreenshotDisplays.Fingerprint(layout),token);
        app.Settings.ScreenshotAnswerConsent=consent;
        active=false;
        island.InvokeScreenshotQuickAnswer();
        check("An inactive desktop is refused before capture",Visible(ScreenshotAnswerRequest.Unavailable) && frames==0 && transport.Requests==0);
        active=true;
        layout=[firstDisplay];
        island.InvokeScreenshotQuickAnswer();
        check("A missing display fails closed without a fallback",Visible(ScreenshotAnswerRequest.Changed) && frames==0 && transport.Requests==0);
        layout=[firstDisplay,selectedDisplay];
        acquire=_=>{layout=[firstDisplay,selectedDisplay with {X=-2400}];return Task.FromResult(pixels);};
        island.InvokeScreenshotQuickAnswer();
        check("A layout change during acquisition discards the frame",Visible(ScreenshotAnswerRequest.Changed) && frames==1 && transport.Requests==0);
        layout=[firstDisplay,selectedDisplay];
        var pendingCapture=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken capturedToken=default;
        acquire=cancel=>{capturedToken=cancel;return pendingCapture.Task;};
        island.InvokeScreenshotQuickAnswer();
        var staleToken=capturedToken;
        acquire=_=>Task.FromResult(pixels);
        island.InvokeScreenshotQuickAnswer();
        pendingCapture.SetResult(pixels);
        check("A new press cancels old acquisition and routes one frame from exactly the approved display to Gemini",
            await Until(()=>Visible("B. Jupiter")) && staleToken.IsCancellationRequested && frames==3 && transport.Requests==1 &&
            captured==selectedDisplay && transport.Messages[^1].ImageDataUrl==pixels && transport.ToolCount==0 &&
            !app.Windows.OfType<QuickAnswerWindow>().Any());
        var pendingProvider=new TaskCompletionSource<AssistantReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken providerToken=default;
        transport.Respond=cancel=>{providerToken=cancel;return pendingProvider.Task;};
        island.InvokeScreenshotQuickAnswer();
        check("The live route shows provider progress in the real notch",Visible("Asking Gemini…"));
        Click(dismiss);
        pendingProvider.SetResult(new("Stale synthetic answer",[]));
        await island.Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.Background);
        check("Dismiss cancels the request and suppresses a stale response",providerToken.IsCancellationRequested && !text.IsVisible);
        island.DiagnosticScreenshotAnswer=null;
        app.Settings.QuickAnswerEnabled=false;
        app.Settings.ScreenshotAnswerConsent=null;
        await island.DemoScreenshotQuickAnswer();
        check("Synthetic demo returns its answer in the notch",Visible("B. Jupiter") && keep.IsVisible);
#endif
        island.ClearScreenshotAnswer();
        var pending=island.DemoScreenshotQuickAnswer();
        check("Synthetic demo begins with a busy notch",text.IsVisible && !keep.IsVisible);
        var replacement=island.DemoScreenshotQuickAnswer();
        await pending;
        check("Replacing the synthetic demo leaves the newer request busy",text.IsVisible && !keep.IsVisible);
        Click(dismiss);
        await replacement;
        check("Dismissing the synthetic demo suppresses a late answer",!text.IsVisible);
    }
}
