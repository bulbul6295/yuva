#include "exports.h"
#include "windows_util.h"

#include <gdiplus.h>
#include <wtsapi32.h>

#include <algorithm>
#include <array>
#include <vector>

namespace {

struct DesktopDeleter {
    void operator()(HDESK desktop) const { CloseDesktop(desktop); }
};

bool interactiveDesktop()
{
    DWORD sessionId = 0;
    if (!ProcessIdToSessionId(GetCurrentProcessId(), &sessionId) || sessionId == 0) {
        return false;
    }
    PWSTR raw = nullptr;
    DWORD size = 0;
    if (!WTSQuerySessionInformationW(WTS_CURRENT_SERVER_HANDLE, sessionId, WTSConnectState, &raw, &size)) {
        return false;
    }
    const std::unique_ptr<wchar_t, decltype(&WTSFreeMemory)> state(raw, WTSFreeMemory);
    if (size < sizeof(WTS_CONNECTSTATE_CLASS) || *reinterpret_cast<const WTS_CONNECTSTATE_CLASS*>(state.get()) != WTSActive) {
        return false;
    }

    const std::unique_ptr<std::remove_pointer_t<HDESK>, DesktopDeleter> input(
        OpenInputDesktop(0, FALSE, DESKTOP_READOBJECTS));
    std::array<wchar_t, 256> inputName{};
    std::array<wchar_t, 256> threadName{};
    const HDESK desktop = GetThreadDesktop(GetCurrentThreadId());
    return input && desktop
        && GetUserObjectInformationW(input.get(), UOI_NAME, inputName.data(), sizeof(inputName), nullptr)
        && GetUserObjectInformationW(desktop, UOI_NAME, threadName.data(), sizeof(threadName), nullptr)
        && lstrcmpW(inputName.data(), L"Default") == 0
        && lstrcmpW(inputName.data(), threadName.data()) == 0;
}

struct ReleaseScreenDc {
    void operator()(HDC dc) const { ReleaseDC(nullptr, dc); }
};
struct DeleteDc {
    void operator()(HDC dc) const { DeleteDC(dc); }
};
struct DeleteBitmap {
    void operator()(HBITMAP bitmap) const { DeleteObject(bitmap); }
};
struct ReleaseStream {
    void operator()(IStream* stream) const { stream->Release(); }
};

struct GdiSession {
    ULONG_PTR token = 0;

    GdiSession()
    {
        Gdiplus::GdiplusStartupInput input;
        if (Gdiplus::GdiplusStartup(&token, &input, nullptr) != Gdiplus::Ok) {
            token = 0;
        }
    }

    ~GdiSession()
    {
        if (token != 0) {
            Gdiplus::GdiplusShutdown(token);
        }
    }
};

int encodeJpeg(Gdiplus::Bitmap& bitmap, unsigned char* data, int capacity, int* written)
{
    UINT count = 0;
    UINT size = 0;
    if (Gdiplus::GetImageEncodersSize(&count, &size) != Gdiplus::Ok || size == 0) {
        return ERROR_NOT_SUPPORTED;
    }
    std::vector<BYTE> storage(size);
    auto* encoders = reinterpret_cast<Gdiplus::ImageCodecInfo*>(storage.data());
    if (Gdiplus::GetImageEncoders(count, size, encoders) != Gdiplus::Ok) {
        return ERROR_NOT_SUPPORTED;
    }
    const auto* jpeg = std::find_if(encoders, encoders + count, [](const auto& codec) {
        return lstrcmpW(codec.MimeType, L"image/jpeg") == 0;
    });
    if (jpeg == encoders + count) {
        return ERROR_NOT_SUPPORTED;
    }

    for (ULONG quality : {82UL, 65UL, 48UL, 34UL, 20UL, 12UL}) {
        IStream* raw = nullptr;
        if (FAILED(CreateStreamOnHGlobal(nullptr, TRUE, &raw))) {
            return ERROR_NOT_ENOUGH_MEMORY;
        }
        const std::unique_ptr<IStream, ReleaseStream> stream(raw);
        Gdiplus::EncoderParameters parameters{};
        parameters.Count = 1;
        parameters.Parameter[0] = {Gdiplus::EncoderQuality, 1, Gdiplus::EncoderParameterValueTypeLong, &quality};
        if (bitmap.Save(stream.get(), &jpeg->Clsid, &parameters) != Gdiplus::Ok) {
            return ERROR_GEN_FAILURE;
        }
        STATSTG metadata{};
        if (FAILED(stream->Stat(&metadata, STATFLAG_NONAME))) {
            return ERROR_GEN_FAILURE;
        }
        if (metadata.cbSize.QuadPart > static_cast<ULONGLONG>(capacity)) {
            continue;
        }
        ULONG read = 0;
        const auto bytes = static_cast<ULONG>(metadata.cbSize.QuadPart);
        if (FAILED(stream->Seek({}, STREAM_SEEK_SET, nullptr)) || FAILED(stream->Read(data, bytes, &read)) || read != bytes) {
            return ERROR_READ_FAULT;
        }
        *written = static_cast<int>(read);
        return ERROR_SUCCESS;
    }
    return ERROR_INSUFFICIENT_BUFFER;
}

}

YUVA_API YuvaCaptureJpeg(unsigned char* data, int capacity, int* written) try
{
    if (data == nullptr || written == nullptr || capacity <= 0) {
        return ERROR_INVALID_PARAMETER;
    }
    *written = 0;
    if (!interactiveDesktop()) {
        return ERROR_ACCESS_DENIED;
    }

    const auto previousDpi = SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    const int x = GetSystemMetrics(SM_XVIRTUALSCREEN);
    const int y = GetSystemMetrics(SM_YVIRTUALSCREEN);
    const int desktopWidth = GetSystemMetrics(SM_CXVIRTUALSCREEN);
    const int desktopHeight = GetSystemMetrics(SM_CYVIRTUALSCREEN);
    if (desktopWidth <= 0 || desktopHeight <= 0) {
        if (previousDpi) {
            SetThreadDpiAwarenessContext(previousDpi);
        }
        return ERROR_NOT_READY;
    }

    const double scale = std::min({1.0, 1024.0 / desktopWidth, 576.0 / desktopHeight});
    const int width = std::max(1, static_cast<int>(desktopWidth * scale));
    const int height = std::max(1, static_cast<int>(desktopHeight * scale));
    const std::unique_ptr<std::remove_pointer_t<HDC>, ReleaseScreenDc> screen(GetDC(nullptr));
    const std::unique_ptr<std::remove_pointer_t<HDC>, DeleteDc> memory(screen ? CreateCompatibleDC(screen.get()) : nullptr);

    BITMAPINFO info{};
    info.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    info.bmiHeader.biWidth = width;
    info.bmiHeader.biHeight = -height;
    info.bmiHeader.biPlanes = 1;
    info.bmiHeader.biBitCount = 32;
    info.bmiHeader.biCompression = BI_RGB;
    void* pixels = nullptr;
    const std::unique_ptr<std::remove_pointer_t<HBITMAP>, DeleteBitmap> image(
        memory ? CreateDIBSection(memory.get(), &info, DIB_RGB_COLORS, &pixels, nullptr, 0) : nullptr);

    const HGDIOBJ original = image ? SelectObject(memory.get(), image.get()) : nullptr;
    BOOL captured = FALSE;
    if (original != nullptr && original != HGDI_ERROR) {
        SetStretchBltMode(memory.get(), HALFTONE);
        SetBrushOrgEx(memory.get(), 0, 0, nullptr);
        captured = StretchBlt(memory.get(), 0, 0, width, height, screen.get(), x, y, desktopWidth, desktopHeight,
            SRCCOPY | CAPTUREBLT);
        GdiFlush();
        SelectObject(memory.get(), original);
    }
    if (previousDpi) {
        SetThreadDpiAwarenessContext(previousDpi);
    }
    if (!captured || !interactiveDesktop()) {
        return ERROR_ACCESS_DENIED;
    }

    const GdiSession session;
    if (session.token == 0) {
        return ERROR_NOT_SUPPORTED;
    }
    Gdiplus::Bitmap bitmap(width, height, width * 4, PixelFormat32bppRGB, static_cast<BYTE*>(pixels));
    return encodeJpeg(bitmap, data, std::min(capacity, 120000), written);
}
catch (const std::bad_alloc&)
{
    return ERROR_NOT_ENOUGH_MEMORY;
}
