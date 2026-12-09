using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NabyScape;

internal static class QuickAnswerDiagnostics
{
    internal static async Task Run(App app,OverlayWindow island,string directory,Action<string,bool> check)
    {
        var settings=app.Settings;
        int registrationAttempts=0;bool acceptRegistration=false;uint modifiers=0,key=0;
        island.DiagnosticHotkeyRegistration=(_,_,m,k)=>{registrationAttempts++;modifiers=m;key=k;return acceptRegistration;};
        settings.HotkeyEnabled=settings.VisibilityHotkeyEnabled=settings.TuckHotkeyEnabled=false;
        const int altBacktick=(0xC0<<16)|0x0001;
        settings.QuickAnswerKey="A";settings.QuickAnswerModifiers="Ctrl+Alt";
        settings.QuickAnswerEnabled=true;app.ChangeSettings();
        check("A legacy Ctrl+Alt+A preference registers Alt+backtick once; Windows refusal is shown without fallback",
            registrationAttempts==1 && app.QuickAnswerHotkeyStatus.Contains("Alt+backtick is unavailable") && modifiers==0x4001 && key==0xC0);
        island.DispatchScreenshotAnswerHotkey(new IntPtr(altBacktick));
        await island.Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.Background);
        check("A rejected registration cannot show a notice or open a composer",
            !ScreenshotNoticeVisible() && !Application.Current.Windows.OfType<QuickAnswerWindow>().Any());
        settings.QuickAnswerEnabled=false;app.ChangeSettings();
        acceptRegistration=true;settings.QuickAnswerEnabled=true;app.ChangeSettings();
        check("Retrying the exact chord clears the conflict without changing keys",
            registrationAttempts==2 && modifiers==0x4001 && key==0xC0 && app.QuickAnswerHotkeyStatus=="Screenshot Quick Answer · Alt+` (backtick)");
        island.DispatchScreenshotAnswerHotkey(new IntPtr(('A'<<16)|3));
        island.DispatchScreenshotAnswerHotkey(new IntPtr((0xBB<<16)|1));
        await island.Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.Background);
        check("With the shortcut enabled, Ctrl+Alt+A and Alt+plus do nothing",
            !ScreenshotNoticeVisible() && !Application.Current.Windows.OfType<QuickAnswerWindow>().Any());
        island.DispatchScreenshotAnswerHotkey(new IntPtr(altBacktick));
        await WaitFor(ScreenshotNoticeVisible);
        check("The registered shortcut action shows the safe notch notice, not a composer",
            ScreenshotNoticeVisible() && Has(island,"Nothing sent") && !Application.Current.Windows.OfType<QuickAnswerWindow>().Any());
        settings.QuickAnswerEnabled=false;app.ChangeSettings();
        island.DispatchScreenshotAnswerHotkey(new IntPtr(altBacktick));
        await island.Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.Background);
        check("Turning the shortcut off clears the notice and prevents another invocation",
            !ScreenshotNoticeVisible() && !Application.Current.Windows.OfType<QuickAnswerWindow>().Any());
        settings.QuickAnswerEnabled=true;app.ChangeSettings();
        var preferences=new SettingsWindow(app){ShowActivated=false};
        preferences.OpenAiSettings();
        preferences.Show();
        preferences.UpdateLayout();
        check("Naby AI settings disclose entire-display sending and don't allow it before a display is identified",
            Diagnostics.Descendants(preferences).OfType<Button>().Any(c=>UI.Identity(c)=="Allow Alt+backtick to send this display to Gemini" && !c.IsEnabled) &&
            Has(preferences,"entire selected display") &&
            Has(preferences,"Alt+backtick uses the key below Esc on a US keyboard") &&
            Diagnostics.Descendants(preferences).OfType<ComboBox>().Any(c=>UI.Identity(c)=="Dismiss answer after" && c.Items.Contains("Never")));
        check("Naby AI settings expose the 10-second choice",Diagnostics.Descendants(preferences).OfType<ComboBox>()
            .Any(c=>UI.Identity(c)=="Dismiss answer after" && c.Items.Contains("10 seconds")));
        preferences.Close();

        var provider=new AssistantProvider{Model="fixture"};
        var completion=new TaskCompletionSource<AssistantReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport=new QuickAnswerTests.Transport(""){Respond=_=>completion.Task};
        var keys=new AssistantMemoryKeys();
        Task<string> Ask(string q,string c,CancellationToken token)=>QuickAnswer.Ask(true,provider,keys,transport,q,c,token);
        var empty=island.ShowQuickAnswer(QuickAnswer.Unavailable(true,null),Ask);
        check("Missing provider explains setup and cannot send",Has(empty,"Settings → AI") && !Diagnostics.Descendants(empty).OfType<TextBox>().Any());
        var window=island.ShowQuickAnswer("",Ask);
        check("Opening a replacement closes the prior card",!empty.IsVisible);
        var question=TextField(window,"Question");
        var context=TextField(window,"Paste context (optional)");
        var ask=Button(window,"Ask");
        check("Empty input does not submit",!ask.IsEnabled && transport.Requests==0);
        question.Text="How do I water a basil plant?";
        context.Text="It lives in a pot beside a sunny window.";
        check("Typing and pasting do not contact the provider",ask.IsEnabled && transport.Requests==0);
        Capture(window,"quick-answer-dark-compose");
        Click(ask);
        check("Explicit Ask sends once and shows progress",transport.Requests==1 && Has(window,"Asking") && transport.Messages[^1].Text.Contains(context.Text));
        var answer="Water when the top inch of soil feels dry. Water thoroughly, let the pot drain, and empty its saucer. Basil likes evenly moist soil, not soggy roots.";
        completion.SetResult(new AssistantReply(answer,[]));
        await WaitFor(()=>TextFieldOrNull(window,"Answer")!=null);
        check("Answer appears as selectable, plain text without altering island state",TextField(window,"Answer").Text==answer && !island.IsExpanded);
        Capture(window,"quick-answer-dark");
        Click(Button(window,"Keep open"));
        check("Keep open removes the timed dismissal control",!Diagnostics.Descendants(window).OfType<Button>().Any(b=>Equals(b.Content,"Keep open")));
        Escape(window);
        check("Escape dismisses the card",!window.IsVisible && !island.IsExpanded);

        settings.ColorTheme="Light";settings.QuickAnswerSeconds=0;app.ChangeSettings();
        transport.Respond=_=>Task.FromResult(new AssistantReply(answer+Environment.NewLine+Environment.NewLine+
            "Check the soil more often on warm days. A pot with drainage holes is more useful than watering on a fixed calendar.",[]));
        window=island.ShowQuickAnswer("",Ask);
        TextField(window,"Question").Text="How should I water my basil?";
        Click(Button(window,"Ask"));
        await WaitFor(()=>TextFieldOrNull(window,"Answer")!=null);
        check("Never mode has a scrollable answer and no dismissal clock",TextField(window,"Answer").VerticalScrollBarVisibility==ScrollBarVisibility.Auto &&
            !Diagnostics.Descendants(window).OfType<Button>().Any(b=>Equals(b.Content,"Keep open")));
        Capture(window,"quick-answer-light");
        Click(Button(window,"Dismiss"));

        settings.QuickAnswerSeconds=10;
        var slow=new TaskCompletionSource<AssistantReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        transport.Respond=_=>slow.Task;
        island.Reveal(false);
        window=island.ShowQuickAnswer("",Ask);
        TextField(window,"Question").Text="Fixture for timed dismissal.";
        Click(Button(window,"Ask"));
        await Task.Delay(1150);
        check("Timed dismissal does not start while the provider is still working",window.IsVisible && Has(window,"Asking"));
        var answerClock=Stopwatch.StartNew();
        slow.SetResult(new AssistantReply(answer,[]));
        await WaitFor(()=>TextFieldOrNull(window,"Answer")!=null);
        await Task.Delay(8750);
        check("The 10-second result is still visible before its full duration",window.IsVisible);
        await WaitFor(()=>!window.IsVisible,4000);
        check("Auto-dismiss closes the result after 10 seconds and leaves the expanded island in place",
            !window.IsVisible && island.IsExpanded && answerClock.Elapsed.TotalSeconds is >=9.95 and <13.5);
        island.Collapse();

        settings.NotificationDelivery="Notch";settings.NotifyTimer=true;settings.QuietHours=false;app.ChangeSettings();
        var alertWindow=island.ShowQuickAnswer("",Ask);
        app.Notifications.Post(settings,new("timer","Fixture timer finished","Synthetic timer alert."),false,_=>{},DateTimeOffset.UtcNow);
        island.OpenNotice(true);
        await Task.Delay(550);
        bool islandRect=Native.GetWindowRect(new WindowInteropHelper(island).Handle,out var dock);
        bool cardRect=Native.GetWindowRect(new WindowInteropHelper(alertWindow).Handle,out var card);
        var scale=Native.Scale(Native.ChooseScreen(settings));
        check("The timer alert can open alongside Quick Answer without being covered",app.Notifications.Current?.Kind=="timer" &&
            island.PaintedHeight>settings.Height && islandRect && cardRect &&
            (card.Top>=dock.Top+(int)(island.PaintedHeight*scale) || card.Bottom<=dock.Top));
        Click(Button(alertWindow,"Dismiss"));
        check("Dismissing Quick Answer leaves the timer alert intact",app.Notifications.Current?.Kind=="timer");
        app.Notifications.Clear();island.Collapse();

        CancellationToken pending=default;
        transport.Respond=token=>{pending=token;return Task.Delay(Timeout.Infinite,token).ContinueWith(_=>new AssistantReply("stale",[]),TaskScheduler.Default);};
        window=island.ShowQuickAnswer("",Ask);
        TextField(window,"Question").Text="Cancel this fixture.";
        Click(Button(window,"Ask"));
        var replacement=island.ShowQuickAnswer("",Ask);
        check("Replacing an in-flight answer cancels the request",pending.IsCancellationRequested && !window.IsVisible && replacement.IsVisible);
        TextField(replacement,"Question").Text="Dismiss this fixture.";
        Click(Button(replacement,"Ask"));
        settings.QuickAnswerEnabled=false;app.ChangeSettings();
        check("Disabling the feature dismisses it and cancels work",!replacement.IsVisible && pending.IsCancellationRequested && app.QuickAnswerHotkeyStatus.Contains("off"));

        transport.Respond=_=>Task.FromException<AssistantReply>(new IOException("private fixture response"));
        window=island.ShowQuickAnswer("",Ask);
        TextField(window,"Question").Text="Fixture error.";
        Click(Button(window,"Ask"));
        check("Provider failure guides the user without displaying raw details",Has(window,"Check the saved connection") && !Has(window,"private fixture"));
        Click(Button(window,"Dismiss"));

        using var mcqFixture=new System.Drawing.Bitmap(300,104);
        using(var drawing=System.Drawing.Graphics.FromImage(mcqFixture))
        using(var font=new System.Drawing.Font("Segoe UI",13))
        {
            drawing.Clear(System.Drawing.Color.White);
            drawing.DrawString("Which planet is the largest?\nA. Earth    B. Jupiter\nC. Mars    D. Venus",font,System.Drawing.Brushes.Black,14,12);
        }
        var preview=QuickAnswerScreen.Encode(mcqFixture);
        var screenTransport=new QuickAnswerTests.Transport("B. Jupiter");
        provider.Vision=true;
        string ScreenUnavailable()=>QuickAnswer.ScreenUnavailable(true,provider);
        Task<string> AskScreen(QuickAnswerInput input,CancellationToken token)=>QuickAnswer.Ask(true,provider,keys,screenTransport,input,token);
        TaskCompletionSource<QuickAnswerPreview?> selection=new(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken selectionToken=default;
        Task<QuickAnswerPreview?> Select(CancellationToken token){selectionToken=token;return selection.Task.WaitAsync(token);}
        Image Preview(Window target)=>Diagnostics.Descendants(target).OfType<Image>().Single(i=>UI.Identity(i)=="Selected screen area preview");

        window=island.ShowQuickAnswer("",AskScreen,ScreenUnavailable,Select);
        check("Screen consent is visible before selection",Has(window,"only the selected screen area") && !Button(window,"Ask").IsEnabled);
        Click(Button(window,"Select area"));
        check("The composer is hidden during the picker and nothing is sent",!window.IsVisible && screenTransport.Requests==0);
        selection.SetResult(null);
        await WaitFor(()=>window.IsVisible);
        check("Cancel returns without a preview or a request",Preview(window).Source==null && screenTransport.Requests==0);
        selection=new(TaskCreationOptions.RunContinuationsAsynchronously);
        Click(Button(window,"Select area"));selection.SetResult(preview);
        await WaitFor(()=>window.IsVisible && Preview(window).Source!=null);
        check("Selecting previews only the fixture and enables a screen-only Ask without sending",
            ReferenceEquals(Preview(window).Source,preview.Image) && Button(window,"Ask").IsEnabled && screenTransport.Requests==0);
        Diagnostics.Descendants(window).OfType<CheckBox>().Single(c=>UI.Identity(c)=="MCQ mode").IsChecked=true;
        Capture(window,"quick-answer-mcq-preview");
        var askButton=Button(window,"Ask");
        var bottom=askButton.TranslatePoint(new Point(askButton.ActualWidth,askButton.ActualHeight),window);
        var image=Preview(window);
        var imageBottom=image.TranslatePoint(new Point(image.ActualWidth,image.ActualHeight),window);
        check("The entire preview and Ask stay inside the card",imageBottom.Y<bottom.Y &&
            image.ActualHeight==preview.Image.PixelHeight && bottom.Y<=window.ActualHeight && bottom.X<=window.ActualWidth);
        selection=new(TaskCreationOptions.RunContinuationsAsynchronously);
        Click(Button(window,"Retake area"));selection.SetResult(preview);
        await WaitFor(()=>window.IsVisible && Preview(window).Source!=null);
        Click(Button(window,"Remove area"));
        check("Removing a retaken area drops the preview and disables screen-only Ask",Preview(window).Source==null && !Button(window,"Ask").IsEnabled);
        selection=new(TaskCreationOptions.RunContinuationsAsynchronously);
        Click(Button(window,"Select area"));selection.SetResult(preview);
        await WaitFor(()=>window.IsVisible && Preview(window).Source!=null);
        provider.Vision=false;
        Click(Button(window,"Ask"));
        check("A provider that loses image support before Ask does not send",screenTransport.Requests==0 && Has(window,"Image input"));
        provider.Vision=true;Click(Button(window,"Ask"));
        await WaitFor(()=>TextFieldOrNull(window,"Answer")!=null);
        check("Screen-only Ask sends exactly the preview and shows the matching option as plain text",
            screenTransport.Requests==1 && screenTransport.Messages[^1].ImageDataUrl==preview.DataUrl &&
            screenTransport.ToolCount==0 && TextField(window,"Answer").Text=="B. Jupiter");
        Capture(window,"quick-answer-mcq-result");
        Click(Button(window,"Dismiss"));

        selection=new(TaskCreationOptions.RunContinuationsAsynchronously);
        window=island.ShowQuickAnswer("",AskScreen,ScreenUnavailable,Select);
        Click(Button(window,"Select area"));window.Close();
        check("Closing a composer during selection cancels the picker without sending",selectionToken.IsCancellationRequested && screenTransport.Requests==1);

        if(Environment.GetCommandLineArgs().Contains("--quick-answer-picker-fixture"))
        {
            window=island.ShowQuickAnswer("",AskScreen,ScreenUnavailable);
            Click(Button(window,"Select area"));
            var pickers=Application.Current.Windows.OfType<Window>().Where(w=>w.Title=="Select screen area" && w.IsVisible).ToArray();
            var displays=System.Windows.Forms.Screen.AllScreens.Select(s=>s.Bounds).ToHashSet();
            check("Native picker windows match physical display bounds",pickers.Length>0 && pickers.Length==displays.Count &&
                pickers.All(w=>Native.GetWindowRect(new WindowInteropHelper(w).Handle,out var bounds) &&
                    displays.Contains(System.Drawing.Rectangle.FromLTRB(bounds.Left,bounds.Top,bounds.Right,bounds.Bottom))));
            var monitor=displays.First();
            var sample=new System.Drawing.Rectangle(monitor.Left+monitor.Width/2,monitor.Top+monitor.Height/2,20,20);
            check("Native capture rejects rectangles containing NabyScape overlays",QuickAnswerScreen.IntersectsAppWindow(sample));
            if(pickers.Length>0)Escape(pickers[0]);
            await WaitFor(()=>window.IsVisible);
            check("Escape closes all native picker windows and restores the composer without sending",
                window.IsVisible && pickers.All(w=>!w.IsVisible) && screenTransport.Requests==1);
            check("Closed picker windows do not block the selected rectangle",!QuickAnswerScreen.IntersectsAppWindow(sample));
            window.Close();
        }

        CheckStartupHotkey(app,check);

        TextBox? TextFieldOrNull(Window target,string name)=>Diagnostics.Descendants(target).OfType<TextBox>().FirstOrDefault(t=>AutomationProperties.GetName(t)==name);
        TextBox TextField(Window target,string name)=>TextFieldOrNull(target,name)??throw new InvalidOperationException("Missing field: "+name);
        Button Button(Window target,string name)=>Diagnostics.Descendants(target).OfType<Button>().First(b=>Equals(b.Content,name));
        bool Has(Window target,string text)=>Diagnostics.Descendants(target).OfType<TextBlock>().Any(t=>t.Text.Contains(text,StringComparison.Ordinal));
        bool ScreenshotNoticeVisible()=>Diagnostics.Descendants(island).OfType<TextBlock>()
            .Any(t=>t.IsVisible && t.Text==ScreenshotAnswerRequest.Setup);
        static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent,button));
        static void Escape(Window target)=>target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(target),0,Key.Escape){RoutedEvent=Keyboard.PreviewKeyDownEvent});
        static async Task WaitFor(Func<bool> ready,int milliseconds=1000){for(int i=0;i<milliseconds/25 && !ready();i++)await Task.Delay(25);}
        void Capture(Window target,string name)
        {
            target.UpdateLayout();
            var bitmap=new RenderTargetBitmap((int)Math.Ceiling(target.ActualWidth),(int)Math.Ceiling(target.ActualHeight),96,96,PixelFormats.Pbgra32);
            bitmap.Render(target);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
            using var file=File.Create(Path.Combine(directory,name+".png"));png.Save(file);
        }
    }

    private static void CheckStartupHotkey(App app,Action<string,bool> check)
    {
        var settings=app.Settings;
        bool previous=settings.QuickAnswerEnabled;
        settings.QuickAnswerEnabled=true;
        var startupIsland=new OverlayWindow(app){DiagnosticRun=true,ShowActivated=false};
        var attempts=0;
        (IntPtr Window,int Id,uint Modifiers,uint Key) registration=default;
        startupIsland.DiagnosticHotkeyRegistration=(window,id,modifiers,key)=>{
            attempts++;
            registration=(window,id,modifiers,key);
            return true;
        };
        try
        {
            var handle=new WindowInteropHelper(startupIsland).EnsureHandle();
            check("A saved Quick Answer shortcut registers once when the island HWND is created",
                handle!=IntPtr.Zero && attempts==1 && registration==(handle,0x4C58,0x4001u,0xC0u));
        }
        finally
        {
            settings.QuickAnswerEnabled=previous;
            startupIsland.Cleanup();
            startupIsland.Close();
        }
    }
}
