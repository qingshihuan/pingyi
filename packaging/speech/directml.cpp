// Built into the isolated speech-dml sherpa C API. DirectML indices follow
// DXGI adapter order, independent of WMI and the translation backend.
#include <windows.h>
#include <d3d12.h>
#include <dxgi1_4.h>
#include <d3dkmthk.h>
#include <wrl/client.h>
#include <cstdio>
using Microsoft::WRL::ComPtr;

extern "C" __declspec(dllexport) int py_dml_device(int index, char *name, char *pci,
                                                   size_t *available, size_t *total) {
    ComPtr<IDXGIFactory1> factory;
    ComPtr<IDXGIAdapter1> adapter;
    if (FAILED(CreateDXGIFactory1(IID_PPV_ARGS(&factory))) ||
        FAILED(factory->EnumAdapters1(index, &adapter))) return -1;
    DXGI_ADAPTER_DESC1 desc{};
    if (FAILED(adapter->GetDesc1(&desc)) ||
        (desc.Flags & (DXGI_ADAPTER_FLAG_SOFTWARE | DXGI_ADAPTER_FLAG_REMOTE))) return 0;
    ComPtr<ID3D12Device> device;
    if (FAILED(D3D12CreateDevice(adapter.Get(), D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&device)))) return 0;
    if (!WideCharToMultiByte(CP_UTF8, 0, desc.Description, -1, name, 256, nullptr, nullptr)) return 0;
    D3D12_FEATURE_DATA_ARCHITECTURE arch{};
    if (FAILED(device->CheckFeatureSupport(D3D12_FEATURE_ARCHITECTURE, &arch, sizeof(arch)))) return 0;
    *total = arch.UMA ? desc.SharedSystemMemory : desc.DedicatedVideoMemory;
    ComPtr<IDXGIAdapter3> memory;
    DXGI_QUERY_VIDEO_MEMORY_INFO usage{};
    if (SUCCEEDED(adapter.As(&memory)) &&
        SUCCEEDED(memory->QueryVideoMemoryInfo(0, DXGI_MEMORY_SEGMENT_GROUP_LOCAL, &usage)))
        *available = usage.Budget > usage.CurrentUsage ? usage.Budget - usage.CurrentUsage : 0;

    D3DKMT_OPENADAPTERFROMLUID open{};
    open.AdapterLuid = desc.AdapterLuid;
    if (D3DKMTOpenAdapterFromLuid(&open) == 0) {
        D3DKMT_ADAPTERADDRESS address{};
        D3DKMT_QUERYADAPTERINFO info{open.hAdapter, KMTQAITYPE_ADAPTERADDRESS, &address, sizeof(address)};
        const bool known = D3DKMTQueryAdapterInfo(&info) == 0;
        if (known)
            std::snprintf(pci, 64, "%02x:%02x.%x", address.BusNumber, address.DeviceNumber, address.FunctionNumber);
        D3DKMT_CLOSEADAPTER close{open.hAdapter};
        D3DKMTCloseAdapter(&close);
        if (known && address.BusNumber == UINT_MAX) return 0; // Virtual display mirror
    }
    return arch.UMA ? 2 : 1;
}
