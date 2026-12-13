/* SPDX-License-Identifier: MIT */
#pragma once
#include <windows.h>
#include <wchar.h>
#include <stdlib.h>

typedef struct UkeHubParentWatch {
    HANDLE process;
    HANDLE wait;
} UkeHubParentWatch;

/* Bundled helpers can run standalone. Only a launcher-supplied PID binds
 * their lifetime to the Hub. The process handle prevents PID-reuse races
 * after a successful open. */
static UkeHubParentWatch UkeHubWatchParent(WAITORTIMERCALLBACK onStop)
{
    UkeHubParentWatch watch = {0};
    wchar_t value[16], *end = NULL;
    DWORD length = GetEnvironmentVariableW(L"UKE_HUB_PARENT_PID", value, _countof(value));
    unsigned long parent;
    if (length == 0 || length >= _countof(value)) return watch;
    parent = wcstoul(value, &end, 10);
    if (parent == 0 || end == value || *end != L'\0') return watch;
    watch.process = OpenProcess(SYNCHRONIZE, FALSE, parent);
    if (!watch.process) {
        onStop(NULL, FALSE);
        return watch;
    }
    if (!RegisterWaitForSingleObject(&watch.wait, watch.process, onStop, NULL, INFINITE, WT_EXECUTEONLYONCE)) {
        CloseHandle(watch.process);
        watch.process = NULL;
        onStop(NULL, FALSE);
    }
    return watch;
}

static void UkeHubCloseParentWatch(UkeHubParentWatch *watch)
{
    if (watch->wait) UnregisterWaitEx(watch->wait, INVALID_HANDLE_VALUE);
    if (watch->process) CloseHandle(watch->process);
}
