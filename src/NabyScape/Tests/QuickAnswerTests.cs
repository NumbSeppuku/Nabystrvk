using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    private static void Assert(bool condition){if(!condition)throw new Exception("Quick Answer assertion failed.");}
}
