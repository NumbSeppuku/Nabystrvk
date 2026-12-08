using System;
using System.Drawing;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace NabyScape;

public sealed partial class OverlayWindow
{
    private readonly QuickAnswerLifetime screenshotDemoLifetime=new();

    internal void DispatchScreenshotAnswerHotkey()
    {
        if(quickAnswerHotkeyRegistered)
            Dispatcher.BeginInvoke(()=>{if(quickAnswerHotkeyRegistered && app.Settings.QuickAnswerEnabled)InvokeScreenshotQuickAnswer();});
    }

    internal void InvokeScreenshotQuickAnswer()
    {
        screenshotDemoLifetime.Cancel();
        SetScreenshotAnswer("Screenshot Quick Answer is unavailable. Nothing captured or sent.");
    }

    internal async Task DemoScreenshotQuickAnswer()
    {
        ScreenshotAnswerDismissed-=screenshotDemoLifetime.Cancel;
        ScreenshotAnswerDismissed+=screenshotDemoLifetime.Cancel;
        var request=screenshotDemoLifetime.Start();
        SetScreenshotAnswer("Answering a sample question…",true);
        try
        {
            string answer=await ScreenshotQuickAnswerDemo.Ask(request.Token);
            if(screenshotDemoLifetime.IsCurrent(request))SetScreenshotAnswer(answer);
        }
        catch(Exception)
        {
            if(screenshotDemoLifetime.IsCurrent(request))SetScreenshotAnswer("The sample answer is unavailable.");
        }
        finally{screenshotDemoLifetime.Finish(request);}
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
        return await QuickAnswer.Ask(true,provider,new AssistantMemoryKeys(),transport,new("","",true,image),token);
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
