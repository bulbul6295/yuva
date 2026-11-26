#include "exports.h"
#include "json.h"
#include "windows_util.h"

#include <winsqlite/winsqlite3.h>

#include <vector>

namespace {

using Database = std::unique_ptr<sqlite3, decltype(&sqlite3_close)>;
using Statement = std::unique_ptr<sqlite3_stmt, decltype(&sqlite3_finalize)>;
constexpr size_t resultLimit = 100;

struct Visit {
    std::wstring browser;
    std::wstring url;
    std::wstring title;
    long long timestamp;
};

std::string pathUtf8(const std::wstring& path)
{
    const auto length = static_cast<int>(path.size());
    const int size = WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, path.data(), length, nullptr, 0, nullptr, nullptr);
    std::string result(size, '\0');
    if (size > 0) {
        WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, path.data(), length, result.data(), size, nullptr, nullptr);
    }
    return result;
}

bool takeSnapshot(sqlite3* live, sqlite3* snapshot)
{
    sqlite3_backup* copy = sqlite3_backup_init(snapshot, "main", live, "main");
    if (!copy) {
        return false;
    }

    int result = SQLITE_OK;
    const auto deadline = GetTickCount64() + 750;
    do {
        result = sqlite3_backup_step(copy, 256);
        if (result == SQLITE_BUSY || result == SQLITE_LOCKED) {
            Sleep(25);
        }
    } while ((result == SQLITE_OK || result == SQLITE_BUSY || result == SQLITE_LOCKED) && GetTickCount64() < deadline);
    const int finished = sqlite3_backup_finish(copy);
    return result == SQLITE_DONE && finished == SQLITE_OK;
}

std::wstring readText(sqlite3_stmt* statement, int index)
{
    const auto text = static_cast<const wchar_t*>(sqlite3_column_text16(statement, index));
    return text != nullptr ? text : L"";
}

bool collectVisits(const std::filesystem::path& path, std::wstring_view browser, std::vector<Visit>& visits)
{
    const auto full = yuva::localFullPath(path.c_str());
    if (full.empty()) {
        return false;
    }
    const auto file = yuva::openLocalPath(full, false, FILE_READ_ATTRIBUTES);
    FILE_STANDARD_INFO size{};
    if (!file || !GetFileInformationByHandleEx(file.get(), FileStandardInfo, &size, sizeof(size))
        || size.EndOfFile.QuadPart > 128LL * 1024 * 1024) {
        return false;
    }
    const auto fileName = pathUtf8(full);
    if (fileName.empty()) {
        return false;
    }

    sqlite3* opened = nullptr;
    const int status = sqlite3_open_v2(fileName.c_str(), &opened, SQLITE_OPEN_READONLY, nullptr);
    const Database live(opened, sqlite3_close);
    if (status != SQLITE_OK) {
        return false;
    }
    sqlite3_busy_timeout(live.get(), 125);

    sqlite3* inMemory = nullptr;
    const int memoryStatus = sqlite3_open(":memory:", &inMemory);
    const Database snapshot(inMemory, sqlite3_close);
    if (memoryStatus != SQLITE_OK || !takeSnapshot(live.get(), snapshot.get())) {
        return false;
    }

    static constexpr char latestVisits[] =
        "SELECT substr(urls.url,1,512), substr(COALESCE(urls.title,''),1,160), visits.visit_time "
        "FROM visits JOIN urls ON visits.url=urls.id "
        "WHERE visits.visit_time>=11644473600000000 AND "
        "(urls.url LIKE 'https://%' OR urls.url LIKE 'http://%') "
        "ORDER BY visits.visit_time DESC LIMIT 100";
    sqlite3_stmt* raw = nullptr;
    const int prepare = sqlite3_prepare_v2(snapshot.get(), latestVisits, -1, &raw, nullptr);
    const Statement statement(raw, sqlite3_finalize);
    if (prepare != SQLITE_OK) {
        return false;
    }

    std::vector<Visit> found;
    int row = SQLITE_OK;
    while ((row = sqlite3_step(statement.get())) == SQLITE_ROW) {
        auto url = readText(statement.get(), 0);
        const size_t separator = url.find_first_of(L"?#");
        if (separator != std::wstring::npos) {
            url.erase(separator);
        }
        const auto authorityStart = url.find(L"://") + 3;
        const auto authorityEnd = url.find(L'/', authorityStart);
        const auto at = url.find(L'@', authorityStart);
        if (at != std::wstring::npos && (authorityEnd == std::wstring::npos || at < authorityEnd)) {
            url.erase(authorityStart, at - authorityStart + 1);
        }
        const auto time = (sqlite3_column_int64(statement.get(), 2) - 11644473600000000LL) / 1000;
        found.push_back({std::wstring(browser), std::move(url), readText(statement.get(), 1), time});
    }
    if (row != SQLITE_DONE) {
        return false;
    }
    std::move(found.begin(), found.end(), std::back_inserter(visits));
    std::sort(visits.begin(), visits.end(), [](const auto& first, const auto& second) {
        return first.timestamp > second.timestamp;
    });
    if (visits.size() > resultLimit) {
        visits.resize(resultLimit);
    }
    return true;
}

struct ScanState {
    std::vector<Visit> visits;
    int candidates = 0;
    int readable = 0;
};

void readCandidate(const std::filesystem::path& path, std::wstring_view browser, ScanState& state)
{
    const DWORD attributes = GetFileAttributesW(path.c_str());
    if (attributes == INVALID_FILE_ATTRIBUTES || (attributes & (FILE_ATTRIBUTE_DIRECTORY | FILE_ATTRIBUTE_REPARSE_POINT))) {
        return;
    }
    ++state.candidates;
    if (collectVisits(path, browser, state.visits)) {
        ++state.readable;
    }
}

void readBrowser(const std::filesystem::path& root, std::wstring_view browser, ScanState& state)
{
    const auto full = yuva::localFullPath(root.c_str());
    if (full.empty() || !yuva::openLocalPath(full, true, FILE_LIST_DIRECTORY | FILE_READ_ATTRIBUTES)) {
        return;
    }
    readCandidate(root / L"History", browser, state);
    std::error_code error;
    auto entries = std::filesystem::directory_iterator(root, std::filesystem::directory_options::skip_permission_denied, error);
    const auto end = std::filesystem::directory_iterator();
    int profiles = 0;
    while (entries != end && !error && profiles < 12) {
        const auto directory = entries->path();
        const auto name = directory.filename().wstring();
        if (name == L"Default" || name.starts_with(L"Profile ")) {
            const DWORD attributes = GetFileAttributesW(directory.c_str());
            if (attributes != INVALID_FILE_ATTRIBUTES && (attributes & FILE_ATTRIBUTE_DIRECTORY)
                && !(attributes & FILE_ATTRIBUTE_REPARSE_POINT)) {
                readCandidate(directory / L"History", browser, state);
                ++profiles;
            }
        }
        entries.increment(error);
    }
}

}

YUVA_API YuvaReadHistory(wchar_t* json, int capacity) try
{
    if (json == nullptr || capacity < 3) {
        return ERROR_INVALID_PARAMETER;
    }
    json[0] = L'\0';
    const auto local = yuva::knownFolder(FOLDERID_LocalAppData);
    const auto roaming = yuva::knownFolder(FOLDERID_RoamingAppData);
    ScanState state;
    if (!local.empty()) {
        readBrowser(local / L"Google" / L"Chrome" / L"User Data", L"Chrome", state);
        readBrowser(local / L"Microsoft" / L"Edge" / L"User Data", L"Edge", state);
        readBrowser(local / L"BraveSoftware" / L"Brave-Browser" / L"User Data", L"Brave", state);
    }
    if (!roaming.empty()) {
        readBrowser(roaming / L"Opera Software" / L"Opera Stable", L"Opera", state);
        readBrowser(roaming / L"Opera Software" / L"Opera GX Stable", L"Opera GX", state);
    }
    if (state.candidates != 0 && state.readable == 0) {
        return ERROR_SHARING_VIOLATION;
    }

    yuva::JsonArray result(capacity);
    for (const auto& visit : state.visits) {
        std::wstring row = L"{\"browser\":";
        yuva::appendQuoted(row, visit.browser);
        row += L",\"title\":";
        yuva::appendQuoted(row, visit.title);
        row += L",\"url\":";
        yuva::appendQuoted(row, visit.url);
        row += L",\"visitedAt\":" + std::to_wstring(visit.timestamp) + L"}";
        if (!result.append(row)) {
            break;
        }
    }
    result.copyTo(json);
    return ERROR_SUCCESS;
}
catch (const std::bad_alloc&)
{
    return ERROR_NOT_ENOUGH_MEMORY;
}
