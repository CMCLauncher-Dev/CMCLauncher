// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// Avalonia 项目的全局 using 声明，引入 IO、Avalonia 控件基元和平台存储命名空间。
//
// Global using declarations for the Avalonia project, importing IO,
// Avalonia control primitives, and platform storage namespaces.
// ============================================================================

// 引入 System.IO，便于各视图直接使用文件/目录 IO 类型。
// Imports System.IO so views can directly use file/directory IO types.
global using System.IO;

// 引入 Avalonia 控件基元命名空间，提供模板化控件基类等基础类型。
// Imports the Avalonia control primitives namespace, providing base types such as templated control bases.
global using Avalonia.Controls.Primitives;

// 引入 Avalonia 平台存储命名空间，提供文件/文件夹选择器等跨平台存储 API。
// Imports the Avalonia platform storage namespace, providing cross-platform storage APIs such as file/folder pickers.
global using Avalonia.Platform.Storage;
