#include <winsock2.h>
#include <ws2tcpip.h>
#include <fwpmu.h>
#include <shellapi.h>

#include "windows_util.h"

#include <array>
#include <compare>
#include <cwchar>
#include <set>
#include <vector>

namespace {

struct Site {
    int category;
    const wchar_t* host;
};

constexpr Site sites[] = {
    {1, L"facebook.com"}, {1, L"www.facebook.com"}, {1, L"instagram.com"}, {1, L"www.instagram.com"},
    {1, L"tiktok.com"}, {1, L"www.tiktok.com"}, {1, L"x.com"}, {1, L"www.x.com"},
    {1, L"twitter.com"}, {1, L"reddit.com"}, {1, L"www.reddit.com"},
    {2, L"roblox.com"}, {2, L"www.roblox.com"}, {2, L"poki.com"}, {2, L"www.crazygames.com"},
    {2, L"store.steampowered.com"}, {2, L"www.miniclip.com"}, {2, L"itch.io"},
    {4, L"pornhub.com"}, {4, L"www.pornhub.com"}, {4, L"xvideos.com"}, {4, L"www.xvideos.com"},
    {4, L"xnxx.com"}, {4, L"www.xnxx.com"}, {4, L"xhamster.com"}, {4, L"www.xhamster.com"}
};

struct Address {
    ADDRESS_FAMILY family;
    std::array<BYTE, 16> bytes;
    auto operator<=>(const Address&) const = default;
};

bool publicV4(const BYTE* bytes)
{
    const int a = bytes[0];
    const int b = bytes[1];
    return a != 0 && a != 10 && a != 127 && a < 224
        && !(a == 100 && b >= 64 && b <= 127)
        && !(a == 169 && b == 254)
        && !(a == 172 && b >= 16 && b <= 31)
        && !(a == 192 && b == 168)
        && !(a == 198 && (b == 18 || b == 19));
}

DWORD resolveSites(int categories, std::set<Address>& result)
{
    int resolvedCategories = 0;
    for (const auto& site : sites) {
        if (!(site.category & categories)) {
            continue;
        }
        ADDRINFOEXW hints{};
        hints.ai_family = AF_UNSPEC;
        hints.ai_socktype = SOCK_STREAM;
        ADDRINFOEXW* raw = nullptr;
        timeval timeout{0, 500000};
        if (GetAddrInfoExW(site.host, nullptr, NS_DNS, nullptr, &hints, &raw, &timeout, nullptr, nullptr, nullptr) != 0) {
            continue;
        }
        const std::unique_ptr<ADDRINFOEXW, decltype(&FreeAddrInfoExW)> addresses(raw, FreeAddrInfoExW);
        for (auto entry = addresses.get(); entry != nullptr; entry = entry->ai_next) {
            Address address{};
            if (entry->ai_family == AF_INET && entry->ai_addrlen >= sizeof(sockaddr_in)) {
                address.family = AF_INET;
                const auto* source = reinterpret_cast<const sockaddr_in*>(entry->ai_addr);
                memcpy(address.bytes.data(), &source->sin_addr, sizeof(source->sin_addr));
                if (publicV4(address.bytes.data())) {
                    result.insert(address);
                    resolvedCategories |= site.category;
                }
            } else if (entry->ai_family == AF_INET6 && entry->ai_addrlen >= sizeof(sockaddr_in6)) {
                address.family = AF_INET6;
                const auto* source = reinterpret_cast<const sockaddr_in6*>(entry->ai_addr);
                memcpy(address.bytes.data(), &source->sin6_addr, sizeof(source->sin6_addr));
                // Global unicast only: no LAN, loopback, multicast or IPv4-mapped destinations.
                if ((address.bytes.front() & 0xe0) == 0x20) {
                    result.insert(address);
                    resolvedCategories |= site.category;
                }
            }
            if (result.size() > 256) {
                return ERROR_TOO_MANY_NAMES;
            }
        }
    }
    return resolvedCategories == categories ? ERROR_SUCCESS : ERROR_NOT_FOUND;
}

class FilterSession {
public:
    ~FilterSession()
    {
        if (engine_) {
            FwpmEngineClose0(engine_);
        }
    }

    DWORD apply(int categories)
    {
        if (!engine_ && categories == 0) {
            return ERROR_SUCCESS;
        }
        std::set<Address> updated;
        const DWORD resolved = resolveSites(categories, updated);
        if (resolved != ERROR_SUCCESS) {
            return resolved;
        }
        if (updated == current_) {
            return ERROR_SUCCESS;
        }
        if (!engine_) {
            const DWORD opened = open();
            if (opened != ERROR_SUCCESS) {
                return opened;
            }
        }

        std::vector<UINT64> installed;
        installed.reserve(updated.size() * 2);
        DWORD status = FwpmTransactionBegin0(engine_, 0);
        if (status != ERROR_SUCCESS) {
            return status;
        }
        for (const auto id : filters_) {
            status = FwpmFilterDeleteById0(engine_, id);
            if (status != ERROR_SUCCESS) {
                FwpmTransactionAbort0(engine_);
                return status;
            }
        }
        for (const auto& address : updated) {
            for (UINT16 port : {static_cast<UINT16>(80), static_cast<UINT16>(443)}) {
                UINT64 id = 0;
                status = add(address, port, id);
                if (status != ERROR_SUCCESS) {
                    FwpmTransactionAbort0(engine_);
                    return status;
                }
                installed.push_back(id);
            }
        }
        status = FwpmTransactionCommit0(engine_);
        if (status != ERROR_SUCCESS) {
            FwpmTransactionAbort0(engine_);
            return status;
        }
        filters_ = std::move(installed);
        current_ = std::move(updated);
        return ERROR_SUCCESS;
    }

private:
    DWORD open()
    {
        FWPM_SESSION0 session{};
        session.displayData.name = const_cast<wchar_t*>(L"Yuva site filtresi");
        session.flags = FWPM_SESSION_FLAG_DYNAMIC;
        session.txnWaitTimeoutInMSec = 5000;
        DWORD status = FwpmEngineOpen0(nullptr, RPC_C_AUTHN_WINNT, nullptr, &session, &engine_);
        if (status != ERROR_SUCCESS) {
            return status;
        }
        FWPM_SUBLAYER0 layer{};
        if (FAILED(CoCreateGuid(&sublayer_))) {
            status = ERROR_GEN_FAILURE;
        } else {
            layer.subLayerKey = sublayer_;
            layer.displayData.name = const_cast<wchar_t*>(L"Yuva site kategorileri");
            layer.weight = 0x7000;
            status = FwpmSubLayerAdd0(engine_, &layer, nullptr);
        }
        if (status != ERROR_SUCCESS) {
            FwpmEngineClose0(engine_);
            engine_ = nullptr;
        }
        return status;
    }

    DWORD add(const Address& address, UINT16 port, UINT64& id) const
    {
        FWP_BYTE_ARRAY16 v6{};
        FWPM_FILTER_CONDITION0 conditions[2]{};
        conditions[0].fieldKey = FWPM_CONDITION_IP_REMOTE_ADDRESS;
        conditions[0].matchType = FWP_MATCH_EQUAL;
        if (address.family == AF_INET) {
            UINT32 networkOrder = 0;
            memcpy(&networkOrder, address.bytes.data(), sizeof(networkOrder));
            conditions[0].conditionValue.type = FWP_UINT32;
            conditions[0].conditionValue.uint32 = ntohl(networkOrder);
        } else {
            memcpy(v6.byteArray16, address.bytes.data(), sizeof(v6.byteArray16));
            conditions[0].conditionValue.type = FWP_BYTE_ARRAY16_TYPE;
            conditions[0].conditionValue.byteArray16 = &v6;
        }
        conditions[1].fieldKey = FWPM_CONDITION_IP_REMOTE_PORT;
        conditions[1].matchType = FWP_MATCH_EQUAL;
        conditions[1].conditionValue.type = FWP_UINT16;
        conditions[1].conditionValue.uint16 = port;

        FWPM_FILTER0 filter{};
        filter.displayData.name = const_cast<wchar_t*>(L"Yuva web sitesi IP kuralı");
        filter.layerKey = address.family == AF_INET ? FWPM_LAYER_ALE_AUTH_CONNECT_V4 : FWPM_LAYER_ALE_AUTH_CONNECT_V6;
        filter.subLayerKey = sublayer_;
        filter.action.type = FWP_ACTION_BLOCK;
        filter.weight.type = FWP_EMPTY;
        filter.numFilterConditions = ARRAYSIZE(conditions);
        filter.filterCondition = conditions;
        return FwpmFilterAdd0(engine_, &filter, nullptr, &id);
    }

    HANDLE engine_ = nullptr;
    GUID sublayer_{};
    std::set<Address> current_;
    std::vector<UINT64> filters_;
};

bool writeStatus(HANDLE pipe, DWORD code)
{
    const std::string payload = std::to_string(code) + "\n";
    DWORD written = 0;
    return WriteFile(pipe, payload.data(), static_cast<DWORD>(payload.size()), &written, nullptr)
        && written == payload.size();
}

void CALLBACK onParentExit(void*, BOOLEAN)
{
    // The pipe and the dynamic WFP session must close even when DNS is waiting.
    TerminateProcess(GetCurrentProcess(), ERROR_SUCCESS);
}

DWORD serve(HANDLE pipe, HANDLE parent)
{
    FilterSession filters;
    int categories = 0;
    int incoming = -1;
    bool carriageReturn = false;
    ULONGLONG refreshAt = 0;
    while (WaitForSingleObject(parent, 150) == WAIT_TIMEOUT) {
        DWORD queued = 0;
        if (!PeekNamedPipe(pipe, nullptr, 0, nullptr, &queued, nullptr)) {
            break;
        }
        for (; queued > 0; --queued) {
            char value = 0;
            DWORD received = 0;
            if (!ReadFile(pipe, &value, 1, &received, nullptr) || received != 1) {
                return ERROR_BROKEN_PIPE;
            }
            if (value >= '0' && value <= '7' && incoming < 0) {
                incoming = value - '0';
            } else if (value == '\r' && incoming >= 0 && !carriageReturn) {
                carriageReturn = true;
            } else if (value == '\n' && incoming >= 0) {
                const DWORD applied = filters.apply(incoming);
                if (applied == ERROR_SUCCESS) {
                    categories = incoming;
                    refreshAt = GetTickCount64() + 120000;
                }
                incoming = -1;
                carriageReturn = false;
                if (!writeStatus(pipe, applied)) {
                    return ERROR_BROKEN_PIPE;
                }
            } else {
                writeStatus(pipe, ERROR_INVALID_DATA);
                return ERROR_INVALID_DATA;
            }
        }
        if (categories != 0 && GetTickCount64() >= refreshAt) {
            filters.apply(categories);
            refreshAt = GetTickCount64() + 120000;
        }
    }
    return ERROR_SUCCESS;
}

bool validPipeName(std::wstring_view name)
{
    constexpr std::wstring_view prefix = L"Yuva.Filter.";
    return name.starts_with(prefix) && name.size() == prefix.size() + 32
        && name.find_first_not_of(L"0123456789abcdefABCDEF", prefix.size()) == std::wstring_view::npos;
}

}

int WINAPI wWinMain(HINSTANCE, HINSTANCE, LPWSTR, int) try
{
    int count = 0;
    const auto parameters = std::unique_ptr<wchar_t*, decltype(&LocalFree)>(
        CommandLineToArgvW(GetCommandLineW(), &count), LocalFree);
    if (!parameters || count != 3 || !validPipeName(parameters.get()[1])) {
        return ERROR_INVALID_PARAMETER;
    }
    wchar_t* tail = nullptr;
    const DWORD parentId = wcstoul(parameters.get()[2], &tail, 10);
    if (parentId == 0 || *tail != L'\0') {
        return ERROR_INVALID_PARAMETER;
    }
    const yuva::Handle parent(OpenProcess(SYNCHRONIZE, FALSE, parentId));
    if (!parent) {
        return yuva::lastError();
    }

    const std::wstring path = L"\\\\.\\pipe\\" + std::wstring(parameters.get()[1]);
    constexpr DWORD pipeAccess = FILE_READ_DATA | FILE_READ_ATTRIBUTES | FILE_WRITE_DATA | SYNCHRONIZE;
    yuva::Handle pipe(CreateFileW(path.c_str(), pipeAccess, 0,
        nullptr, OPEN_EXISTING, SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION, nullptr));
    if (pipe.get() == INVALID_HANDLE_VALUE) {
        return yuva::lastError();
    }
    ULONG serverId = 0;
    if (!GetNamedPipeServerProcessId(pipe.get(), &serverId) || serverId != parentId) {
        return ERROR_ACCESS_DENIED;
    }

    WSADATA winsock{};
    if (WSAStartup(MAKEWORD(2, 2), &winsock) != 0) {
        return ERROR_NOT_SUPPORTED;
    }
    HANDLE exitWatch = nullptr;
    if (!RegisterWaitForSingleObject(&exitWatch, parent.get(), onParentExit, nullptr, INFINITE, WT_EXECUTEONLYONCE)) {
        WSACleanup();
        return yuva::lastError();
    }
    const auto result = serve(pipe.get(), parent.get());
    UnregisterWaitEx(exitWatch, INVALID_HANDLE_VALUE);
    WSACleanup();
    return result;
}
catch (const std::bad_alloc&)
{
    return ERROR_NOT_ENOUGH_MEMORY;
}
