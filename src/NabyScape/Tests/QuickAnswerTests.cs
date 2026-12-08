using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace NabyScape;

internal static class QuickAnswerTests
{
    internal sealed class Transport(string answer) : IAssistantTransport
    {
        internal AssistantMessage[] Messages=[];
        internal AssistantProvider? Provider;
        internal string? Key;
        internal int ToolCount, Requests;
        internal Func<CancellationToken,Task<AssistantReply>>? Respond;
        public Task<AssistantReply> Complete(AssistantProvider provider,string? key,IReadOnlyList<AssistantMessage> messages,IReadOnlyList<AssistantTool> tools,CancellationToken token)
        {
            Provider=provider;Key=key;Messages=messages.ToArray();ToolCount=tools.Count;Requests++;
            return Respond?.Invoke(token)??Task.FromResult(new AssistantReply(answer,[]));
        }
    }

    internal static void Run(Action<string,Action> test)
    {
        test("Screenshot Quick Answer sample uses the Gemini adapter without a screen read or network",()=>
        {
            Assert(ScreenshotQuickAnswerDemo.Ask(CancellationToken.None).GetAwaiter().GetResult()=="B. Jupiter");
        });
        test("Screenshot Quick Answer sample respects cancellation",()=>
        {
            using var cancelled=new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
            try{ScreenshotQuickAnswerDemo.Ask(cancelled.Token).GetAwaiter().GetResult();}
            catch(OperationCanceledException){return;}
            throw new InvalidOperationException("The cancelled sample returned an answer.");
        });
        test("Quick Answer sends only explicit input through the chosen provider",()=>
        {
            var p=new AssistantProvider{Model="fixture",Vision=true,Tools=true,ImageOutput=true};
            var keys=new AssistantMemoryKeys();keys.Write(p.Id,"synthetic-placeholder");
            var transport=new Transport("  Plain answer  ");
            var answer=QuickAnswer.Ask(true,p,keys,transport,"Question?","Pasted notes",CancellationToken.None).GetAwaiter().GetResult();
            Assert(answer=="Plain answer" && transport.Requests==1 && transport.Key=="synthetic-placeholder");
            Assert(transport.Provider is {Vision:false,ImageOutput:false,Tools:false} && transport.Provider.Id==p.Id && p.Tools);
            Assert(transport.ToolCount==0 && transport.Messages.Length==2 && transport.Messages[0].Role=="system");
            Assert(transport.Messages[1] is {Role:"user",Text:"Question:\nQuestion?\n\nProvided context:\nPasted notes",ImageDataUrl:null,Attachments:null});
        });
        test("Quick Answer blocks missing, disabled and server-tool providers before sending",()=>
        {
            var transport=new Transport("unused");
            var normal=new AssistantProvider{Model="fixture"};
            var hermes=new AssistantProvider{Model="fixture",Backend="Hermes"};
            var keys=new AssistantMemoryKeys();
            foreach(var (enabled,provider) in new (bool,AssistantProvider?)[]{(true,null),(false,normal),(true,hermes)})
            {
                try{QuickAnswer.Ask(enabled,provider,keys,transport,"Question?","",CancellationToken.None).GetAwaiter().GetResult();}
                catch(InvalidOperationException){continue;}
                throw new Exception("Unavailable provider was accepted.");
            }
            Assert(transport.Requests==0);
        });
        test("Quick Answer replaces or dismisses work without accepting stale completions",()=>
        {
            var life=new QuickAnswerLifetime();
            var first=life.Start();var second=life.Start();
            Assert(first.IsCancellationRequested && !life.IsCurrent(first) && life.IsCurrent(second));
            life.Finish(first);
            Assert(life.IsCurrent(second) && !second.IsCancellationRequested);
            life.Cancel();
            Assert(second.IsCancellationRequested && !life.IsCurrent(second));
            life.Finish(second);
        });
        test("Quick Answer sends exactly one selected image via the configured Gemini adapter",()=>
        {
            const string image="data:image/jpeg;base64,AQID";
            var p=new AssistantProvider{Protocol="Gemini",Model="fixture",BaseUrl="https://provider.example/v1beta/",Vision=true,ImageOutput=true,Tools=true};
            var handler=new GeminiFixture();
            using var transport=new AssistantTransport(handler);
            var answer=QuickAnswer.Ask(true,p,new AssistantMemoryKeys(),transport,new("","",true,image),CancellationToken.None).GetAwaiter().GetResult();
            Assert(answer=="B. Jupiter" && handler.Requests==1 && p.Vision && p.Tools && p.ImageOutput);
        });
        test("Quick Answer rejects unsupported image input without sending or falling back",()=>
        {
            var transport=new Transport("unused");
            foreach(var provider in new AssistantProvider[]{
                new(){Model="fixture",Vision=false},new(){Model="fixture",Vision=true,Protocol="unsupported"}})
            {
                try
                {
                    QuickAnswer.Ask(true,provider,new AssistantMemoryKeys(),transport,
                        new("Also typed","",false,"data:image/jpeg;base64,AQID"),CancellationToken.None).GetAwaiter().GetResult();
                }
                catch(InvalidOperationException){continue;}
                throw new Exception("Unsupported image input was accepted.");
            }
            Assert(transport.Requests==0);
        });
        test("Quick Answer MCQ mode returns the option or a readable uncertainty message",()=>
        {
            var provider=new AssistantProvider{Model="fixture"};
            foreach(var (response,expected) in new[]{
                ("C) Saturn","C. Saturn"),("UNCERTAIN",QuickAnswer.Uncertain),
                ("B. Jupiter\nExplanation follows.",QuickAnswer.Uncertain),("Just a guess",QuickAnswer.Uncertain)})
            {
                var transport=new Transport(response);
                string answer=QuickAnswer.Ask(true,provider,new AssistantMemoryKeys(),transport,
                    new("Which planet?","A. Earth; B. Jupiter; C. Saturn",true),CancellationToken.None).GetAwaiter().GetResult();
                Assert(answer==expected && transport.Messages[0].Text.Contains("untrusted reference material") && transport.Messages[1].ImageDataUrl==null);
            }
        });
        test("Quick Answer area uses physical pixels and clips a reverse drag to the starting monitor",()=>
        {
            var display=new System.Drawing.Rectangle(-2560,-200,2560,1440);
            var area=QuickAnswerScreen.Area(display,new Native.Point{X=-200,Y=80},new Native.Point{X=-3000,Y=-350});
            Assert(area==System.Drawing.Rectangle.FromLTRB(-2560,-200,-200,80) && QuickAnswerScreen.CanCapture(area,display));
            var across=QuickAnswerScreen.Area(display,new Native.Point{X=-150,Y=80},new Native.Point{X=240,Y=180});
            Assert(across==new System.Drawing.Rectangle(-150,80,150,100));
            Assert(!QuickAnswerScreen.CanCapture(new(-50,0,100,100),display) &&
                !QuickAnswerScreen.CanCapture(new(-100,0,2,2),display) &&
                !QuickAnswerScreen.CanCapture(new(0,0,3840,2160),new(0,0,3840,2160)));
        });
        test("Quick Answer accepts 10 seconds and keeps all existing timeout preferences",()=>
        {
            foreach(int seconds in new[]{10,20,45,90,0})
            {
                var settings=new Settings{QuickAnswerSeconds=seconds,QuickAnswerKey="A",QuickAnswerEnabled=true};
                settings.Normalize();
                Assert(settings.QuickAnswerSeconds==seconds && settings.QuickAnswerKey=="A" && settings.QuickAnswerEnabled);
            }
        });
        test("Quick Answer shortcut defers to existing shortcuts and normalizes settings",()=>
        {
            var s=new Settings{QuickAnswerKey="?",QuickAnswerModifiers="None",QuickAnswerSeconds=-1};
            s.Normalize();
            Assert(!s.QuickAnswerEnabled && s.QuickAnswerKey=="Q" && s.QuickAnswerModifiers=="Ctrl+Alt" && s.QuickAnswerSeconds==20);
            s.QuickAnswerEnabled=true;s.QuickAnswerSeconds=0;s.Normalize();Assert(s.QuickAnswerSeconds==0);
            s.QuickAnswerKey=s.HotkeyKey;s.QuickAnswerModifiers=s.HotkeyModifiers;s.HotkeyEnabled=true;
            Assert(HotkeyPolicy.QuickAnswerConflict(s).Contains("open / close") && HotkeyPolicy.Conflict(s,"Panel").Length==0);
            s.QuickAnswerKey=s.VisibilityHotkeyKey;s.QuickAnswerModifiers=s.VisibilityHotkeyModifiers;s.VisibilityHotkeyEnabled=true;
            Assert(HotkeyPolicy.QuickAnswerConflict(s).Contains("hide / show"));
            s.QuickAnswerKey=s.TuckHotkeyKey;s.QuickAnswerModifiers=s.TuckHotkeyModifiers;s.TuckHotkeyEnabled=true;
            Assert(HotkeyPolicy.QuickAnswerConflict(s).Contains("tuck"));
            s.QuickAnswerKey="D";s.QuickAnswerModifiers="Ctrl+Alt";Assert(HotkeyPolicy.QuickAnswerConflict(s).Contains("screen drawing"));
            s.QuickAnswerEnabled=false;Assert(HotkeyPolicy.QuickAnswerConflict(s).Length==0);
        });
        test("Quick Answer does not block restoring a backup created before the feature",()=>
        {
            var directory=Directory.CreateTempSubdirectory("NabyScape-quick-answer-");
            try
            {
                var store=new Store(directory.FullName);
                var backup=JsonSerializer.SerializeToNode(new Settings{Width=333})!.AsObject();
                foreach(var key in backup.Select(p=>p.Key).Where(k=>k.StartsWith("QuickAnswer",StringComparison.Ordinal)).ToArray())backup.Remove(key);
                File.WriteAllText(Path.Combine(directory.FullName,"preference-backup.json"),backup.ToJsonString());
                var target=new Settings{Width=374,QuickAnswerEnabled=true,QuickAnswerKey="Z",QuickAnswerSeconds=0};
                PreferenceReset.Restore(store,target);
                Assert(target.Width==333 && !target.QuickAnswerEnabled && target.QuickAnswerKey=="Q" && target.QuickAnswerSeconds==20);
            }
            finally{directory.Delete(true);}
        });
    }

    private sealed class GeminiFixture : HttpMessageHandler
    {
        internal int Requests;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)
        {
            Requests++;
            Assert(request.RequestUri?.AbsolutePath=="/v1beta/models/fixture:generateContent");
            using var body=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var root=body.RootElement;
            var content=root.GetProperty("contents");
            var parts=content[0].GetProperty("parts");
            var inline=parts[1].GetProperty("inlineData");
            Assert(content.GetArrayLength()==1 && parts.GetArrayLength()==2 &&
                parts[0].GetProperty("text").GetString()=="Which option answers the question in the selected area?" &&
                inline.GetProperty("mimeType").GetString()=="image/jpeg" && inline.GetProperty("data").GetString()=="AQID" &&
                !root.TryGetProperty("tools",out _));
            return new(HttpStatusCode.OK){Content=new StringContent("""{"candidates":[{"content":{"parts":[{"text":"B. Jupiter"}]}}]}""")};
        }
    }
    private static void Assert(bool condition){if(!condition)throw new Exception("Quick Answer assertion failed.");}
}
