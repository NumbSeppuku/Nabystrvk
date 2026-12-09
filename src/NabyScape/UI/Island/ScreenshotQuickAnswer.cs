using System;
using System.Drawing;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace NabyScape;

internal static class ScreenshotAnswerHotkey
{
    internal const string Label="Alt+` (backtick)";
    internal const uint Alt=0x0001,NoRepeat=0x4000,Backtick=0xC0;
    internal const uint RegistrationModifiers=Alt|NoRepeat;
    internal static bool Matches(IntPtr chord)=>unchecked((uint)chord.ToInt64())==((Backtick<<16)|Alt);
}

public sealed partial class OverlayWindow
{
    private readonly QuickAnswerLifetime screenshotAnswerLifetime=new();
    internal sealed record ScreenshotAnswerFixture(Func<bool> Active,Func<ScreenshotDisplay[]> Displays,Func<string?> Provider,
        Func<ScreenshotDisplay,CancellationToken,Task<string>> Capture,Func<string,CancellationToken,Task<string>> Send);
    internal ScreenshotAnswerFixture? DiagnosticScreenshotAnswer {get;set;}

    internal void CancelScreenshotAnswer()
    {
        screenshotAnswerLifetime.Cancel();
        ClearScreenshotAnswer();
    }

    internal void DispatchScreenshotAnswerHotkey(IntPtr chord)
    {
        if(quickAnswerHotkeyRegistered && ScreenshotAnswerHotkey.Matches(chord))
            Dispatcher.BeginInvoke(()=>{if(quickAnswerHotkeyRegistered && app.Settings.QuickAnswerEnabled)InvokeScreenshotQuickAnswer();});
    }

    internal void InvokeScreenshotQuickAnswer()
    {
        CancelScreenshotAnswer();
        if(userHidden || dockEditing)return;
#if LOCAL_PREVIEW
        SetScreenshotAnswer(ScreenshotAnswerRequest.Setup);
#else
        var fixture=DiagnosticRun && app.IsolatedDiagnostics?DiagnosticScreenshotAnswer:null;
        if(DiagnosticRun && fixture==null || !app.Settings.QuickAnswerEnabled || app.Settings.ScreenshotAnswerConsent==null)
        {
            SetScreenshotAnswer(ScreenshotAnswerRequest.Setup);
            return;
        }
        _=RunScreenshotAnswer(fixture);
#endif
    }

    private async Task RunScreenshotAnswer(ScreenshotAnswerFixture? fixture)
    {
        var request=screenshotAnswerLifetime.Start();
        var consent=app.Settings.ScreenshotAnswerConsent;
        var ai=app.Assistant;
        try
        {
            if(!IsActive() || fixture==null && !ScreenshotMonitorCapture.IsSupported())
                throw new QuickAnswerCaptureException(ScreenshotAnswerRequest.Unavailable);
            string answer=await ScreenshotAnswerRequest.Run(Resolve,Capture,Send,request.Token);
            if(screenshotAnswerLifetime.IsCurrent(request))SetScreenshotAnswer(answer);
        }
        catch(QuickAnswerCaptureException ex)
        {
            if(screenshotAnswerLifetime.IsCurrent(request))SetScreenshotAnswer(ex.Message);
        }
        catch(OperationCanceledException)
        {
            if(screenshotAnswerLifetime.IsCurrent(request))SetScreenshotAnswer("Screenshot Quick Answer timed out.");
        }
        catch(Exception)
        {
            if(screenshotAnswerLifetime.IsCurrent(request))SetScreenshotAnswer("Screenshot Quick Answer failed. Check Gemini and try again.");
        }
        finally{screenshotAnswerLifetime.Finish(request);}

        ScreenshotDisplay? Resolve()
        {
            if(userHidden || dockEditing || !app.Settings.QuickAnswerEnabled || app.Settings.ScreenshotAnswerConsent!=consent ||
                !IsActive())return null;
            try{return ScreenshotAnswerRequest.Select(consent,fixture==null?ai.ScreenshotProviderKey:fixture.Provider(),
                fixture==null?ScreenshotDisplays.Read():fixture.Displays());}
            catch(Exception){return null;}
        }
        bool IsActive()=>fixture?.Active()??ScreenshotDisplays.ActiveDesktop();
        async Task<string> Capture(ScreenshotDisplay display,CancellationToken token)
        {
            try{return await (fixture==null
                ?ScreenshotMonitorCapture.Capture(display.Handle,display.Width,display.Height,token)
                :fixture.Capture(display,token));}
            catch(Exception) when(!token.IsCancellationRequested){throw new QuickAnswerCaptureException(ScreenshotAnswerRequest.Unavailable);}
        }
        Task<string> Send(string image,CancellationToken token)
        {
            SetScreenshotAnswer("Asking Gemini…",true);
            return fixture==null?ai.AskQuickAnswer(new("","",ImageDataUrl:image,Screenshot:true),token):fixture.Send(image,token);
        }
    }

    internal async Task DemoScreenshotQuickAnswer()
    {
        var request=screenshotAnswerLifetime.Start();
        SetScreenshotAnswer("Answering a sample question…",true);
        try
        {
            string answer=await ScreenshotQuickAnswerDemo.Ask(request.Token);
            if(screenshotAnswerLifetime.IsCurrent(request))SetScreenshotAnswer(answer);
        }
        catch(Exception)
        {
            if(screenshotAnswerLifetime.IsCurrent(request))SetScreenshotAnswer("The sample answer is unavailable.");
        }
        finally{screenshotAnswerLifetime.Finish(request);}
    }
}

internal static class ScreenshotQuickAnswerDemo
{
    internal static async Task<string> Ask(CancellationToken token)
    {
        using var sample=new Bitmap(420,132);
        using(var graphics=Graphics.FromImage(sample))
        using(var font=new Font("Segoe UI",14))
        {
            graphics.Clear(Color.White);
            graphics.DrawString("Which planet is largest?\nA. Earth\nB. Jupiter\nC. Saturn",font,Brushes.Black,12,10);
        }
        string image=QuickAnswerScreen.Encode(sample).DataUrl;
        var provider=new AssistantProvider{Protocol="Gemini",BaseUrl="https://screenshot-demo.invalid/v1beta/",Model="synthetic",Vision=true};
        using var transport=new AssistantTransport(new SampleHandler(image["data:image/jpeg;base64,".Length..]));
        var display=new ScreenshotDisplay(new IntPtr(1),"demo","Sample display",0,0,420,132,true);
        return await ScreenshotAnswerRequest.Run(()=>display,(_,_)=>Task.FromResult(image),
            (pixels,t)=>QuickAnswer.Ask(true,provider,new AssistantMemoryKeys(),transport,new("","",ImageDataUrl:pixels,Screenshot:true),t),token);
    }

    private sealed class SampleHandler(string image) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            using var json=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var parts=json.RootElement.GetProperty("contents").EnumerateArray().Single().GetProperty("parts").EnumerateArray();
            var attachment=parts.Single(part=>part.TryGetProperty("inlineData",out _)).GetProperty("inlineData");
            if(request.RequestUri?.Host!="screenshot-demo.invalid" || attachment.GetProperty("mimeType").GetString()!="image/jpeg" ||
                attachment.GetProperty("data").GetString()!=image || json.RootElement.TryGetProperty("tools",out _))
                throw new InvalidOperationException("Unexpected sample request.");
            await Task.Delay(600,token);
            return new HttpResponseMessage(HttpStatusCode.OK){
                Content=new StringContent("""{"candidates":[{"content":{"parts":[{"text":"B. Jupiter"}]}}]}""")
            };
        }
    }
}
