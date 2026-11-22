#pragma once

#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <d3d11.h>
#include <d3dcompiler.h>
#include <dxgi.h>
#include <wrl/client.h>
#include <chrono>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <fstream>
#include <limits>
#include <stdexcept>
#include <string>
#include <thread>
#include <vector>

namespace gpu_prototype {
using Microsoft::WRL::ComPtr;
using Clock = std::chrono::steady_clock;

inline double Milliseconds(Clock::time_point start) {
    return std::chrono::duration<double, std::milli>(Clock::now() - start).count();
}

inline void Check(HRESULT hr, const char* operation) {
    if (SUCCEEDED(hr)) return;
    char hex[16] = {};
    std::snprintf(hex, sizeof(hex), "0x%08lx", static_cast<unsigned long>(hr));
    throw std::runtime_error(std::string(operation) + " failed (" + hex + ")");
}

inline std::string Utf8(const std::wstring& value) {
    if (value.empty()) return {};
    int length = WideCharToMultiByte(CP_UTF8, 0, value.data(), static_cast<int>(value.size()), nullptr, 0, nullptr, nullptr);
    if (length <= 0) throw std::runtime_error("UTF-8 conversion failed");
    std::string result(length, '\0');
    WideCharToMultiByte(CP_UTF8, 0, value.data(), static_cast<int>(value.size()), &result[0], length, nullptr, nullptr);
    return result;
}

inline std::string JsonString(const std::string& value) {
    std::string result = "\"";
    for (unsigned char c : value) {
        switch (c) {
        case '\\': result += "\\\\"; break;
        case '"': result += "\\\""; break;
        case '\n': result += "\\n"; break;
        case '\r': result += "\\r"; break;
        case '\t': result += "\\t"; break;
        default:
            if (c < 0x20) {
                char escaped[7] = {};
                std::snprintf(escaped, sizeof(escaped), "\\u%04x", c);
                result += escaped;
            } else result += static_cast<char>(c);
        }
    }
    return result + "\"";
}

struct Buffer {
    ComPtr<ID3D11Buffer> resource;
    ComPtr<ID3D11ShaderResourceView> srv;
    ComPtr<ID3D11UnorderedAccessView> uav;
    UINT bytes = 0;
};

struct GpuTimer {
    ComPtr<ID3D11Query> start;
    ComPtr<ID3D11Query> end;
    ComPtr<ID3D11Query> disjoint;
};

class DoublePrecisionUnavailable : public std::runtime_error {
public:
    explicit DoublePrecisionUnavailable(const std::string& adapter)
        : std::runtime_error("Hardware adapter " + adapter + " does not support D3D11 double-precision shader operations required by this prototype's precise brush-edge fallback; no CPU/WARP fallback was used") {}
};

class D3D11Context {
public:
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;
    std::string adapterName;
    std::uint64_t dedicatedVideoMemoryBytes = 0;
    D3D_FEATURE_LEVEL featureLevel = D3D_FEATURE_LEVEL_9_1;
    bool doublePrecisionFloatShaderOps = false;

    explicit D3D11Context(ID3D11Resource* anchor) {
        anchor->GetDevice(&device);
        if (!device || device->GetFeatureLevel() < D3D_FEATURE_LEVEL_11_0)
            throw std::runtime_error("GPU fitting needs Direct3D 11 feature level 11.0.");
        featureLevel = device->GetFeatureLevel();
        device->GetImmediateContext(&context);
    }

    D3D11Context() {
        // Explicit hardware creation: an unavailable GPU must fail, never become a CPU/WARP measurement.
        const D3D_FEATURE_LEVEL requested[] = {D3D_FEATURE_LEVEL_11_0};
        Check(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, 0,
            requested, 1, D3D11_SDK_VERSION, &device, &featureLevel, &context), "Create hardware D3D11 device");
        ComPtr<IDXGIDevice> dxgiDevice;
        ComPtr<IDXGIAdapter> adapter;
        Check(device.As(&dxgiDevice), "Query DXGI device");
        Check(dxgiDevice->GetAdapter(&adapter), "Get hardware adapter");
        DXGI_ADAPTER_DESC description = {};
        Check(adapter->GetDesc(&description), "Read hardware adapter description");
        adapterName = Utf8(description.Description);
        dedicatedVideoMemoryBytes = static_cast<std::uint64_t>(description.DedicatedVideoMemory);
        D3D11_FEATURE_DATA_DOUBLES doubleSupport = {};
        Check(device->CheckFeatureSupport(D3D11_FEATURE_DOUBLES, &doubleSupport, sizeof(doubleSupport)), "Query double-precision shader support");
        doublePrecisionFloatShaderOps = doubleSupport.DoublePrecisionFloatShaderOps != FALSE;
    }

    ComPtr<ID3D11ComputeShader> Compile(const std::wstring& file, const std::string& entryPoint) {
        ComPtr<ID3DBlob> bytecode;
        ComPtr<ID3DBlob> diagnostics;
        const UINT flags = D3DCOMPILE_ENABLE_STRICTNESS | D3DCOMPILE_IEEE_STRICTNESS | D3DCOMPILE_OPTIMIZATION_LEVEL3;
        HRESULT hr = D3DCompileFromFile(file.c_str(), nullptr, D3D_COMPILE_STANDARD_FILE_INCLUDE,
            entryPoint.c_str(), "cs_5_0", flags, 0, &bytecode, &diagnostics);
        if (FAILED(hr)) {
            std::string detail;
            if (diagnostics) detail.assign(static_cast<const char*>(diagnostics->GetBufferPointer()), diagnostics->GetBufferSize());
            throw std::runtime_error("Compile compute shader: " + detail);
        }
        ComPtr<ID3D11ComputeShader> shader;
        Check(device->CreateComputeShader(bytecode->GetBufferPointer(), bytecode->GetBufferSize(), nullptr, &shader), "Create compute shader");
        return shader;
    }

    Buffer Structured(UINT stride, std::size_t count, const void* initialData, bool writable) {
        if (!stride || !count || count > (std::numeric_limits<UINT>::max)() / stride)
            throw std::runtime_error("Invalid structured GPU buffer size");
        Buffer result;
        result.bytes = static_cast<UINT>(count * stride);
        D3D11_BUFFER_DESC description = {};
        description.ByteWidth = result.bytes;
        description.Usage = D3D11_USAGE_DEFAULT;
        description.BindFlags = D3D11_BIND_SHADER_RESOURCE | (writable ? D3D11_BIND_UNORDERED_ACCESS : 0);
        description.MiscFlags = D3D11_RESOURCE_MISC_BUFFER_STRUCTURED;
        description.StructureByteStride = stride;
        D3D11_SUBRESOURCE_DATA initial = {};
        initial.pSysMem = initialData;
        Check(device->CreateBuffer(&description, initialData ? &initial : nullptr, &result.resource), "Create structured GPU buffer");
        D3D11_SHADER_RESOURCE_VIEW_DESC srv = {};
        srv.Format = DXGI_FORMAT_UNKNOWN;
        srv.ViewDimension = D3D11_SRV_DIMENSION_BUFFER;
        srv.Buffer.NumElements = static_cast<UINT>(count);
        Check(device->CreateShaderResourceView(result.resource.Get(), &srv, &result.srv), "Create structured buffer SRV");
        if (writable) {
            D3D11_UNORDERED_ACCESS_VIEW_DESC uav = {};
            uav.Format = DXGI_FORMAT_UNKNOWN;
            uav.ViewDimension = D3D11_UAV_DIMENSION_BUFFER;
            uav.Buffer.NumElements = static_cast<UINT>(count);
            Check(device->CreateUnorderedAccessView(result.resource.Get(), &uav, &result.uav), "Create structured buffer UAV");
        }
        return result;
    }

    ComPtr<ID3D11Buffer> Constants(UINT bytes, const void* data) {
        if (!bytes || bytes % 16 || bytes > D3D11_REQ_CONSTANT_BUFFER_ELEMENT_COUNT * 16)
            throw std::runtime_error("Constant buffer size must be a valid multiple of 16");
        D3D11_BUFFER_DESC description = {};
        description.ByteWidth = bytes;
        description.Usage = D3D11_USAGE_DEFAULT;
        description.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
        D3D11_SUBRESOURCE_DATA initial = {};
        initial.pSysMem = data;
        ComPtr<ID3D11Buffer> buffer;
        Check(device->CreateBuffer(&description, data ? &initial : nullptr, &buffer), "Create constant buffer");
        return buffer;
    }

    void Upload(const Buffer& buffer, const void* data) {
        context->UpdateSubresource(buffer.resource.Get(), 0, nullptr, data, 0, 0);
    }

    std::vector<std::uint8_t> Readback(const Buffer& buffer) {
        D3D11_BUFFER_DESC description = {};
        description.ByteWidth = buffer.bytes;
        description.Usage = D3D11_USAGE_STAGING;
        description.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        ComPtr<ID3D11Buffer> staging;
        Check(device->CreateBuffer(&description, nullptr, &staging), "Create GPU readback buffer");
        context->CopyResource(staging.Get(), buffer.resource.Get());
        D3D11_MAPPED_SUBRESOURCE mapped = {};
        Check(context->Map(staging.Get(), 0, D3D11_MAP_READ, 0, &mapped), "Read back GPU buffer");
        std::vector<std::uint8_t> data(buffer.bytes);
        std::memcpy(data.data(), mapped.pData, data.size());
        context->Unmap(staging.Get(), 0);
        return data;
    }

    GpuTimer NewTimer() {
        GpuTimer timer;
        D3D11_QUERY_DESC timestamp = {D3D11_QUERY_TIMESTAMP, 0};
        D3D11_QUERY_DESC disjoint = {D3D11_QUERY_TIMESTAMP_DISJOINT, 0};
        Check(device->CreateQuery(&timestamp, &timer.start), "Create start timestamp");
        Check(device->CreateQuery(&timestamp, &timer.end), "Create end timestamp");
        Check(device->CreateQuery(&disjoint, &timer.disjoint), "Create timestamp-disjoint query");
        return timer;
    }

    void Begin(const GpuTimer& timer) {
        context->Begin(timer.disjoint.Get());
        context->End(timer.start.Get());
    }
    void End(const GpuTimer& timer) {
        context->End(timer.end.Get());
        context->End(timer.disjoint.Get());
    }

    double Resolve(const GpuTimer& timer) {
        context->Flush();
        D3D11_QUERY_DATA_TIMESTAMP_DISJOINT disjoint = {};
        UINT64 start = 0, end = 0;
        Wait(timer.disjoint.Get(), &disjoint, sizeof(disjoint));
        Wait(timer.start.Get(), &start, sizeof(start));
        Wait(timer.end.Get(), &end, sizeof(end));
        if (disjoint.Disjoint || !disjoint.Frequency || end < start)
            throw std::runtime_error("GPU clock changed during the timed run; timestamp sample is invalid");
        return static_cast<double>(end - start) * 1000.0 / static_cast<double>(disjoint.Frequency);
    }

private:
    void Wait(ID3D11Query* query, void* data, UINT bytes) {
        auto start = Clock::now();
        for (;;) {
            HRESULT hr = context->GetData(query, data, bytes, D3D11_ASYNC_GETDATA_DONOTFLUSH);
            if (hr == S_OK) return;
            if (FAILED(hr)) Check(hr, "Read GPU timestamp query");
            if (Milliseconds(start) > 30000) throw std::runtime_error("Timed out waiting for GPU query");
            // Sleep(1) can round up to the Windows scheduler tick (~15 ms), hiding
            // sub-millisecond GPU work behind an artificial wait. Yield while the
            // bounded diagnostic fence is pending; this is not a game render loop.
            std::this_thread::yield();
        }
    }
};
}
