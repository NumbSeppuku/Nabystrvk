using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace NabyScape;

internal static class ZenSelectionDiagnostics
{
    internal static async Task Run(App app,OverlayWindow notch,Action<string,bool> check,Action<string> capture)
    {
        const string selection="Which planet is closest to the Sun?\nA. Earth\nB. Mercury\nC. Mars";
        check("Permission defaults to off",!app.Settings.ZenSelectionEnabled);
        check("Reject empty, multiple questions, skipped letters, and invisible controls",
            ZenQuestion.Parse("")==null && ZenQuestion.Parse(selection+"\nWhat else?\nA. Red\nB. Blue")==null &&
            ZenQuestion.Parse(selection.Replace("B. Mercury","D. Mercury"))==null && ZenQuestion.Parse(selection+"\u202e")==null);
        check("Only the exact letter and selected option can surface",ZenQuestion.Parse(selection)?.Verify("B. Venus")=="No confident match");
        check("Only the allowlisted Gecko invocation starts the native host",
            ZenSelectionBridge.IsHostInvocation(["app.nabyscape.zen_selection.json",ZenSelectionBridge.ExtensionId]) &&
            !ZenSelectionBridge.IsHostInvocation(["app.nabyscape.zen_selection.json","other@example.invalid"]));
        var saved=new Settings{ZenSelectionEnabled=true};
        app.Store.Save("preference-backup",saved);
        var optedOut=new Settings();
        PreferenceReset.Restore(app.Store,optedOut);
        check("Restoring preferences cannot grant browser consent",!optedOut.ZenSelectionEnabled);

        var reply=new TaskCompletionSource<AssistantReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport=new QuickAnswerTests.Transport(""){Respond=token=>reply.Task.WaitAsync(token)};
        var provider=new AssistantProvider{Id="fixture",BaseUrl="https://fixture.invalid",Protocol="Gemini",Model="fixture"};
        string pipeName="NabyScape.ZenSelection.Fixture."+Guid.NewGuid().ToString("N");
        bool enabled=false;
        using var bridge=new ZenSelectionBridge(pipeName,async (question,token)=>
            await app.Dispatcher.InvokeAsync(()=>enabled && notch.TryZenSelection(question,(q,ct)=>
                QuickAnswer.Ask(true,provider,new AssistantMemoryKeys(),transport,q.Input,ct)),DispatcherPriority.Normal,token).Task);
        notch.Collapse();
        check("Opt-out blocks request at the native receiver",!await Deliver(new {selection},pipeName) && transport.Requests==0);
        enabled=true;
        check("Native receiver rejects messages containing URL or image fields",
            !await Deliver(new {selection,url="https://fixture.invalid/"},pipeName) &&
            !await Deliver(new {selection,image="unused"},pipeName) && transport.Requests==0);
        var elapsed=Stopwatch.StartNew();
        check("Native framing and user-local pipe deliver one accepted selection",await Deliver(new {selection},pipeName));
        check("Loading is in the visible collapsed notch, without another window",
            notch.IsVisible && !notch.IsExpanded && notch.ZenAnswerText=="Getting answer…" && Application.Current.Windows.Count==1);
        check("One text-only, untrusted-context request with no tools",
            transport.Requests==1 && transport.ToolCount==0 && transport.Messages[^1].ImageDataUrl==null &&
            transport.Messages[^1].Text=="Question:\nWhich option answers the selected question?\n\nProvided context:\n"+selection);
        check("A pending request cannot start another provider call",!await Deliver(new {selection},pipeName) && transport.Requests==1);
        await Task.Delay(450);
        reply.SetResult(new("B. Mercury",[]));
        while(notch.ZenAnswerText=="Getting answer…" && elapsed.ElapsedMilliseconds<3000)await Task.Delay(10);
        var answerAge=Stopwatch.StartNew();
        check($"Answer rendered at {elapsed.ElapsedMilliseconds} ms with simulated provider delay",
            notch.ZenAnswerText=="B. Mercury" && !notch.IsExpanded);
        capture("zen-selection-dark");
        await Task.Delay(9250);
        check("Answer remains visible before 10 seconds",notch.ZenAnswerText=="B. Mercury");
        while(notch.ZenAnswerText!=null && answerAge.ElapsedMilliseconds<12000)await Task.Delay(15);
        check($"Answer dismissed at {answerAge.ElapsedMilliseconds} ms from result",
            notch.ZenAnswerText==null && answerAge.ElapsedMilliseconds is >=9900 and <12000);
        app.Settings.ColorTheme="Light";app.Settings.CollapsedSameColor=true;app.ChangeSettings();
        check("Second selection reaches the light-theme notch",await Deliver(new {selection},pipeName) && notch.ZenAnswerText=="B. Mercury");
        capture("zen-selection-light");
        notch.ClickZenAnswerForDiagnostics();
        check("Click dismisses without opening the island",notch.ZenAnswerText==null && !notch.IsExpanded);
    }

    private static async Task<bool> Deliver(object value,string pipeName)
    {
        var payload=JsonSerializer.SerializeToUtf8Bytes(value);
        var input=new byte[payload.Length+4];
        BinaryPrimitives.WriteInt32LittleEndian(input,payload.Length);
        payload.CopyTo(input,4);
        using var response=new MemoryStream();
        await ZenSelectionBridge.RunHost(new MemoryStream(input),response,pipeName);
        var bytes=response.ToArray();
        return bytes.Length>4 && BinaryPrimitives.ReadInt32LittleEndian(bytes)==bytes.Length-4 &&
            bytes.AsSpan(4).SequenceEqual("{\"accepted\":true}"u8);
    }
}
