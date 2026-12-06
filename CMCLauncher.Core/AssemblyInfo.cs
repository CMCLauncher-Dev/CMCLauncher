// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 程序集信息：通过 InternalsVisibleTo 将内部成员暴露给各测试项目，
// 使测试代码可以直接访问 Core 项目的 internal 类型与方法。
//
// Assembly information: exposes internal members to the various test
// projects via InternalsVisibleTo, allowing test code to directly access
// internal types and methods of the Core project.
// ============================================================================

using System.Runtime.CompilerServices;

// 将 Core 的内部成员暴露给主测试项目，便于测试直接访问 internal 类型与方法。
// Exposes Core internals to the main test project so tests can access internal types and methods.
[assembly: InternalsVisibleTo("CMCLauncher.Tests")]

// 暴露给 Core 专用测试项目。
// Exposes internals to the Core-specific test project.
[assembly: InternalsVisibleTo("CMCLauncher.Core.Tests")]

// 暴露给 macOS 平台测试项目。
// Exposes internals to the macOS platform test project.
[assembly: InternalsVisibleTo("CMCLauncher.MacOS.Tests")]
