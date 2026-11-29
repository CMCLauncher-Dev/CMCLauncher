# CMCLauncher 1.0.7

This stable release improves download recovery and crash diagnostics and expands instance transfer, game management, and the launcher tools.

## Downloads and diagnostics

- Shared file downloads retry temporary network failures up to three times, with 1-, 2-, and 4-second delays. Supported sources can resume interrupted transfers over HTTP Range and fall back between official and mirror endpoints.
- Downloads verify available checksums and file sizes before replacing existing files. A batch reduces its concurrency after consecutive network failures. Failure logs include the endpoint, source, retry number, and exception type.
- Crash exports include a redacted launch batch file, Minecraft's latest.log, the launcher log, and an error summary in one ZIP.
- Fixed native library lookup for Minecraft 1.13 and other versions that use separately extracted LWJGL 3 libraries.

## Instances, tools, and interface

- Move instances between launchers over the local network. Pair the devices with a code and choose whether to transfer the complete instance or selected files. Supported Windows systems can use a Wi-Fi hotspot.
- Run and stop multiple Minecraft instances independently and cancel background tasks individually.
- Added a Minecraft command generator with version-aware forms, command trees, item data, and server administration commands. The seed map supports Minecraft 26.1 and 26.2.
- Edit and import player skins with a 3D preview. Linux supports KDE Wallet as well as Secret Service for credentials.
- WinUI adds a collapsible sidebar and secondary navigation menus, and fixes a startup white screen with liquid glass enabled.
- Linux downloads now include an Arch package alongside DEB, RPM, AppImage, and TAR.GZ. macOS packages are available for Intel and Apple silicon.

[Full comparison from 1.0.6 to 1.0.7](https://github.com/CMCLauncher-Dev/CMCLauncher/compare/CMCL-v1.0.6-release...CMCL-v1.0.7-release)
