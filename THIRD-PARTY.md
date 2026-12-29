# What this app is built from

Everything in `third_party` is unmodified source from the official repositories, minus tests and tools, compiled as part of the app.

| Library | Version | Licence | Used for |
| --- | --- | --- | --- |
| [moonlight-common-c](https://github.com/moonlight-stream/moonlight-common-c) | `44e770a` | GPL-3.0 | The streaming protocol |
| [ENet, Moonlight's version](https://github.com/cgutman/enet) | `dc2b340` | MIT | The control connection |
| [nanors](https://github.com/sleepybishop/nanors) | `5c1685d` | MIT | Repairing lost video packets |
| [Mbed TLS](https://github.com/Mbed-TLS/mbedtls) | 3.6.8 | Apache-2.0 or GPL-2.0-or-later | Encryption and pairing |
| [Opus](https://github.com/xiph/opus) | 1.5.2 | BSD | Sound |

`Pairing.c` from moonlight-common-c isn't compiled, because it needs OpenSSL. `native/Host.cpp` and `app/Core/HostClient.cs` do that job.

Two other projects were read as references while writing this one: the original
[moonlight-windows](https://github.com/moonlight-stream/moonlight-windows) for Windows Phone, and
[zemonkamin/moonlight-uwp](https://github.com/zemonkamin/moonlight-uwp), whose notes on ARM32 builds and the phone's video
pipeline were a big help. Both are GPL-3.0.
