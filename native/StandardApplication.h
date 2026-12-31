#pragma once
#include <windows.h>
#include <memory>
#include <aclapi.h>

// Run only the requested external application at normal user integrity.
// Keep the helper in the same login with its administrator token.
inline DWORD startStandardApplication(PCWSTR exe, PWSTR command, PCWSTR directory,
    void* environment, DWORD flags, STARTUPINFOW& startup, PROCESS_INFORMATION& process) {
    using Handle = std::unique_ptr<void, decltype(&CloseHandle)>;
    HANDLE value = nullptr;
    if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ALL_ACCESS, &value)) return GetLastError();
    Handle self(value, CloseHandle);
    if (!CreateRestrictedToken(self.get(), LUA_TOKEN, 0, nullptr, 0, nullptr, 0, nullptr, &value)) return GetLastError();
    Handle standard(value, CloseHandle);
    SID medium{SID_REVISION, 1, SECURITY_MANDATORY_LABEL_AUTHORITY, {SECURITY_MANDATORY_MEDIUM_RID}};
    TOKEN_MANDATORY_LABEL label{{&medium, SE_GROUP_INTEGRITY}};
    if (!SetTokenInformation(standard.get(), TokenIntegrityLevel, &label, sizeof(label) + sizeof(medium))) return GetLastError();
    // The elevated token can default to the Administrators group as owner.
    // Give the ordinary process ownership and access to its own console objects.
    alignas(TOKEN_USER) BYTE buf[sizeof(TOKEN_USER) + SECURITY_MAX_SID_SIZE];
    DWORD len = 0;
    if (!GetTokenInformation(standard.get(), TokenUser, buf, sizeof(buf), &len)) return GetLastError();
    TOKEN_OWNER owner{reinterpret_cast<TOKEN_USER*>(buf)->User.Sid};
    if (!SetTokenInformation(standard.get(), TokenOwner, &owner, sizeof(owner))) return GetLastError();
    EXPLICIT_ACCESSW access{};
    access.grfAccessPermissions = GENERIC_ALL;
    access.grfAccessMode = GRANT_ACCESS;
    BuildTrusteeWithSidW(&access.Trustee, owner.Owner);
    TOKEN_DEFAULT_DACL dacl{};
    DWORD err = SetEntriesInAclW(1, &access, nullptr, &dacl.DefaultDacl);
    if (err != ERROR_SUCCESS) return err;
    BOOL ok = SetTokenInformation(standard.get(), TokenDefaultDacl, &dacl, sizeof(dacl));
    err = ok ? 0 : GetLastError();
    LocalFree(dacl.DefaultDacl);
    if (!ok) return err;
    BOOL capture = (startup.dwFlags & STARTF_USESTDHANDLES) != 0;
    if (!CreateProcessAsUserW(standard.get(), exe, command, nullptr, nullptr, capture,
        flags, environment, directory, &startup, &process)) return GetLastError();
    return ERROR_SUCCESS;
}
