# Third-party components

**English** · [简体中文](THIRD_PARTY.zh-CN.md) · [Home](README.md)

The Station, Base, Show and Rates adaptations retain the [project copyright](COPYRIGHT) and [GPL-3.0-only](LICENSE) license. The adaptations cover the Full broker, viewer and input, startup suppression, timing helpers and launch scripts.

This module uses Windows APIs, C++/WinRT, statically linked MSVC runtime code and .NET 10 Windows Forms. It shares the bundled `runtime` with the Host. See [Windows SDK terms](licenses/Windows-SDK-terms.txt) and [component notices](../THIRD_PARTY.md).

The automatic relay embeds Windows cross-session audio routing (`Audio/SessionAudio`), derived from AlongDesk. Copyright 2026 HaoW-Tao and AlongDesk contributors, GPL-3.0-only. Only the optional single-file launcher needs an external [FFplay](https://ffmpeg.org/) installation.
