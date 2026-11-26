#pragma once

#include <algorithm>
#include <string>
#include <string_view>

namespace yuva {

inline void appendQuoted(std::wstring& json, std::wstring_view value)
{
    constexpr wchar_t hex[] = L"0123456789abcdef";
    json += L'"';
    for (size_t i = 0; i < value.size(); ++i) {
        const wchar_t character = value[i];
        if (character == L'"' || character == L'\\') {
            json += L'\\';
            json += character;
        } else if (character < 32) {
            json += L"\\u00";
            json += hex[character >> 4];
            json += hex[character & 15];
        } else if (character >= 0xd800 && character <= 0xdbff) {
            if (i + 1 < value.size() && value[i + 1] >= 0xdc00 && value[i + 1] <= 0xdfff) {
                json += character;
                json += value[++i];
            } else {
                json += L'\ufffd';
            }
        } else {
            json += (character >= 0xdc00 && character <= 0xdfff) ? L'\ufffd' : character;
        }
    }
    json += L'"';
}

class JsonArray {
public:
    explicit JsonArray(int capacity) : limit_(std::min(48000, capacity - 1)) {}

    bool append(std::wstring_view row)
    {
        const size_t separator = json_.size() == 1 ? 0 : 1;
        if (json_.size() + separator + row.size() + 1 > limit_) {
            return false;
        }
        if (separator) {
            json_ += L',';
        }
        json_ += row;
        return true;
    }

    void copyTo(wchar_t* destination)
    {
        json_ += L']';
        std::copy(json_.cbegin(), json_.cend(), destination);
        destination[json_.size()] = L'\0';
    }

private:
    size_t limit_;
    std::wstring json_ = L"[";
};

}
