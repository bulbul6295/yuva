#pragma once

#include <windows.h>
#include <shlobj.h>

#include <filesystem>
#include <memory>
#include <string>

namespace yuva {

struct CloseHandleDeleter {
    void operator()(void* handle) const
    {
        if (handle != INVALID_HANDLE_VALUE) {
            CloseHandle(handle);
        }
    }
};

using Handle = std::unique_ptr<void, CloseHandleDeleter>;

inline std::filesystem::path knownFolder(REFKNOWNFOLDERID id)
{
    PWSTR raw = nullptr;
    if (FAILED(SHGetKnownFolderPath(id, 0, nullptr, &raw))) {
        return {};
    }
    const std::unique_ptr<wchar_t, decltype(&CoTaskMemFree)> path(raw, CoTaskMemFree);
    return path.get();
}

inline DWORD lastError(DWORD fallback = ERROR_GEN_FAILURE)
{
    const DWORD error = GetLastError();
    return error == ERROR_SUCCESS ? fallback : error;
}

inline bool pathMatches(const std::wstring& path, const std::wstring& other)
{
    return CompareStringOrdinal(path.c_str(), -1, other.c_str(), -1, TRUE) == CSTR_EQUAL;
}

inline std::wstring localFullPath(const wchar_t* input)
{
    const std::wstring path(input);
    if (path.size() < 3 || path[1] != L':' || (path[2] != L'\\' && path[2] != L'/')
        || path.find(L':', 2) != std::wstring::npos) {
        return {};
    }
    std::wstring full(32768, L'\0');
    const DWORD length = GetFullPathNameW(path.c_str(), static_cast<DWORD>(full.size()), full.data(), nullptr);
    if (length < 3 || length >= full.size()) {
        return {};
    }
    full.resize(length);
    const UINT drive = GetDriveTypeW(full.substr(0, 3).c_str());
    if (drive != DRIVE_FIXED && drive != DRIVE_REMOVABLE) {
        return {};
    }
    while (full.size() > 3 && full.back() == L'\\') {
        full.pop_back();
    }
    return full;
}

inline Handle openLocalPath(const std::wstring& full, bool directory, DWORD access)
{
    const std::wstring extended = L"\\\\?\\" + full;
    const DWORD flags = FILE_FLAG_OPEN_REPARSE_POINT | (directory ? FILE_FLAG_BACKUP_SEMANTICS : 0);
    Handle local(CreateFileW(extended.c_str(), access, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
        nullptr, OPEN_EXISTING, flags, nullptr));
    if (local.get() == INVALID_HANDLE_VALUE) {
        return {};
    }
    FILE_ATTRIBUTE_TAG_INFO attributes{};
    if (!GetFileInformationByHandleEx(local.get(), FileAttributeTagInfo, &attributes, sizeof(attributes))
        || (attributes.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT)
        || ((attributes.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0) != directory) {
        SetLastError(ERROR_ACCESS_DENIED);
        return {};
    }

    // Confirm the opened handle still names the requested path after Windows resolves any ancestors.
    std::wstring resolved(32768, L'\0');
    const DWORD length = GetFinalPathNameByHandleW(local.get(), resolved.data(), static_cast<DWORD>(resolved.size()), 0);
    if (length == 0 || length >= resolved.size()) {
        return {};
    }
    resolved.resize(length);
    if (!pathMatches(resolved, extended)) {
        SetLastError(ERROR_ACCESS_DENIED);
        return {};
    }
    return Handle(local.release());
}

}
