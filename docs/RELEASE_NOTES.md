# CMCLauncher 1.1.1

This stable release brings incremental modpack updates, OptiFine installation, crash analysis, and local MCP controls to CMCLauncher. The changes below cover everything since 1.0.7, including the 1.1.0 betas.

## What's new in this 1.1.1 rebuild

> **Windows and Linux** packages have been rebuilt. If you already use 1.1.1, download the new package manually because the updater only offers higher version numbers. **macOS** packages are unchanged from the previous 1.1.1 build.

- Start another instance while the first is launching, provided they use separate game directories.
- Install multiple community projects in the same instance at once. Mod installs merge their records and reuse identical dependencies when committing changes.
- Run up to 32 managed tasks per window. Additional tasks wait in the queue. Track progress or cancel individual tasks from the task panel.
- Preserve raw game log lines by default and label concurrent desktop launches so you can tell them apart.
- Fixed the alignment of the Marketplace button in the toolbox. (#123)

## Upgrading from 1.0.7

**Terracotta remains built in.** The other nine toolbox tools are now installed on demand from the plugin marketplace. You will need an internet connection the first time you install each tool.

The optional tools are Memory Optimization, Data Pack Generator, Instance Transfer, Seed Map, Banner Designer, Command Generator, frpc, Avatar, and Developer UI.

## Local AI and MCP controls

- Added a local Model Context Protocol (MCP) server. AI assistants can open launcher pages, settings, and download catalogs for mods, modpacks, worlds, shaders, and resource packs.
- Added `request_instance_selection` and `request_runtime_logs`. **Switching the selected instance, launching a game, and displaying runtime logs each require your confirmation.**
- Added the `cmclauncher://` protocol so browsers and scripts can open launcher pages and request plugin installation. (#60)

## Games and instances

- Added an Instances sidebar entry with quick access to game launches. (#69)
- Refresh the instance list when you open it, using the selected Minecraft directory. (#77)
- New installations now default to the selected Minecraft directory.
- Hide instances from the library, repair a selected instance, or change its mod loader version. (#23)
- Install OptiFine directly from the launcher and identify OptiFine instances by their icon. (#104)
- Find early Minecraft builds in the new Ancient Edition category. (#70)
- Review a crash report and analysis after a game exits unexpectedly. (#72)
- Create a desktop shortcut for the launcher. (#73)
- Export JVM arguments for use in other launchers.

## Downloads and mod management

- Update modpacks incrementally and apply bundled icons automatically after installation.
- Review resource pack dependencies before installing. (#22)
- Improved Modrinth dependency labels and detection of dependencies shared across local instances.
- Choose a target language and confirm before translating mod language files. (#21, #33)
- Use your own CurseForge API key, stored locally with encryption. (#115)
- Improved CurseForge file availability checks and download handling.
- Fixed downloads that failed when CurseForge redirected a request to an approved CDN. (#114)
- Added a fallback for modpack downloads on Windows 8.1. (#86)
- Aligned the default and maximum download thread counts across settings. (#75)
- Fixed overlapping April Fools and Ancient Edition filters. (#113)

## Plugins and toolbox

- Install, configure, enable, disable, and update plugins from the marketplace. Plugin catalogs now match the launcher framework.
- Added Banner Designer. (#32)
- Improved Seed Map.
- Added diagnostic APIs for plugins to integrate with crash analysis.
- Added official plugin identification, SHA-512 integrity checks, and clearer verification messages.
- Validate installation links and limit repeated installation prompts.
- Load marketplace metadata in parallel and try alternate sources when GitHub or its CDN is unavailable. Fixed a race that could report a successful request as a failure.
- Improved the plugin update process to reduce interruptions.

## Appearance and navigation

- Collapse the sidebar, hide its toggle, and open submenus from the collapsed view. Fixed logo alignment during transitions. (#94)
- Keep multiple navigation groups expanded at once. (#93)
- Rotate wallpapers automatically using a folder and interval of your choice.
- Preview card and selection opacity changes in real time. Improved background blur and Aero effects and reduced flicker when adjusting sliders. (#88)
- Added an option to use the native system title bar on Linux.
- Added Traditional Chinese and expanded translations for launch progress, diagnostics, and settings.
- Copy version and build information from the About page. (#76)
- Updated the Support page and added contributor information to About.
- Added batch export for UI assets.
- Improved wallpaper loading and validation of appearance presets.
- Adjusted the task counter badge to fit its text.

## Performance and fixes

- Improved memory management, system monitoring, download scheduling, and long-list scrolling.
- Fixed a crash when scrolling through mods on Linux. (#110)
- Fixed instance deletion leaving files behind and a display issue with the launch button.
- Restored resizing from window edges and corners. (#92)
- Fixed conflicts between window controls and the resize area. (#102)
- Fixed a one-pixel gap between the title bar and sidebar. (#89)
- Fixed stale page colors after switching between light and dark system themes.
- Improved Microsoft device-code sign-in instructions and feedback.
- Prevented Windows native libraries from being included in Linux packages.

[Full comparison with 1.0.7](https://github.com/CMCLauncher-Dev/CMCLauncher/compare/CMCL-v1.0.7-release...CMCL-v1.1.1-release)
