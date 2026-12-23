# Third-party components

**English** · [简体中文](THIRD_PARTY.zh-CN.md) · [Home](README.md)

The Station, Base, Show and Rates adaptations retain the [project copyright](COPYRIGHT) and [GPL-3.0-only](LICENSE) license. The adaptations cover the Full broker, viewer and input, startup suppression, timing helpers and launch scripts.

This module uses Windows APIs, C++/WinRT, statically linked MSVC runtime code and .NET 10 Windows Forms. It shares the bundled `runtime` with the Host. See [Windows SDK terms](licenses/Windows-SDK-terms.txt) and [component notices](../THIRD_PARTY.md).

[WinPcmFork](https://github.com/HaoW-Tao/WinPcmFork) provides the Full audio router, mixer, receiver, system effect and setup tool. Copyright © 2026 HaoW-Tao and WinPcmFork contributors. The submodule at `third_party/WinPcmFork` uses the [MIT License](https://github.com/HaoW-Tao/WinPcmFork/blob/912eb0b/LICENSE). The package includes the full notice in `HeadlessSession/licenses/WinPcmFork-MIT.txt`.

Only the optional single-file launcher needs an external [FFplay](https://ffmpeg.org/) installation.
