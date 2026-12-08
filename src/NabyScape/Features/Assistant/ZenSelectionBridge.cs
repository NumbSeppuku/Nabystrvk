using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace NabyScape;

internal sealed class ZenSelectionBridge : IDisposable
{
    internal const string ExtensionId="zen-selection@nabyscape.app";
    private const string ManifestName="app.nabyscape.zen_selection.json";
    private const int WireLimit=16384;
    internal static string PipeName=>$"NabyScape.ZenSelection.{User.Value}.{Session}";
    private static SecurityIdentifier User
    {
        get
        {
            using var identity=WindowsIdentity.GetCurrent();
            return identity.User??throw new IOException("Windows user unavailable.");
        }
    }
    private static uint Session
    {
        get
        {
            using var process=System.Diagnostics.Process.GetCurrentProcess();
            return (uint)process.SessionId;
        }
    }
    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool GetNamedPipeClientSessionId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe,out uint session);
    private readonly CancellationTokenSource stop=new();
    private readonly Task worker;

    internal ZenSelectionBridge(string pipeName,Func<ZenQuestion,CancellationToken,Task<bool>> submit)
        =>worker=Task.Run(()=>Serve(pipeName,submit,stop.Token));

    private static async Task Serve(string pipeName,Func<ZenQuestion,CancellationToken,Task<bool>> submit,CancellationToken stopping)
    {
        var user=User;
        uint session=Session;
        var security=new PipeSecurity();
        security.SetOwner(user);
        security.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.NetworkSid,null),PipeAccessRights.FullControl,AccessControlType.Deny));
        security.AddAccessRule(new(user,PipeAccessRights.FullControl,AccessControlType.Allow));
        while(!stopping.IsCancellationRequested)
        {
            try
            {
                using var pipe=NamedPipeServerStreamAcl.Create(pipeName,PipeDirection.InOut,1,PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous,0,0,security);
                await pipe.WaitForConnectionAsync(stopping);
                if(!GetNamedPipeClientSessionId(pipe.SafePipeHandle,out uint clientSession) || clientSession!=session)continue;
                using var request=CancellationTokenSource.CreateLinkedTokenSource(stopping);
                request.CancelAfter(TimeSpan.FromSeconds(3));
                var body=await Read(pipe,request.Token);
                var question=Decode(body);
                bool accepted=question!=null && await submit(question,request.Token);
                await Write(pipe,Reply(accepted),request.Token);
            }
            catch(Exception ex) when(ex is IOException or JsonException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException)
            {
                if(stopping.IsCancellationRequested)return;
                try{await Task.Delay(100,stopping);}catch(OperationCanceledException){return;}
            }
        }
    }

    internal static bool IsHostInvocation(string[] args)
        =>args.Length==2 && Path.GetFileName(args[0]).Equals(ManifestName,StringComparison.OrdinalIgnoreCase) && args[1]==ExtensionId;

    internal static async Task RunHost(Stream input,Stream output,string pipeName)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        bool accepted=false;
        try
        {
            var body=await Read(input,deadline.Token);
            if(Decode(body)==null){await Write(output,Reply(false),deadline.Token);return;}
            using var pipe=new NamedPipeClientStream(".",pipeName,PipeDirection.InOut,
                PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly,TokenImpersonationLevel.Identification);
            await pipe.ConnectAsync(900,deadline.Token);
            await Write(pipe,body,deadline.Token);
            accepted=(await Read(pipe,deadline.Token)).AsSpan().SequenceEqual(Reply(true));
        }
        catch(Exception ex) when(ex is IOException or JsonException or InvalidDataException or UnauthorizedAccessException or TimeoutException or OperationCanceledException){}
        try{await Write(output,Reply(accepted),deadline.Token);}catch(Exception ex) when(ex is IOException or OperationCanceledException){}
    }

    private static byte[] Reply(bool accepted)=>accepted?"{\"accepted\":true}"u8.ToArray():"{\"accepted\":false}"u8.ToArray();

    private static ZenQuestion? Decode(byte[] body)
    {
        using var document=JsonDocument.Parse(body,new JsonDocumentOptions{MaxDepth=2});
        var root=document.RootElement;
        if(root.ValueKind!=JsonValueKind.Object)return null;
        var properties=root.EnumerateObject();
        if(!properties.MoveNext() || properties.Current.Name!="selection" || properties.Current.Value.ValueKind!=JsonValueKind.String)return null;
        string text;
        try{text=properties.Current.Value.GetString()!;}
        catch(InvalidOperationException){return null;}
        return properties.MoveNext()?null:ZenQuestion.Parse(text);
    }

    private static async Task<byte[]> Read(Stream stream,CancellationToken token)
    {
        var header=new byte[4];
        await stream.ReadExactlyAsync(header,token);
        int length=BinaryPrimitives.ReadInt32LittleEndian(header);
        if(length is <=0 or >WireLimit)throw new InvalidDataException();
        var body=new byte[length];
        await stream.ReadExactlyAsync(body,token);
        return body;
    }

    private static async Task Write(Stream stream,byte[] body,CancellationToken token)
    {
        var header=new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header,body.Length);
        await stream.WriteAsync(header,token);
        await stream.WriteAsync(body,token);
        await stream.FlushAsync(token);
    }

    public void Dispose(){stop.Cancel();_=worker.ContinueWith(_=>stop.Dispose(),TaskScheduler.Default);}
}
