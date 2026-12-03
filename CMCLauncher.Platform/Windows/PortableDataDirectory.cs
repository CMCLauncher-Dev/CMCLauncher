// ============================================================================
// 文件说明 / File Overview
// ----------------------------------------------------------------------------
// 可移植数据目录解析工具：用于在首选数据目录和备用数据目录之间选择可写的那个。本类被  WinUI 
// 主进程和独立引导程序（bootstrapper）共用，引导程序不依赖平台程序集，因此此工具类不放在平台项目中。
//
// Portable  data  directory  resolution  utility:  used  to  select  the 
// writable  one  between  a  preferred  data  directory  and  a  fallback 
// data  directory.  This  class  is  shared  by  the  WinUI  main  process 
// and  the  standalone  bootstrapper;  the  bootstrapper  does  not  depend 
// on  the  platform  assembly,  so  this  utility  class  is  not  placed  in 
// the  platform  project.
// ============================================================================

namespace CMCLauncher;

/// <summary>
/// 可移植数据目录解析工具。
/// 用于在首选数据目录和备用数据目录之间选择可写的那个。
/// 本类被 WinUI 主进程和独立引导程序（bootstrapper）共用，
/// 引导程序不依赖平台程序集，因此此工具类不放在平台项目中。
/// Portable data directory resolution utility.
/// Used to select the writable one between a preferred data directory and a fallback data directory.
/// This class is shared by the WinUI main process and the standalone bootstrapper;
/// the bootstrapper does not depend on the platform assembly, so this utility class is not placed in the platform project.
/// </summary>
public static class PortableDataDirectory
{
    /// <summary>
    /// 解析可写的数据目录。
    /// 优先使用首选目录（preferred），若不可写则回退到备用目录（fallback）。
    /// Resolves a writable data directory.
    /// Prefers the preferred directory; falls back to the fallback directory if it is not writable.
    /// </summary>
    /// <param name="preferred">首选数据目录路径（如用户自定义的便携目录）。</param>
    /// <param name="preferred">Preferred data directory path (e.g. a user-defined portable directory).</param>
    /// <param name="fallback">备用数据目录路径（如系统默认的应用数据目录）。</param>
    /// <param name="fallback">Fallback data directory path (e.g. the system default application data directory).</param>
    /// <returns>可写的数据目录路径。</returns>
    /// <returns>The writable data directory path.</returns>
    /// <exception cref="IOException">首选和备用目录均不可写时抛出。</exception>
    /// <exception cref="IOException">Thrown when both the preferred and fallback directories are not writable.</exception>
    /// <exception cref="UnauthorizedAccessException">首选和备用目录均无写入权限时抛出。</exception>
    /// <exception cref="UnauthorizedAccessException">Thrown when both the preferred and fallback directories lack write permission.</exception>
    public static string Resolve(string preferred, string fallback)
    {
        try
        {
            // 验证首选目录是否可写，成功则直接返回
            // Verifies whether the preferred directory is writable; returns it directly on success.
            VerifyWritable(preferred);
            return preferred;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 首选目录不可写（如路径不存在且无法创建、磁盘只读、权限不足），
            // 回退到备用目录。若备用目录也不可用，异常将向上传播。
            // The preferred directory is not writable (e.g. the path does not exist and cannot be created,
            // the disk is read-only, or permissions are insufficient), so it falls back to the fallback
            // directory. If the fallback directory is also unavailable, the exception propagates upward.
            VerifyWritable(fallback);
            return fallback;
        }
    }

    /// <summary>
    /// 验证指定目录是否可写。
    /// 通过创建目录并写入一个临时探测文件来确认写入能力。
    /// 探测文件使用 DeleteOnClose 选项，关闭流时自动删除，不留残留。
    /// Verifies whether the specified directory is writable.
    /// Confirms write capability by creating the directory and writing a temporary probe file.
    /// The probe file uses the DeleteOnClose option, so it is automatically deleted when the stream is closed, leaving no residue.
    /// </summary>
    /// <param name="directory">要验证的目录路径。</param>
    /// <param name="directory">The directory path to verify.</param>
    /// <exception cref="IOException">目录无法创建或探测文件无法写入时抛出。</exception>
    /// <exception cref="IOException">Thrown when the directory cannot be created or the probe file cannot be written.</exception>
    /// <exception cref="UnauthorizedAccessException">无权限创建目录或写入文件时抛出。</exception>
    /// <exception cref="UnauthorizedAccessException">Thrown when there is no permission to create the directory or write the file.</exception>
    static void VerifyWritable(string directory)
    {
        // 确保目录存在（不存在则创建，已存在则无操作）
        // Ensures the directory exists (creates it if missing; no-op if it already exists).
        Directory.CreateDirectory(directory);

        // 生成唯一的探测文件名（以 .cmcl-write- 前缀 + GUID 标识）
        // Generates a unique probe file name (prefixed with .cmcl-write- + a GUID identifier).
        var probe = Path.Combine(directory, ".cmcl-write-" + Guid.NewGuid().ToString("N"));

        // 创建探测文件流：
        // - FileMode.CreateNew：文件必须不存在，防止覆盖已有文件
        // - FileAccess.Write：仅写入权限
        // - FileShare.None：独占访问，不共享
        // - 缓冲区大小 1 字节：最小化 I/O
        // - FileOptions.DeleteOnClose：流关闭时自动删除文件，无需手动清理
        // Creates the probe file stream:
        // - FileMode.CreateNew: the file must not exist, preventing overwriting an existing file
        // - FileAccess.Write: write permission only
        // - FileShare.None: exclusive access, no sharing
        // - Buffer size of 1 byte: minimizes I/O
        // - FileOptions.DeleteOnClose: the file is automatically deleted when the stream is closed, no manual cleanup needed
        using (
            new FileStream(
                probe,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                1,
                FileOptions.DeleteOnClose
            )
        ) { }
        // using 块结束时流关闭，探测文件自动删除
        // When the using block ends, the stream is closed and the probe file is automatically deleted.
    }
}