// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// macOS  平台的程序集信息定义。
//
// Assembly  information  definitions  for  the  macOS  platform.
// ============================================================================

using System.Runtime.CompilerServices;

// 将 macOS 平台程序集的内部成员暴露给 macOS 测试项目，便于测试访问 internal 类型与方法。
// Exposes the internal members of the macOS platform assembly to the macOS test project,
// allowing tests to access internal types and methods.
[assembly: InternalsVisibleTo("CMCLauncher.MacOS.Tests")]
