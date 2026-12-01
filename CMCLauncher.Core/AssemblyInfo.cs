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

[assembly: InternalsVisibleTo("CMCLauncher.Tests")]
[assembly: InternalsVisibleTo("CMCLauncher.Core.Tests")]

[assembly: InternalsVisibleTo("CMCLauncher.MacOS.Tests")]
