using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace NabyScape;

internal sealed record ZenQuestion(QuickAnswerInput Input,IReadOnlyDictionary<char,string> Choices)
{
    internal const int Limit=2500;
    private static readonly Regex Choice=new(@"\A([A-H])[.)]\s+(.{1,180})\z",RegexOptions.CultureInvariant);

    internal static ZenQuestion? Parse(string text)
    {
        if(text.Length>Limit)return null;
        foreach(char c in text)
            if((char.IsControl(c) && c is not ('\n' or '\r' or '\t')) ||
               char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format)return null;
        var lines=text.ReplaceLineEndings("\n").Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
        if(lines.Length is <3 or >9 || lines[0].Length>QuickAnswer.QuestionLimit ||
           !lines[0].EndsWith('?') || lines[0].IndexOf('?')!=lines[0].Length-1 || Choice.IsMatch(lines[0]))return null;
        var choices=new Dictionary<char,string>();
        for(int i=1;i<lines.Length;i++)
        {
            var match=Choice.Match(lines[i]);
            char key=(char)('A'+i-1);
            if(!match.Success || match.Groups[1].Value[0]!=key || match.Groups[2].Value.Contains('?'))return null;
            string value=match.Groups[2].Value;
            if(choices.ContainsValue(value))return null;
            choices.Add(key,value);
        }
        return new(new("Which option answers the selected question?",string.Join('\n',lines),true),choices);
    }

    internal string Verify(string answer)
        =>answer.Length>3 && Choices.TryGetValue(answer[0],out var choice) && answer==$"{answer[0]}. {choice}"
            ?answer:"No confident match";
}

internal sealed partial class AssistantRuntime
{
    internal bool ZenSelectionAvailable=>Options.Enabled && Provider is {Backend:not "Hermes",Protocol:"Gemini"} p &&
        !string.IsNullOrWhiteSpace(p.Model) && Uri.TryCreate(p.BaseUrl,UriKind.Absolute,out var uri) &&
        uri.Scheme=="https" && uri.Host=="generativelanguage.googleapis.com" && uri.IsDefaultPort &&
        uri.UserInfo.Length==0 && uri.Query.Length==0 && uri.Fragment.Length==0 && uri.AbsolutePath is "/v1beta/" or "/v1/" or "/v1beta" or "/v1";

    internal Task<string> AskZenSelection(ZenQuestion question,CancellationToken token)
        =>ZenSelectionAvailable?AskQuickAnswer(question.Input,token):throw new InvalidOperationException();
}
