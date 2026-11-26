#include "exports.h"

#include <windows.h>
#include <bcrypt.h>

#include <array>

YUVA_API YuvaCreatePairingCode(wchar_t* code, int codeLength, wchar_t* hash, int hashLength)
{
    constexpr int codeSize = 25;
    constexpr int hashSize = 65;
    if (code == nullptr || hash == nullptr || codeLength < codeSize || hashLength < hashSize) {
        return ERROR_INSUFFICIENT_BUFFER;
    }

    code[0] = L'\0';
    hash[0] = L'\0';
    std::array<UCHAR, 16> random{};
    const auto status = BCryptGenRandom(
        nullptr, random.data(), static_cast<ULONG>(random.size()), BCRYPT_USE_SYSTEM_PREFERRED_RNG);
    if (status < 0) {
        return ERROR_GEN_FAILURE;
    }

    // Five independent random bits per symbol, for 80 bits in each displayed code.
    constexpr char alphabet[] = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
    std::array<UCHAR, 20> normalized{'Y', 'U', 'V', 'A'};
    for (size_t i = 0; i < random.size(); ++i) {
        normalized[i + 4] = alphabet[random[i] & 31];
    }

    BCRYPT_ALG_HANDLE sha = nullptr;
    if (BCryptOpenAlgorithmProvider(&sha, BCRYPT_SHA256_ALGORITHM, nullptr, 0) < 0) {
        return ERROR_GEN_FAILURE;
    }
    std::array<UCHAR, 32> digest{};
    const auto hashed = BCryptHash(sha, nullptr, 0, normalized.data(), static_cast<ULONG>(normalized.size()),
        digest.data(), static_cast<ULONG>(digest.size()));
    BCryptCloseAlgorithmProvider(sha, 0);
    if (hashed < 0) {
        return ERROR_GEN_FAILURE;
    }

    size_t output = 0;
    for (size_t i = 0; i < normalized.size(); ++i) {
        if (i > 0 && i % 4 == 0) {
            code[output++] = L'-';
        }
        code[output++] = normalized[i];
    }
    code[output] = L'\0';

    constexpr wchar_t hex[] = L"0123456789abcdef";
    for (size_t i = 0; i < digest.size(); ++i) {
        hash[i * 2] = hex[digest[i] >> 4];
        hash[i * 2 + 1] = hex[digest[i] & 15];
    }
    hash[hashSize - 1] = L'\0';
    return ERROR_SUCCESS;
}
