#include "StandardApplication.h"

extern "C" __declspec(dllexport) DWORD WINAPI StartStandardApplication(
    PCWSTR exe, PWSTR command, PCWSTR directory, void* environment,
    HANDLE out, HANDLE err, PROCESS_INFORMATION* process) {
    STARTUPINFOW startup{};
    std::unique_ptr<void, decltype(&CloseHandle)> input(nullptr, CloseHandle);
    startup.cb = sizeof(startup);
    DWORD flags = CREATE_UNICODE_ENVIRONMENT | CREATE_SUSPENDED;
    if (out) {
        flags |= CREATE_NO_WINDOW;
        startup.dwFlags = STARTF_USESTDHANDLES;
        SECURITY_ATTRIBUTES attributes{sizeof(attributes), nullptr, TRUE};
        auto nullInput = CreateFileW(L"NUL", GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, &attributes, OPEN_EXISTING, 0, nullptr);
        if (nullInput == INVALID_HANDLE_VALUE) return GetLastError();
        input.reset(nullInput);
        startup.hStdInput = input.get();
        startup.hStdOutput = out;
        startup.hStdError = err;
    }
    return startStandardApplication(exe, command, directory, environment, flags, startup, *process);
}
