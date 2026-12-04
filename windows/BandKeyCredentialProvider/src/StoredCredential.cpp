#include "BandKeyCredentialProvider.h"

#include <dpapi.h>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <fstream>
#include <string>
#include <vector>

namespace
{
constexpr PCWSTR kCredentialBundleFile = L"C:\\ProgramData\\BandKey\\credential.bundle";
constexpr PCWSTR kUsernameFile = L"C:\\ProgramData\\BandKey\\username.txt";
constexpr PCWSTR kCredentialFile = L"C:\\ProgramData\\BandKey\\credential.dat";

constexpr std::uintmax_t kMaxCredentialFileBytes = 64 * 1024;
constexpr std::size_t kMaxUsernameBytes = 4096;
constexpr std::size_t kMaxPasswordBytes = 4096;
constexpr BYTE kBundleMagic[] = {'B', 'K', 'C', 'R', 'E', 'D', '0', '1'};

void ClearSecret(std::wstring& value)
{
    if (!value.empty())
    {
        SecureZeroMemory(value.data(), value.size() * sizeof(wchar_t));
        value.clear();
    }
}

bool ReadFileLimited(PCWSTR path, std::vector<BYTE>& contents)
{
    contents.clear();
    std::ifstream file(path, std::ios::binary | std::ios::ate);
    if (!file)
    {
        return false;
    }

    const std::streamoff end = file.tellg();
    if (end <= 0 || static_cast<std::uintmax_t>(end) > kMaxCredentialFileBytes)
    {
        return false;
    }

    const auto length = static_cast<std::size_t>(end);
    contents.resize(length);
    file.seekg(0, std::ios::beg);
    if (!file)
    {
        contents.clear();
        return false;
    }

    file.read(reinterpret_cast<char*>(contents.data()), static_cast<std::streamsize>(length));
    if (file.gcount() != static_cast<std::streamsize>(length))
    {
        contents.clear();
        return false;
    }

    return true;
}

bool ReadUInt16LE(const BYTE*& cursor, const BYTE* end, std::uint16_t& value)
{
    if (end - cursor < static_cast<std::ptrdiff_t>(sizeof(std::uint16_t)))
    {
        return false;
    }

    value = static_cast<std::uint16_t>(cursor[0])
            | (static_cast<std::uint16_t>(cursor[1]) << 8);
    cursor += sizeof(std::uint16_t);
    return true;
}

bool ReadUInt32LE(const BYTE*& cursor, const BYTE* end, std::uint32_t& value)
{
    if (end - cursor < static_cast<std::ptrdiff_t>(sizeof(std::uint32_t)))
    {
        return false;
    }

    value = static_cast<std::uint32_t>(cursor[0])
            | (static_cast<std::uint32_t>(cursor[1]) << 8)
            | (static_cast<std::uint32_t>(cursor[2]) << 16)
            | (static_cast<std::uint32_t>(cursor[3]) << 24);
    cursor += sizeof(std::uint32_t);
    return true;
}

bool ParseBundle(
    const BYTE* plaintext,
    std::size_t length,
    std::wstring& username,
    std::wstring& password)
{
    constexpr std::size_t magicSize = sizeof(kBundleMagic);
    if (length < magicSize + sizeof(std::uint16_t) + sizeof(std::uint32_t)
        || std::memcmp(plaintext, kBundleMagic, magicSize) != 0)
    {
        return false;
    }

    const BYTE* cursor = plaintext + magicSize;
    const BYTE* end = plaintext + length;
    std::uint16_t usernameLength = 0;
    std::uint32_t passwordLength = 0;
    if (!ReadUInt16LE(cursor, end, usernameLength)
        || usernameLength == 0
        || usernameLength > kMaxUsernameBytes
        || static_cast<std::size_t>(end - cursor)
               < static_cast<std::size_t>(usernameLength) + sizeof(std::uint32_t))
    {
        return false;
    }

    const BYTE* usernameBytes = cursor;
    cursor += usernameLength;
    if (!ReadUInt32LE(cursor, end, passwordLength)
        || passwordLength > kMaxPasswordBytes
        || passwordLength % sizeof(wchar_t) != 0
        || static_cast<std::size_t>(end - cursor) != passwordLength)
    {
        return false;
    }

    const int wideLength = MultiByteToWideChar(
        CP_UTF8,
        MB_ERR_INVALID_CHARS,
        reinterpret_cast<LPCCH>(usernameBytes),
        static_cast<int>(usernameLength),
        nullptr,
        0);
    if (wideLength <= 0)
    {
        return false;
    }

    std::wstring candidateUsername(static_cast<std::size_t>(wideLength), L'\0');
    if (MultiByteToWideChar(
            CP_UTF8,
            MB_ERR_INVALID_CHARS,
            reinterpret_cast<LPCCH>(usernameBytes),
            static_cast<int>(usernameLength),
            candidateUsername.data(),
            wideLength) != wideLength
        || candidateUsername.find(L'\0') != std::wstring::npos)
    {
        return false;
    }

    std::wstring candidatePassword(passwordLength / sizeof(wchar_t), L'\0');
    std::memcpy(candidatePassword.data(), cursor, passwordLength);
    if (candidatePassword.empty() || candidatePassword.find(L'\0') != std::wstring::npos)
    {
        ClearSecret(candidatePassword);
        return false;
    }

    username.swap(candidateUsername);
    password.swap(candidatePassword);
    return true;
}

bool LoadBundle(std::wstring& username, std::wstring& password)
{
    std::vector<BYTE> protectedBytes;
    if (!ReadFileLimited(kCredentialBundleFile, protectedBytes))
    {
        return false;
    }

    DATA_BLOB input = {
        static_cast<DWORD>(protectedBytes.size()),
        protectedBytes.data()
    };
    DATA_BLOB output = {};
    if (!CryptUnprotectData(
            &input,
            nullptr,
            nullptr,
            nullptr,
            nullptr,
            CRYPTPROTECT_LOCAL_MACHINE,
            &output))
    {
        return false;
    }

    bool loaded = false;
    try
    {
        loaded = ParseBundle(output.pbData, output.cbData, username, password);
    }
    catch (...)
    {
        loaded = false;
    }

    SecureZeroMemory(output.pbData, output.cbData);
    LocalFree(output.pbData);
    if (!loaded)
    {
        username.clear();
        ClearSecret(password);
    }

    return loaded;
}

bool LoadLegacy(std::wstring& username, std::wstring& password)
{
    std::vector<BYTE> usernameBytes;
    if (!ReadFileLimited(kUsernameFile, usernameBytes))
    {
        return false;
    }

    while (!usernameBytes.empty()
           && (usernameBytes.back() == '\n' || usernameBytes.back() == '\r'))
    {
        usernameBytes.pop_back();
    }
    if (usernameBytes.empty() || usernameBytes.size() > kMaxUsernameBytes)
    {
        return false;
    }

    const int wideLength = MultiByteToWideChar(
        CP_UTF8,
        MB_ERR_INVALID_CHARS,
        reinterpret_cast<LPCCH>(usernameBytes.data()),
        static_cast<int>(usernameBytes.size()),
        nullptr,
        0);
    if (wideLength <= 0)
    {
        return false;
    }

    std::wstring candidateUsername(static_cast<std::size_t>(wideLength), L'\0');
    if (MultiByteToWideChar(
            CP_UTF8,
            MB_ERR_INVALID_CHARS,
            reinterpret_cast<LPCCH>(usernameBytes.data()),
            static_cast<int>(usernameBytes.size()),
            candidateUsername.data(),
            wideLength) != wideLength
        || candidateUsername.find(L'\0') != std::wstring::npos)
    {
        return false;
    }

    std::vector<BYTE> protectedBytes;
    if (!ReadFileLimited(kCredentialFile, protectedBytes))
    {
        return false;
    }

    DATA_BLOB input = {
        static_cast<DWORD>(protectedBytes.size()),
        protectedBytes.data()
    };
    DATA_BLOB output = {};
    if (!CryptUnprotectData(
            &input,
            nullptr,
            nullptr,
            nullptr,
            nullptr,
            CRYPTPROTECT_LOCAL_MACHINE,
            &output))
    {
        return false;
    }

    bool loaded = false;
    try
    {
        if (output.cbData > 0
            && output.cbData <= kMaxPasswordBytes
            && output.cbData % sizeof(wchar_t) == 0)
        {
            std::wstring candidatePassword(output.cbData / sizeof(wchar_t), L'\0');
            std::memcpy(candidatePassword.data(), output.pbData, output.cbData);
            if (!candidatePassword.empty()
                && candidatePassword.find(L'\0') == std::wstring::npos)
            {
                username.swap(candidateUsername);
                password.swap(candidatePassword);
                loaded = true;
            }
            else
            {
                ClearSecret(candidatePassword);
            }
        }
    }
    catch (...)
    {
        loaded = false;
    }

    SecureZeroMemory(output.pbData, output.cbData);
    LocalFree(output.pbData);
    if (!loaded)
    {
        username.clear();
        ClearSecret(password);
    }

    return loaded;
}
}

bool StoredCredential::Load(std::wstring& username, std::wstring& password)
{
    username.clear();
    ClearSecret(password);

    const DWORD bundleAttributes = GetFileAttributesW(kCredentialBundleFile);
    if (bundleAttributes != INVALID_FILE_ATTRIBUTES)
    {
        return LoadBundle(username, password);
    }

    const DWORD attributesError = GetLastError();
    if (attributesError != ERROR_FILE_NOT_FOUND && attributesError != ERROR_PATH_NOT_FOUND)
    {
        return false;
    }

    return LoadLegacy(username, password);
}
