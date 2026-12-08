using System;
using System.IO;

namespace NabyScape;

internal static class LocalPreview
{
    internal static bool Enabled {get;}
#if LOCAL_PREVIEW
        =true;
#endif
    internal static string Name=>Enabled?"NabyScape Preview":"NabyScape";
    internal static string Instance=>Enabled?@"Local\NabyScape.Preview":@"Local\LumaIsland";
    internal static string Profile=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"NabyScape-Preview");
    internal static string ActiveProfile=>Enabled?Profile:Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"NabyScape");
}
