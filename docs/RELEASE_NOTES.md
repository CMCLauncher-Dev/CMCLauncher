# CMCLauncher 1.1.0 Beta 3

This beta turns the toolbox into plugin-hosted tools with a plugin marketplace and SHA-512 verified installs, and adds a Beta notes card on the About page.

## Toolbox pluginization and plugin marketplace

- The toolbox now loads tools as plugins: only ToraTile is built in, while the other 9 tools (Memory optimization, Data pack generator, Instance transfer, Seed map, Banner designer, Command generator, frpc, Avatar, and Developer UI) install on demand from the plugin marketplace.
- The plugin marketplace page lets you install, enable, disable, and update tool plugins. Official plugins are listed by author, and install links are validated against the DLL's SHA-512 hash.
- Old toolbox navigation entries stay compatible: if a plugin cannot be loaded, you are returned to the toolbox page instead of a hard error.
- Plugin install activations are now throttled with exponential backoff and silent decay, and queued/active install prompts are limited.

## About page, navigation, and UI

- Added a Beta notes card on the About page describing this release's updates and known issues, localized across 10 languages.
- Added the ability to create desktop shortcuts, with updated multilingual support. (#73)
- Refactored navigation expanded-group state into a set and improved sidebar logo behavior during collapse. (#93, #94)
- Implemented window resizing handles and enhanced hit testing for the borderless window close button. (#92)
- Localized game launch progress and toggle states, and refreshed related launcher texts.

## Instances, downloads, and services

- New game instances default to the selected Minecraft directory (PCL-style). (#1)
- More modpacks apply their bundled icon automatically after installation.
- Fixed overlapping download category filters. (#113)
- Enhanced Modrinth dependency marking and improved local instance discovery for shared pack dependencies.
- CurseForge: allow a user-supplied API key with encrypted storage, and follow whitelisted CDN redirects during downloads. (#114, #115)
- Fixed an install-throttle backoff bug so decay releases the gate between assertions.

## Build and stability

- Resolved the remaining compiler warnings across Download and Windows tests.
- Local instance auto-refresh and tests (temp-root cleanup and decay) are more robust on all platforms.

## Known issues

- Because this is a Beta, the toolbox depends on the plugin marketplace connection. On the first use of an uninstalled tool, or when entering the marketplace offline, the related tool may be unavailable or shown as missing.
- If a tool is not yet published in the marketplace, or the plugin directory is damaged or disabled, a tool entry may temporarily disappear; it returns after reconnecting or reinstalling the plugin.
- This Beta may behave unstably in places; please back up important data and report issues.
- Translations in other languages are not fully complete yet; some new texts temporarily appear in English.

[Full changelog from 1.1.0 Beta 2 to 1.1.0 Beta 3](https://github.com/CMCLauncher-Dev/CMCLauncher/compare/CMCL-v1.1.0-beta2...CMCL-v1.1.0-beta3)