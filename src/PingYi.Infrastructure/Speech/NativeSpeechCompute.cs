using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using PingYi.Core;
using SherpaOnnx;

namespace PingYi.Infrastructure;

// Only used inside a short-lived worker. A DLL resolver and the ONNX provider
// are process-wide. CPU and GPU workers never share a loaded ONNX runtime.
internal static class NativeSpeechCompute
{
    private static string DmlPath => Path.Combine(AppContext.BaseDirectory, "speech-dml");
    private static nint _library;
    private static readonly Lazy<nint> VulkanLibrary = new(() => SpeechVoiceRuntime.Load(vulkan: true));
    private static bool? _boundVulkan;

    public static bool Available(string backend) => backend switch
    {
        "directml" => OperatingSystem.IsWindows() && File.Exists(Path.Combine(DmlPath, "sherpa-onnx-c-api.dll")),
        "vulkan" => Avx2.IsSupported && SpeechVoiceRuntime.VulkanAvailable,
        _ => false
    };

    public static unsafe List<SpeechComputeDevice> Enumerate(string backend)
    {
        List<SpeechComputeDevice> devices = [];
        if (!Available(backend)) return devices;
        var dml = backend == "directml";
        if (dml)
        {
            foreach (var file in new[] { "DirectML.dll", "onnxruntime.dll", "sherpa-onnx-c-api.dll" })
                _library = NativeLibrary.Load(Path.Combine(DmlPath, file), typeof(NativeSpeechCompute).Assembly,
                    DllImportSearchPath.UseDllDirectoryForDependencies | DllImportSearchPath.System32);
        }
        else _library = VulkanLibrary.Value;
        var probe = NativeLibrary.GetExport(_library, dml ? "py_dml_device" : "py_voice_device");
        byte* name = stackalloc byte[256];
        byte* pci = stackalloc byte[64];
        byte* id = stackalloc byte[64];
        for (var i = 0; i < 64; i++)
        {
            *pci = *name = *id = 0;
            nuint free = 0, total = 0;
            int kind = dml
                ? ((delegate* unmanaged[Cdecl]<int, byte*, byte*, nuint*, nuint*, int>)probe)(i, name, pci, &free, &total)
                : ((delegate* unmanaged[Cdecl]<int, byte*, byte*, byte*, nuint*, nuint*, int>)probe)(i, id, name, pci, &free, &total);
            if (kind < 0) break;
            if (kind == 0) continue;
            int index = i;
            if (!dml && (Marshal.PtrToStringUTF8((nint)id) is not { } key ||
                !key.StartsWith("Vulkan", StringComparison.Ordinal) || !int.TryParse(key.AsSpan(6), out index))) continue;
            var description = Marshal.PtrToStringUTF8((nint)name)?.Trim();
            if (string.IsNullOrEmpty(description) || description.Any(char.IsControl)) continue;
            devices.Add(new(backend, index, description, (long)(total >> 20), (long)(free >> 20),
                kind == 2, Marshal.PtrToStringUTF8((nint)pci) ?? ""));
        }
        return devices;
    }

    public static unsafe string Activate(SpeechComputeDevice device)
    {
        if (device.Backend == "directml")
        {
            NativeLibrary.SetDllImportResolver(typeof(OnlineRecognizer).Assembly, (name, _, _) =>
                name == "sherpa-onnx-c-api" ? _library : 0);
            ((delegate* unmanaged[Cdecl]<int, void>)NativeLibrary.GetExport(_library, "py_dml_select"))(device.Index);
            return "directml";
        }
        return "Vulkan" + device.Index;
    }

    public static void BindVoice(bool vulkan)
    {
        // This worker owns exactly one backend for its lifetime. Never fall back
        // to searching the model directory for a missing or damaged native library.
        if (_boundVulkan == vulkan) return;
        if (_boundVulkan != null) throw new SpeechDeviceUnavailableException();
        var handle = vulkan ? VulkanLibrary.Value : SpeechVoiceRuntime.Load(vulkan: false);
        NativeLibrary.SetDllImportResolver(typeof(SpeechVoice).Assembly, (name, _, _) =>
            name == "pingyi-voice" ? handle : 0);
        _boundVulkan = vulkan;
    }

    public static unsafe void Verify(string device)
    {
        if (device == "directml" &&
            ((delegate* unmanaged[Cdecl]<int>)NativeLibrary.GetExport(_library, "py_dml_sessions"))() <= 0)
            throw new SpeechDeviceUnavailableException();
    }
}
