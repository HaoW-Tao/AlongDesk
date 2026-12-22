#pragma once
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#include <mmdeviceapi.h>
#include <audioclient.h>
#include <audiopolicy.h>
#include <audiomediatype.h>
#include <audioenginebaseapo.h>
#include <ks.h>
#include <ksmedia.h>
namespace sa {
inline constexpr CLSID effectClass{
    0xe6a1d862, 0x78f3, 0x41c4, {0x90, 0xdc, 0x86, 0x53, 0xee, 0xe9, 0x80, 0xd3}};
}
