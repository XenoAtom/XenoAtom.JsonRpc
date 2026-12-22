# XenoAtom.JsonRpc [![ci](https://github.com/XenoAtom/XenoAtom.JsonRpc/actions/workflows/ci.yml/badge.svg)](https://github.com/XenoAtom/XenoAtom.JsonRpc/actions/workflows/ci.yml) [![NuGet](https://img.shields.io/nuget/v/XenoAtom.JsonRpc.svg)](https://www.nuget.org/packages/XenoAtom.JsonRpc/)

<img align="right" width="256px" height="256px" src="https://raw.githubusercontent.com/XenoAtom/XenoAtom.JsonRpc/main/img/XenoAtom.JsonRpc.png">

XenoAtom.JsonRpc turns a C# interface into a [JSON-RPC 2.0](https://www.jsonrpc.org/specification) client and service, with a source generator, without reflection and ready for NativeAOT.

> [!NOTE]
> This library is in development. Its API can change until version 1.0.0.
> Calls and streams work, over the memory transport or one of your own. Groups, attachments, and the transports for WebSocket and pipes are not there yet: they throw `NotImplementedException`.

## 🪪 License

This software is released under the [BSD-2-Clause license](https://opensource.org/licenses/BSD-2-Clause).

## 🤗 Author

Alexandre Mutel aka [xoofx](https://xoofx.github.io).
