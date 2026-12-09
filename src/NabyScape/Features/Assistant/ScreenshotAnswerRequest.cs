using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace NabyScape;

public sealed record ScreenshotAnswerConsent(string Display,string Layout,string Provider);

internal static class ScreenshotAnswerRequest
{
    internal const string Setup="Set up Screenshot Quick Answer in Settings → AI. Nothing sent.";
    internal const string Changed="Display or Gemini settings changed. Confirm again in Settings → AI.";
    internal const string Unavailable="Windows couldn't capture the selected display. Nothing sent.";

    internal static string? ProviderKey(bool enabled,AssistantProvider? provider)
    {
        if(QuickAnswer.ScreenUnavailable(enabled,provider).Length!=0 || provider?.Protocol!="Gemini" ||
            !Uri.TryCreate(provider.BaseUrl,UriKind.Absolute,out var endpoint) ||
            endpoint.Scheme!="https" || endpoint.Host!="generativelanguage.googleapis.com" ||
            !endpoint.IsDefaultPort || endpoint.UserInfo.Length!=0 || endpoint.Query.Length!=0 || endpoint.Fragment.Length!=0)
            return null;
        return ScreenshotDisplays.Hash($"{provider.Id}\n{endpoint.AbsoluteUri}\n{provider.Model}");
    }

    internal static ScreenshotDisplay? Select(ScreenshotAnswerConsent? consent,string? provider,ScreenshotDisplay[] displays)
    {
        if(consent==null || provider==null || consent.Provider!=provider ||
            consent.Layout!=ScreenshotDisplays.Fingerprint(displays))return null;
        var matches=displays.Where(d=>d.Key==consent.Display && d.Handle!=IntPtr.Zero && d.Width>0 && d.Height>0).ToArray();
        return matches.Length==1?matches[0]:null;
    }

    internal static async Task<string> Run(Func<ScreenshotDisplay?> resolve,
        Func<ScreenshotDisplay,CancellationToken,Task<string>> capture,
        Func<string,CancellationToken,Task<string>> send,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var display=resolve()??throw new QuickAnswerCaptureException(Changed);
        string image=await capture(display,token);
        token.ThrowIfCancellationRequested();
        if(string.IsNullOrWhiteSpace(image))throw new QuickAnswerCaptureException(Unavailable);
        if(resolve()!=display)throw new QuickAnswerCaptureException(Changed);
        return await send(image,token);
    }
}
