#pragma once

#define YUVA_API extern "C" __declspec(dllexport) int __cdecl

YUVA_API YuvaCreatePairingCode(wchar_t* code, int codeLength, wchar_t* hash, int hashLength);
YUVA_API YuvaCaptureJpeg(unsigned char* data, int capacity, int* written);
YUVA_API YuvaReadHistory(wchar_t* json, int capacity);
YUVA_API YuvaListFiles(const wchar_t* directory, wchar_t* json, int capacity);
