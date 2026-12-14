# CMCLauncher 1.1.0 Beta 2

This beta delivers major performance optimizations across launch preparation, downloads, and large mod lists, along with OptiFine and loader switching support, crash analysis UI, local instance auto-refresh, and MCP server integration.

## Performance and downloads

- Significantly reduced launch preparation time, managed memory allocations, and idle memory usage through pooled verification buffers, cached content-addressed asset checks, bounded LRU icon caching, and WinUI mod list virtualization. (#107, #108)
- Improved download scheduling with shared per-host concurrency budgeting, adaptive throttling recovery, parallel HTTP Range downloads for large standalone files, and consistent download thread limits in settings. (#75)
- Added legacy TLS/CDN download fallback (`LegacyPackTransport`) to restore pack downloads on Windows 8.1. (#86)

## Versions, loaders, and instances

- Added OptiFine installation support and a dedicated OptiFine loader icon. (#104)
- Added in-place mod loader version switching (Fabric, Forge, NeoForge, and Vanilla) while preserving existing game data. (#23)
- Added support for the Ancient Edition Minecraft version category. (#70)
- Automatically discover and refresh local instances on startup and when opening the library, with options to hide instances from the list or delete an instance along with its files. (#85)
- Added support for exporting JVM arguments to external launchers and batch UI asset export.

## Diagnostics, tools, and interface

- Added a game crash reporting and analysis interface.
- Added an opt-in local MCP server with agent control switches and local command handling.
- Added Traditional Chinese (`zh_tw`) localization, contributor credits on the About page, and copyable version/build details.
- Improved WinUI glass/Aero rendering, title bar alignment (#89), menu positioning, task count badge sizing, and fixed Avalonia off-screen list row recycling (#110).
- Fixed Windows native libraries leaking into cross-published Linux release archives.

[Full changelog from 1.1.0 Beta to 1.1.0 Beta 2](https://github.com/CMCLauncher-Dev/CMCLauncher/compare/CMCL-v1.1.0-beta...CMCL-v1.1.0-beta2)
