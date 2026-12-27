using System.Text;
using PingYi.Core;

namespace PingYi.Infrastructure;

// Probe each native backend in its own bounded child. Neither microphone nor
// models are opened, and a broken display driver cannot crash the settings UI.
public static class SpeechDeviceProbe
{
    public const string Switch = "--speech-devices";

    public static int WriteInventory(string backend)
    {
        if (!Console.IsOutputRedirected || !Console.IsErrorRedirected || !NativeSpeechCompute.Available(backend)) return 2;
        try
        {
            var devices = NativeSpeechCompute.Enumerate(backend);
            using var writer = new BinaryWriter(Console.OpenStandardOutput(), Encoding.UTF8);
            writer.Write(devices.Count);
            foreach (var d in devices)
            {
                writer.Write(d.Index);
                writer.Write(d.Name);
                writer.Write(d.TotalMiB);
                writer.Write(d.FreeMiB);
                writer.Write(d.Shared);
                writer.Write(d.HardwareId);
            }
            return 0;
        }
        catch { return 3; }
    }

    internal static async Task<IReadOnlyList<SpeechComputeDevice>> DetectAsync(CancellationToken token)
    {
        var groups = await Task.WhenAll(Probe("directml", token), Probe("vulkan", token)).ConfigureAwait(false);
        return groups.SelectMany(g => g).ToArray();
    }

    internal static async Task<SpeechComputeDevice[]> Probe(string backend, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!NativeSpeechCompute.Available(backend)) return [];
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            var info = SpeechSession.WorkerStart(Switch, backend);
            info.ArgumentList.Add(backend);
            await using var child = OwnedProcessScope.Start(info);
            var p = child.Process;
            using var data = new MemoryStream();
            await Task.WhenAll(p.StandardOutput.BaseStream.CopyToAsync(data, deadline.Token),
                p.StandardError.BaseStream.CopyToAsync(Stream.Null, deadline.Token),
                p.WaitForExitAsync(deadline.Token)).WaitAsync(deadline.Token).ConfigureAwait(false);
            if (p.ExitCode != 0) return [];
            data.Position = 0;
            using var reader = new BinaryReader(data, Encoding.UTF8);
            int count = reader.ReadInt32();
            if (count is < 0 or > 64) return [];
            var devices = new SpeechComputeDevice[count];
            for (var i = 0; i < count; i++)
                devices[i] = new(backend, reader.ReadInt32(), reader.ReadString(), reader.ReadInt64(),
                    reader.ReadInt64(), reader.ReadBoolean(), reader.ReadString());
            return devices;
        }
        catch when (!token.IsCancellationRequested) { return []; }
    }
}
