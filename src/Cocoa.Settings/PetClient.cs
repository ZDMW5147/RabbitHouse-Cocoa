using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Cocoa.Core;

namespace Cocoa.Settings;

internal sealed class PetClient(string pipeName)
{
    private readonly SemaphoreSlim _gate=new(1,1);
    private static readonly JsonSerializerOptions Options=new(SettingsStore.JsonOptions){WriteIndented=false};
    public async Task<PetSnapshot> Send(ControlRequest request)
    {
        await _gate.WaitAsync();
        try
        {
            using var timeout=new CancellationTokenSource(3500);
            using var pipe=new NamedPipeClientStream(".",pipeName,PipeDirection.InOut,PipeOptions.Asynchronous);
            await pipe.ConnectAsync(timeout.Token);
            using var writer=new StreamWriter(pipe,new UTF8Encoding(false),4096,true){AutoFlush=true};
            using var reader=new StreamReader(pipe,Encoding.UTF8,false,4096,true);
            await writer.WriteLineAsync(JsonSerializer.Serialize(request,Options));
            string? line=await reader.ReadLineAsync(timeout.Token);
            return JsonSerializer.Deserialize<PetSnapshot>(line??"{}",Options)??throw new IOException("心爱暂时没有回应");
        }
        finally{_gate.Release();}
    }
}
