using System;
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
        settings.QuickAnswerEnabled=true;settings.QuickAnswerKey="D";app.ChangeSettings();
        check("Reserved shortcut is rejected before registration",registrationAttempts==0 && app.QuickAnswerHotkeyStatus.Contains("screen drawing"));
        settings.QuickAnswerKey="Y";settings.QuickAnswerModifiers="Ctrl+Shift";app.ChangeSettings();
        check("Windows registration failure is shown with the configured chord",registrationAttempts==1 && app.QuickAnswerHotkeyStatus.Contains("in use") && modifiers==0x4006 && key=='Y');
        acceptRegistration=true;settings.QuickAnswerKey="Q";app.ChangeSettings();
        check("A new chord registers and clears the conflict",registrationAttempts==2 && app.QuickAnswerHotkeyStatus=="Quick Answer · Ctrl+Shift+Q");
        var preferences=new SettingsWindow(app){ShowActivated=false};
        preferences.OpenAiSettings();
        preferences.Show();
        preferences.UpdateLayout();
        check("Naby AI settings expose the enable switch, shortcut and Never choice",
            Diagnostics.Descendants(preferences).OfType<CheckBox>().Any(c=>UI.Identity(c)=="Enable Quick Answer shortcut") &&
            Diagnostics.Descendants(preferences).OfType<ComboBox>().Any(c=>UI.Identity(c)=="Quick Answer key") &&
            Diagnostics.Descendants(preferences).OfType<ComboBox>().Any(c=>UI.Identity(c)=="Dismiss answer after" && c.Items.Contains("Never")));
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

        settings.QuickAnswerSeconds=1;
        var slow=new TaskCompletionSource<AssistantReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        transport.Respond=_=>slow.Task;
        island.Reveal(false);
        window=island.ShowQuickAnswer("",Ask);
        TextField(window,"Question").Text="Fixture for timed dismissal.";
        Click(Button(window,"Ask"));
        await Task.Delay(1150);
        check("Timed dismissal does not start while the provider is still working",window.IsVisible && Has(window,"Asking"));
        slow.SetResult(new AssistantReply(answer,[]));
        await WaitFor(()=>!window.IsVisible,2400);
        check("Auto-dismiss closes the answer and leaves the expanded island in place",!window.IsVisible && island.IsExpanded);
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

        TextBox? TextFieldOrNull(Window target,string name)=>Diagnostics.Descendants(target).OfType<TextBox>().FirstOrDefault(t=>AutomationProperties.GetName(t)==name);
        TextBox TextField(Window target,string name)=>TextFieldOrNull(target,name)??throw new InvalidOperationException("Missing field: "+name);
        Button Button(Window target,string name)=>Diagnostics.Descendants(target).OfType<Button>().First(b=>Equals(b.Content,name));
        bool Has(Window target,string text)=>Diagnostics.Descendants(target).OfType<TextBlock>().Any(t=>t.Text.Contains(text,StringComparison.Ordinal));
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
}
