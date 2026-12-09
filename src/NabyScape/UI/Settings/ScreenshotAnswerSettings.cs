#if !LOCAL_PREVIEW
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace NabyScape;

public sealed partial class SettingsWindow
{
    private Border ScreenshotAnswerControls()
    {
        var settings=app.Settings;
        var displays=new ComboBox{DisplayMemberPath=nameof(ScreenshotDisplay.Label)};
        UI.Named(displays,"Display to send to Gemini");
        var state=UI.Text("",11,UI.Muted);
        state.TextWrapping=TextWrapping.Wrap;
        var disclosure=UI.Text(
            "Each Alt+backtick press sends one screenshot of the entire selected display to Google Gemini, including visible notifications and private material. Windows may redact protected content.",11,UI.Muted);
        var handling=UI.Text(
            "No background capture. NabyScape does not save screenshots or answers; Google handles submitted data under its own terms.",11,UI.Muted);
        disclosure.TextWrapping=handling.TextWrapping=TextWrapping.Wrap;
        var label=UI.Text("Alt+backtick uses the key below Esc on a US keyboard. The key may differ on other layouts.",11,UI.Muted);
        label.TextWrapping=TextWrapping.Wrap;
        string layout="";
        string? identified=null;
        Window? marker=null;
        var identify=UI.Button("Show a marker on this display");
        var enable=UI.Button("Allow Alt+backtick to send this display to Gemini");
        var disable=UI.Button("Turn off screenshot sending");
        identify.Click+=(_,_)=>{
            if(displays.SelectedItem is not ScreenshotDisplay chosen)return;
            if(!Current(chosen,out _)){RefreshList();return;}
            CloseMarker();
            marker=ShowScreenshotDisplayMarker(chosen);
            if(marker!=null){identified=chosen.Key;RefreshButtons();}
            else state.Text="Couldn't mark that display. Refresh the list and try again.";
        };
        enable.Click+=(_,_)=>{
            if(displays.SelectedItem is not ScreenshotDisplay chosen || identified!=chosen.Key)return;
            if(!Current(chosen,out var currentLayout)){RefreshList();return;}
            var provider=app.Assistant.ScreenshotProviderKey;
            if(provider==null){state.Text="Enable Naby AI and save an image-capable Google Gemini model and key above.";return;}
            if(!ScreenshotMonitorCapture.IsSupported()){state.Text="Windows Graphics Capture is unavailable on this device.";return;}
            CloseMarker();
            settings.ScreenshotAnswerConsent=new(chosen.Key,currentLayout,provider);
            settings.QuickAnswerEnabled=true;
            app.ChangeSettings();
            RefreshButtons();
        };
        disable.Click+=(_,_)=>{
            CloseMarker();
            settings.ScreenshotAnswerConsent=null;
            settings.QuickAnswerEnabled=false;
            app.ChangeSettings();
            RefreshButtons();
        };
        displays.SelectionChanged+=(_,_)=>{CloseMarker();identified=null;RefreshButtons();};
        RefreshList();
        return Section("Screenshot Quick Answer",label,disclosure,handling,displays,
            UI.Button("Refresh displays",RefreshList),identify,enable,disable,state);

        void CloseMarker()
        {
            if(marker?.IsVisible==true)marker.Close();
            marker=null;
        }
        void RefreshList()
        {
            ScreenshotDisplay[] available;
            try{available=ScreenshotDisplays.Read();}
            catch(Exception){available=[];}
            layout=ScreenshotDisplays.Fingerprint(available);
            displays.ItemsSource=available;
            displays.SelectedItem=available.FirstOrDefault(d=>settings.ScreenshotAnswerConsent?.Display==d.Key);
            identified=null;
            RefreshButtons();
        }
        bool Current(ScreenshotDisplay chosen,out string fingerprint)
        {
            try
            {
                var current=ScreenshotDisplays.Read();
                fingerprint=ScreenshotDisplays.Fingerprint(current);
                return fingerprint==layout && current.Count(d=>d.Key==chosen.Key)==1 && current.Contains(chosen);
            }
            catch(Exception){fingerprint="";return false;}
        }
        void RefreshButtons()
        {
            identify.IsEnabled=displays.SelectedItem is ScreenshotDisplay;
            enable.IsEnabled=displays.SelectedItem is ScreenshotDisplay selected && identified==selected.Key;
            disable.IsEnabled=settings.QuickAnswerEnabled || settings.ScreenshotAnswerConsent!=null;
            state.Text=settings.ScreenshotAnswerConsent==null
                ?"Choose one display, show its marker, then allow sending. Nothing is sent during setup."
                :settings.ScreenshotAnswerConsent.Layout!=layout?"Display layout changed. Choose and confirm a display again.":app.QuickAnswerHotkeyStatus;
            if(displays.Items.Count==0)state.Text="No unambiguous display found. Connect a display and refresh the list.";
        }
    }

    private Window? ShowScreenshotDisplayMarker(ScreenshotDisplay display)
    {
        var marker=new Window{Title="Screenshot Quick Answer display marker",SizeToContent=SizeToContent.WidthAndHeight,
            WindowStyle=WindowStyle.ToolWindow,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,ShowActivated=false,
            Topmost=true,WindowStartupLocation=WindowStartupLocation.Manual,Owner=this};
        var message=UI.Text($"Screenshot Quick Answer\n{display.Label}\nNo screenshot was taken.",18,UI.Brush("#FFFFFF"));
        ThemeInk.SetTone(message,Tone.Fixed);
        message.Margin=new Thickness(22,16,22,16);
        marker.Content=new Border{Background=UI.Brush("#202124"),Child=message};
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(4)};
        timer.Tick+=(_,_)=>marker.Close();
        marker.Closed+=(_,_)=>timer.Stop();
        marker.Show();
        var handle=new WindowInteropHelper(marker).Handle;
        if(!Native.SetWindowPos(handle,IntPtr.Zero,display.X+24,display.Y+24,0,0,0x15))
        {
            marker.Close();
            return null;
        }
        timer.Start();
        return marker;
    }
}
#endif
