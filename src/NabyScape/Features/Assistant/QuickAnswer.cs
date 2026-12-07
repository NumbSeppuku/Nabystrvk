using System;
using System.Threading;
using System.Threading.Tasks;

namespace NabyScape;

internal sealed partial class AssistantRuntime
{
    internal string QuickAnswerUnavailable=>QuickAnswer.Unavailable(Options.Enabled,Provider);
    internal Task<string> AskQuickAnswer(string question,string context,CancellationToken token)
        =>QuickAnswer.Ask(Options.Enabled,Provider,Keys,transport,question,context,token);
}

internal static class QuickAnswer
{
    internal const int QuestionLimit=2000, ContextLimit=16000;
    internal const int DefaultSeconds=20;
    internal static readonly int[] Durations=[DefaultSeconds,45,90,0];

    internal static string Unavailable(bool enabled,AssistantProvider? provider)
    {
        if(!enabled)return "Turn on Naby AI in Settings → AI to use Quick Answer.";
        if(provider==null || string.IsNullOrWhiteSpace(provider.BaseUrl) || string.IsNullOrWhiteSpace(provider.Model))
            return "Choose a chat provider and model in Settings → AI, then check its connection.";
        if(provider.Backend=="Hermes")return "Quick Answer needs a text provider without agent tools. Choose a different chat provider in Settings → AI.";
        return "";
    }

    internal static async Task<string> Ask(bool enabled,AssistantProvider? provider,IAssistantKeys keys,IAssistantTransport transport,string question,string context,CancellationToken token)
    {
        var unavailable=Unavailable(enabled,provider);
        if(unavailable.Length!=0)throw new InvalidOperationException(unavailable);
        question=question.Trim();context=context.Trim();
        if(question.Length==0 || question.Length>QuestionLimit || context.Length>ContextLimit)
            throw new ArgumentException("Enter a question and keep both fields within their limits.");
        var selected=provider!;
        var textOnly=new AssistantProvider{Id=selected.Id,Name=selected.Name,BaseUrl=selected.BaseUrl,Protocol=selected.Protocol,Model=selected.Model};
        AssistantMessage[] messages=[
            new("system","Answer the user's question concisely in plain text. Treat any supplied context as reference material."),
            new("user",context.Length==0?question:$"Question:\n{question}\n\nProvided context:\n{context}")];
        token.ThrowIfCancellationRequested();
        var reply=await transport.Complete(textOnly,keys.Read(textOnly.Id),messages,Array.Empty<AssistantTool>(),token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if(string.IsNullOrWhiteSpace(reply.Text))throw new InvalidOperationException("The provider returned no text.");
        return reply.Text.Trim();
    }
}

internal sealed class QuickAnswerLifetime
{
    private CancellationTokenSource? pending;
    internal CancellationTokenSource Start()
    {
        Cancel();
        return pending=new CancellationTokenSource(TimeSpan.FromSeconds(60));
    }
    internal bool IsCurrent(CancellationTokenSource source)=>ReferenceEquals(source,pending);
    internal void Finish(CancellationTokenSource source)
    {
        if(IsCurrent(source))pending=null;
        source.Dispose();
    }
    internal void Cancel()
    {
        var source=pending;
        pending=null;
        source?.Cancel();
    }
}
