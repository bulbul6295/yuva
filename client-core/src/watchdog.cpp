#include "windows_util.h"

#include <algorithm>
#include <optional>
#include <string_view>

namespace {

std::filesystem::path installedAppDirectory()
{
    const auto roaming = yuva::knownFolder(FOLDERID_RoamingAppData);
    if (roaming.empty()) {
        return {};
    }
    const auto directory = roaming / L"Yuva" / L"app";
    for (const auto& path : {directory.parent_path(), directory}) {
        const DWORD attributes = GetFileAttributesW(path.c_str());
        if (attributes == INVALID_FILE_ATTRIBUTES || !(attributes & FILE_ATTRIBUTE_DIRECTORY)
            || (attributes & FILE_ATTRIBUTE_REPARSE_POINT)) {
            return {};
        }
    }
    std::wstring runningModule(32768, L'\0');
    const DWORD length = GetModuleFileNameW(nullptr, runningModule.data(), static_cast<DWORD>(runningModule.size()));
    const auto expectedModule = directory / L"Yuva.Watchdog.exe";
    if (length == 0 || length >= runningModule.size()) {
        return {};
    }
    runningModule.resize(length);
    return yuva::pathMatches(runningModule, expectedModule.wstring()) ? directory : std::filesystem::path{};
}

std::optional<DWORD> runClient(const std::filesystem::path& directory, bool showStatus)
{
    const auto executable = directory / L"Yuva.exe";
    std::wstring command = L"\"" + executable.wstring() + L"\" --supervised";
    if (showStatus) {
        command += L" --show-status";
    }
    STARTUPINFOW startup{};
    startup.cb = sizeof(startup);
    PROCESS_INFORMATION process{};
    if (!CreateProcessW(executable.c_str(), command.data(), nullptr, nullptr, FALSE, 0,
        nullptr, directory.c_str(), &startup, &process)) {
        return std::nullopt;
    }
    const yuva::Handle child(process.hProcess);
    CloseHandle(process.hThread);
    if (WaitForSingleObject(child.get(), INFINITE) != WAIT_OBJECT_0) {
        return std::nullopt;
    }
    DWORD exitCode = 0;
    return GetExitCodeProcess(child.get(), &exitCode) ? std::optional{exitCode} : std::nullopt;
}

}

int WINAPI wWinMain(HINSTANCE, HINSTANCE, LPWSTR arguments, int)
{
    const auto directory = installedAppDirectory();
    if (directory.empty()) {
        return ERROR_INVALID_FUNCTION;
    }
    const yuva::Handle singleton(CreateMutexW(nullptr, FALSE, L"Local\\Yuva.Watchdog"));
    if (!singleton || GetLastError() == ERROR_ALREADY_EXISTS) {
        return ERROR_SUCCESS;
    }

    DWORD delay = 1000;
    bool showStatus = arguments && std::wstring_view(arguments) == L"--show-status";
    for (;;) {
        const auto started = GetTickCount64();
        const auto exitCode = runClient(directory, showStatus);
        if (exitCode.has_value()) {
            showStatus = false;
        }
        if (exitCode == 0UL || exitCode == 2UL) {
            return ERROR_SUCCESS;
        }
        if (GetFileAttributesW((directory / L"Yuva.exe").c_str()) == INVALID_FILE_ATTRIBUTES) {
            return ERROR_FILE_NOT_FOUND;
        }
        if (GetTickCount64() - started >= 60000) {
            delay = 1000;
        }
        Sleep(delay);
        delay = std::min(delay * 2, 30000UL);
    }
}
