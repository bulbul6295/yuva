#include "exports.h"
#include "json.h"
#include "windows_util.h"

#include <array>

YUVA_API YuvaListFiles(const wchar_t* directory, wchar_t* json, int capacity) try
{
    if (directory == nullptr || json == nullptr || capacity < 3) {
        return ERROR_INVALID_PARAMETER;
    }
    json[0] = L'\0';
    const auto full = yuva::localFullPath(directory);
    if (full.empty()) {
        return ERROR_INVALID_NAME;
    }
    const auto folder = yuva::openLocalPath(full, true, FILE_LIST_DIRECTORY | FILE_READ_ATTRIBUTES);
    if (!folder) {
        return ERROR_ACCESS_DENIED;
    }

    yuva::JsonArray result(capacity);
    alignas(FILE_ID_BOTH_DIR_INFO) std::array<BYTE, 32768> buffer{};
    size_t count = 0;
    while (count < 200) {
        if (!GetFileInformationByHandleEx(folder.get(), FileIdBothDirectoryInfo, buffer.data(),
            static_cast<DWORD>(buffer.size()))) {
            const DWORD error = GetLastError();
            if (error != ERROR_NO_MORE_FILES) {
                return error;
            }
            break;
        }
        auto* entry = reinterpret_cast<const FILE_ID_BOTH_DIR_INFO*>(buffer.data());
        for (;;) {
            const std::wstring_view name(entry->FileName, entry->FileNameLength / sizeof(wchar_t));
            if (name != L"." && name != L".." && !(entry->FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT)) {
                const bool isDirectory = (entry->FileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0;
                constexpr long long unixEpochInFileTime = 116444736000000000LL;
                const auto modified = (entry->LastWriteTime.QuadPart - unixEpochInFileTime) / 10000;
                std::wstring row = L"{\"name\":";
                yuva::appendQuoted(row, name);
                row += L",\"size\":" + std::to_wstring(isDirectory ? 0 : entry->EndOfFile.QuadPart)
                    + L",\"modifiedAt\":" + std::to_wstring(modified)
                    + (isDirectory ? L",\"isDirectory\":true}" : L",\"isDirectory\":false}");
                if (!result.append(row) || ++count >= 200) {
                    result.copyTo(json);
                    return ERROR_SUCCESS;
                }
            }
            if (entry->NextEntryOffset == 0) {
                break;
            }
            entry = reinterpret_cast<const FILE_ID_BOTH_DIR_INFO*>(
                reinterpret_cast<const BYTE*>(entry) + entry->NextEntryOffset);
        }
    }
    result.copyTo(json);
    return ERROR_SUCCESS;
}
catch (const std::bad_alloc&)
{
    return ERROR_NOT_ENOUGH_MEMORY;
}
