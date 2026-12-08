using System.Windows.Threading;

namespace NabyScape;

public sealed partial class App
{
    private ZenSelectionBridge? zenSelectionBridge;

    private void ConfigureZenSelection()
    {
        if(diagnosticMode)return;
        if(!Settings.ZenSelectionEnabled)
        {
            zenSelectionBridge?.Dispose();zenSelectionBridge=null;
            overlay?.DismissZenSelection();
            return;
        }
        zenSelectionBridge??=new(ZenSelectionBridge.PipeName,async (question,token)=>
            await Dispatcher.InvokeAsync(()=>Settings.ZenSelectionEnabled && Assistant.ZenSelectionAvailable &&
                overlay?.TryZenSelection(question,Assistant.AskZenSelection)==true,DispatcherPriority.Normal,token).Task);
    }
}
